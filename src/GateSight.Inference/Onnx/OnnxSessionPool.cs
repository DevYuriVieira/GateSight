using System.Collections.Concurrent;
using Microsoft.ML.OnnxRuntime;

namespace GateSight.Inference.Onnx;

public sealed class OnnxSessionPool : IDisposable
{
    private readonly ConcurrentQueue<InferenceSession> _sessions = new();
    private readonly SemaphoreSlim _semaphore;
    private readonly List<InferenceSession> _allSessions = [];
    private int _disposed;

    public OnnxSessionPool(string modelPath, int poolSize, int intraOpNumThreads)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        if (poolSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(poolSize), "Pool size must be positive.");
        }

        _semaphore = new SemaphoreSlim(poolSize, poolSize);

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

    public string FirstInputName => _allSessions[0].InputMetadata.Keys.First();

    public async ValueTask<PooledSession> RentAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

        if (_sessions.TryDequeue(out var session))
        {
            return new PooledSession(this, session);
        }

        _semaphore.Release();
        throw new InvalidOperationException("ONNX session pool state became inconsistent.");
    }

    private void Return(InferenceSession session)
    {
        if (Volatile.Read(ref _disposed) == 1)
        {
            return;
        }

        _sessions.Enqueue(session);
        _semaphore.Release();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        foreach (var session in _allSessions)
        {
            session.Dispose();
        }

        _semaphore.Dispose();
    }

    public readonly struct PooledSession : IDisposable
    {
        private readonly OnnxSessionPool _pool;

        public PooledSession(OnnxSessionPool pool, InferenceSession session)
        {
            _pool = pool;
            Session = session;
        }

        public InferenceSession Session { get; }

        public void Dispose() => _pool?.Return(Session);
    }
}
