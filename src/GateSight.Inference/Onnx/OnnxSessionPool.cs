using System.Collections.Concurrent;
using Microsoft.ML.OnnxRuntime;

namespace GateSight.Inference.Onnx;

public sealed class OnnxSessionPool : IDisposable
{
    private readonly ConcurrentQueue<InferenceSession> _sessions = new();
    private readonly SemaphoreSlim _semaphore;
    private readonly List<InferenceSession> _allSessions = [];
    private int _disposed;
    private int _refCount = 1;

    public OnnxSessionPool(string modelPath, int poolSize, int intraOpNumThreads)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        if (poolSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(poolSize), "Pool size must be positive.");
        }

        _semaphore = new SemaphoreSlim(poolSize, poolSize);

        try
        {
            for (var i = 0; i < poolSize; i++)
            {
                using var sessionOptions = new SessionOptions
                {
                    GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                    ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                    IntraOpNumThreads = Math.Max(1, intraOpNumThreads)
                };

                var session = new InferenceSession(modelPath, sessionOptions);
                _allSessions.Add(session);
                _sessions.Enqueue(session);
            }
        }
        catch
        {
            foreach (var created in _allSessions)
            {
                created.Dispose();
            }

            _semaphore.Dispose();
            throw;
        }
    }

    public string FirstInputName => _allSessions[0].InputMetadata.Keys.First();

    public async ValueTask<PooledSession> RentAsync(CancellationToken cancellationToken = default)
    {
        if (!TryRetain())
        {
            throw new ObjectDisposedException(nameof(OnnxSessionPool));
        }

        try
        {
            await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

            if (Volatile.Read(ref _disposed) == 1)
            {
                _semaphore.Release();
                throw new ObjectDisposedException(nameof(OnnxSessionPool));
            }

            if (_sessions.TryDequeue(out var session))
            {
                return new PooledSession(this, session);
            }

            _semaphore.Release();
            throw new InvalidOperationException("ONNX session pool state became inconsistent.");
        }
        catch
        {
            ReleaseRef();
            throw;
        }
    }

    private void Return(InferenceSession session)
    {
        _sessions.Enqueue(session);
        _semaphore.Release();
        ReleaseRef();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        ReleaseRef();
    }

    private bool TryRetain()
    {
        while (true)
        {
            var current = Volatile.Read(ref _refCount);
            if (current <= 0 || Volatile.Read(ref _disposed) == 1)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref _refCount, current + 1, current) == current)
            {
                return true;
            }
        }
    }

    private void ReleaseRef()
    {
        if (Interlocked.Decrement(ref _refCount) == 0)
        {
            foreach (var session in _allSessions)
            {
                session.Dispose();
            }

            _semaphore.Dispose();
        }
    }

    public struct PooledSession : IDisposable
    {
        private OnnxSessionPool? _pool;

        public PooledSession(OnnxSessionPool pool, InferenceSession session)
        {
            _pool = pool;
            Session = session;
        }

        public InferenceSession Session { get; }

        public void Dispose()
        {
            var pool = Interlocked.Exchange(ref _pool, null);
            pool?.Return(Session);
        }
    }
}
