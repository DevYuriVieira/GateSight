using System.Diagnostics;
using System.Globalization;
using GateSight.Application.Abstractions;
using GateSight.Domain.Decisions;
using GateSight.Domain.Events;
using GateSight.Domain.Plates;
using GateSight.Domain.Policies;
using Microsoft.Data.Sqlite;

namespace GateSight.Storage.Sqlite;

public sealed class SqliteEdgeStore : IEdgeStorage, IDisposable
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private SqliteConnection? _writerConnection;
    private FileStream? _instanceLockStream;

    public SqliteEdgeStore(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_connectionFactory.Options.EnforceSingleProcessLock && _instanceLockStream is null)
            {
                var lockPath = $"{_connectionFactory.DatabaseFullPath}.lock";
                try
                {
                    _instanceLockStream = new FileStream(
                        lockPath,
                        FileMode.OpenOrCreate,
                        FileAccess.ReadWrite,
                        FileShare.None,
                        bufferSize: 1,
                        FileOptions.DeleteOnClose);
                }
                catch (IOException ex)
                {
                    throw new IOException(
                        $"Another GateSight process already holds the exclusive lock on '{_connectionFactory.DatabaseFullPath}'.",
                        ex);
                }
            }

            var conn = await GetOrOpenWriterConnectionAsync(configureWalMode: true, cancellationToken).ConfigureAwait(false);
            await SchemaInitializer.InitializeAsync(conn, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<string> GetJournalModeAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode;";
        var result = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToString(result, CultureInfo.InvariantCulture) ?? string.Empty;
    }

    public async Task<IReadOnlyList<PlatePolicy>> LoadPoliciesAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT plate, access_rule, vehicle_type, owner_label, valid_until_utc, version, updated_at_utc
            FROM plate_policies
            ORDER BY plate ASC;
            """;

        var list = new List<PlatePolicy>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new PlatePolicy(
                Plate: reader.GetString(0),
                AccessRule: Enum.Parse<AccessRule>(reader.GetString(1), ignoreCase: true),
                VehicleType: Enum.Parse<VehicleType>(reader.GetString(2), ignoreCase: true),
                OwnerLabel: reader.IsDBNull(3) ? null : reader.GetString(3),
                ValidUntilUtc: reader.IsDBNull(4) ? null : ParseUtc(reader.GetString(4)),
                Version: reader.GetInt32(5),
                UpdatedAtUtc: ParseUtc(reader.GetString(6))));
        }

        return list;
    }

    public async Task<PlatePolicy> UpsertPolicyAsync(PlatePolicy policy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);

        var normalizedPlate = policy.Plate.Trim().ToUpperInvariant();
        var updatedAt = policy.UpdatedAtUtc == default ? DateTimeOffset.UtcNow : policy.UpdatedAtUtc;

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var conn = await GetOrOpenWriterConnectionAsync(configureWalMode: false, cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO plate_policies (plate, access_rule, vehicle_type, owner_label, valid_until_utc, version, updated_at_utc)
                VALUES ($plate, $accessRule, $vehicleType, $ownerLabel, $validUntilUtc, $version, $updatedAtUtc)
                ON CONFLICT(plate) DO UPDATE SET
                    access_rule     = excluded.access_rule,
                    vehicle_type    = excluded.vehicle_type,
                    owner_label     = excluded.owner_label,
                    valid_until_utc = excluded.valid_until_utc,
                    version         = plate_policies.version + 1,
                    updated_at_utc  = excluded.updated_at_utc
                RETURNING version;
                """;

            cmd.Parameters.AddWithValue("$plate", normalizedPlate);
            cmd.Parameters.AddWithValue("$accessRule", policy.AccessRule.ToString());
            cmd.Parameters.AddWithValue("$vehicleType", policy.VehicleType.ToString());
            cmd.Parameters.AddWithValue("$ownerLabel", (object?)policy.OwnerLabel ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$validUntilUtc", policy.ValidUntilUtc.HasValue ? FormatUtc(policy.ValidUntilUtc.Value) : DBNull.Value);
            cmd.Parameters.AddWithValue("$version", Math.Max(1, policy.Version));
            cmd.Parameters.AddWithValue("$updatedAtUtc", FormatUtc(updatedAt));

            var result = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            var persistedVersion = Convert.ToInt32(result, CultureInfo.InvariantCulture);

            return policy with
            {
                Plate = normalizedPlate,
                Version = persistedVersion,
                UpdatedAtUtc = updatedAt
            };
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<int> BulkUpsertPoliciesAsync(
        IReadOnlyList<PlatePolicy> policies,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policies);
        if (policies.Count == 0)
        {
            return 0;
        }

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var conn = await GetOrOpenWriterConnectionAsync(configureWalMode: false, cancellationToken).ConfigureAwait(false);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO plate_policies (plate, access_rule, vehicle_type, owner_label, valid_until_utc, version, updated_at_utc)
                    VALUES ($plate, $accessRule, $vehicleType, $ownerLabel, $validUntilUtc, $version, $updatedAtUtc)
                    ON CONFLICT(plate) DO UPDATE SET
                        access_rule     = excluded.access_rule,
                        vehicle_type    = excluded.vehicle_type,
                        owner_label     = excluded.owner_label,
                        valid_until_utc = excluded.valid_until_utc,
                        version         = plate_policies.version + 1,
                        updated_at_utc  = excluded.updated_at_utc;
                    """;

                var pPlate = cmd.Parameters.Add("$plate", SqliteType.Text);
                var pRule = cmd.Parameters.Add("$accessRule", SqliteType.Text);
                var pType = cmd.Parameters.Add("$vehicleType", SqliteType.Text);
                var pOwner = cmd.Parameters.Add("$ownerLabel", SqliteType.Text);
                var pValid = cmd.Parameters.Add("$validUntilUtc", SqliteType.Text);
                var pVer = cmd.Parameters.Add("$version", SqliteType.Integer);
                var pUpd = cmd.Parameters.Add("$updatedAtUtc", SqliteType.Text);

                var count = 0;
                for (var i = 0; i < policies.Count; i++)
                {
                    var policy = policies[i];
                    var updatedAt = policy.UpdatedAtUtc == default ? DateTimeOffset.UtcNow : policy.UpdatedAtUtc;
                    pPlate.Value = policy.Plate.Trim().ToUpperInvariant();
                    pRule.Value = policy.AccessRule.ToString();
                    pType.Value = policy.VehicleType.ToString();
                    pOwner.Value = (object?)policy.OwnerLabel ?? DBNull.Value;
                    pValid.Value = policy.ValidUntilUtc.HasValue ? FormatUtc(policy.ValidUntilUtc.Value) : DBNull.Value;
                    pVer.Value = Math.Max(1, policy.Version);
                    pUpd.Value = FormatUtc(updatedAt);

                    await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    count++;
                }

                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                return count;
            }
            catch
            {
                await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<bool> DeletePolicyAsync(string normalizedPlate, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(normalizedPlate);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var conn = await GetOrOpenWriterConnectionAsync(configureWalMode: false, cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM plate_policies WHERE plate = $plate;";
            cmd.Parameters.AddWithValue("$plate", normalizedPlate.Trim().ToUpperInvariant());
            var rows = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return rows > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task RecordPassageAndOutboxAsync(
        GatePassageRecord passage,
        OutboxMessage? outboxMessage,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(passage);

        var commitStart = Stopwatch.GetTimestamp();
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var conn = await GetOrOpenWriterConnectionAsync(configureWalMode: false, cancellationToken).ConfigureAwait(false);
            var passageIdText = passage.PassageId.ToString("D");

            await using (var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await using (var passageCmd = conn.CreateCommand())
                    {
                        passageCmd.Transaction = tx;
                        passageCmd.CommandText = """
                            INSERT INTO gate_passages (
                                passage_id, gate_id, plate, plate_format, vehicle_type, decision,
                                confidence, votes_count, offline_mode,
                                preprocess_ms, detect_ms, ocr_ms, decision_ms, total_latency_ms,
                                captured_at_utc)
                            VALUES (
                                $passageId, $gateId, $plate, $plateFormat, $vehicleType, $decision,
                                $confidence, $votesCount, $offlineMode,
                                $preprocessMs, $detectMs, $ocrMs, $decisionMs, $totalLatencyMs,
                                $capturedAtUtc);
                            """;

                        passageCmd.Parameters.AddWithValue("$passageId", passageIdText);
                        passageCmd.Parameters.AddWithValue("$gateId", passage.GateId);
                        passageCmd.Parameters.AddWithValue("$plate", passage.Plate);
                        passageCmd.Parameters.AddWithValue("$plateFormat", passage.PlateFormat.ToString());
                        passageCmd.Parameters.AddWithValue("$vehicleType", passage.VehicleType.ToString());
                        passageCmd.Parameters.AddWithValue("$decision", passage.Decision.ToString());
                        passageCmd.Parameters.AddWithValue("$confidence", passage.Confidence);
                        passageCmd.Parameters.AddWithValue("$votesCount", passage.VotesCount);
                        passageCmd.Parameters.AddWithValue("$offlineMode", passage.OfflineMode ? 1 : 0);
                        passageCmd.Parameters.AddWithValue("$preprocessMs", passage.StageTimings.PreprocessMs);
                        passageCmd.Parameters.AddWithValue("$detectMs", passage.StageTimings.DetectMs);
                        passageCmd.Parameters.AddWithValue("$ocrMs", passage.StageTimings.OcrMs);
                        passageCmd.Parameters.AddWithValue("$decisionMs", passage.StageTimings.ConsensusAndDecisionMs);
                        passageCmd.Parameters.AddWithValue("$totalLatencyMs", passage.StageTimings.TotalMs);
                        passageCmd.Parameters.AddWithValue("$capturedAtUtc", FormatUtc(passage.CapturedAtUtc));

                        await passageCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }

                    if (outboxMessage is not null)
                    {
                        await using var outboxCmd = conn.CreateCommand();
                        outboxCmd.Transaction = tx;
                        outboxCmd.CommandText = """
                            INSERT INTO outbox_events (
                                event_id, idempotency_key, event_type, payload_json,
                                status, attempt_count, max_attempts, next_attempt_utc,
                                last_error, created_at_utc, sent_at_utc)
                            VALUES (
                                $eventId, $idempotencyKey, $eventType, $payloadJson,
                                $status, $attemptCount, $maxAttempts, $nextAttemptUtc,
                                $lastError, $createdAtUtc, $sentAtUtc);
                            """;

                        outboxCmd.Parameters.AddWithValue("$eventId", outboxMessage.EventId.ToString("D"));
                        outboxCmd.Parameters.AddWithValue("$idempotencyKey", outboxMessage.IdempotencyKey);
                        outboxCmd.Parameters.AddWithValue("$eventType", outboxMessage.EventType);
                        outboxCmd.Parameters.AddWithValue("$payloadJson", outboxMessage.PayloadJson);
                        outboxCmd.Parameters.AddWithValue("$status", outboxMessage.Status.ToString());
                        outboxCmd.Parameters.AddWithValue("$attemptCount", outboxMessage.AttemptCount);
                        outboxCmd.Parameters.AddWithValue("$maxAttempts", outboxMessage.MaxAttempts);
                        outboxCmd.Parameters.AddWithValue("$nextAttemptUtc", FormatUtc(outboxMessage.NextAttemptUtc));
                        outboxCmd.Parameters.AddWithValue("$lastError", (object?)outboxMessage.LastError ?? DBNull.Value);
                        outboxCmd.Parameters.AddWithValue("$createdAtUtc", FormatUtc(outboxMessage.CreatedAtUtc));
                        outboxCmd.Parameters.AddWithValue("$sentAtUtc", outboxMessage.SentAtUtc.HasValue ? FormatUtc(outboxMessage.SentAtUtc.Value) : DBNull.Value);

                        await outboxCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }

                    var measuredWriteMs = Math.Max(0.001, Stopwatch.GetElapsedTime(commitStart).TotalMilliseconds);
                    var totalWithCommitMs = passage.StageTimings.PreprocessMs +
                                            passage.StageTimings.DetectMs +
                                            passage.StageTimings.OcrMs +
                                            passage.StageTimings.ConsensusAndDecisionMs +
                                            Math.Max(passage.StageTimings.SqliteCommitMs, measuredWriteMs);

                    await using (var latencyCmd = conn.CreateCommand())
                    {
                        latencyCmd.Transaction = tx;
                        latencyCmd.CommandText = """
                            UPDATE gate_passages
                            SET total_latency_ms = $totalLatencyMs
                            WHERE passage_id = $passageId;
                            """;
                        latencyCmd.Parameters.AddWithValue("$totalLatencyMs", totalWithCommitMs);
                        latencyCmd.Parameters.AddWithValue("$passageId", passageIdText);
                        await latencyCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }

                    await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    throw;
                }
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<GatePassageRecord>> GetRecentPassagesAsync(
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT passage_id, gate_id, plate, plate_format, vehicle_type, decision,
                   confidence, votes_count, offline_mode,
                   preprocess_ms, detect_ms, ocr_ms, decision_ms, total_latency_ms,
                   captured_at_utc
            FROM gate_passages
            ORDER BY captured_at_utc DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));

        var list = new List<GatePassageRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var preprocess = reader.GetDouble(9);
            var detect = reader.GetDouble(10);
            var ocr = reader.GetDouble(11);
            var decisionMs = reader.GetDouble(12);
            var total = reader.GetDouble(13);
            var sqliteMs = Math.Max(0.0, total - (preprocess + detect + ocr + decisionMs));

            list.Add(new GatePassageRecord(
                PassageId: Guid.Parse(reader.GetString(0)),
                GateId: reader.GetString(1),
                Plate: reader.GetString(2),
                PlateFormat: Enum.Parse<PlateFormat>(reader.GetString(3), ignoreCase: true),
                VehicleType: Enum.Parse<VehicleType>(reader.GetString(4), ignoreCase: true),
                Decision: Enum.Parse<DecisionOutcome>(reader.GetString(5), ignoreCase: true),
                Confidence: reader.GetDouble(6),
                VotesCount: reader.GetInt32(7),
                OfflineMode: reader.GetInt32(8) == 1,
                StageTimings: new StageTimings(preprocess, detect, ocr, decisionMs, sqliteMs),
                CapturedAtUtc: ParseUtc(reader.GetString(14))));
        }

        return list;
    }

    public async Task<IReadOnlyList<OutboxMessage>> GetDueOutboxMessagesAsync(
        DateTimeOffset utcNow,
        int batchSize = 20,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var conn = await GetOrOpenWriterConnectionAsync(configureWalMode: false, cancellationToken).ConfigureAwait(false);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                IReadOnlyList<OutboxMessage> claimed;
                await using (var selectCmd = conn.CreateCommand())
                {
                    selectCmd.Transaction = tx;
                    selectCmd.CommandText = """
                        SELECT event_id, idempotency_key, event_type, payload_json,
                               status, attempt_count, max_attempts, next_attempt_utc,
                               last_error, created_at_utc, sent_at_utc
                        FROM outbox_events
                        WHERE status = 'Pending' AND next_attempt_utc <= $now
                        ORDER BY next_attempt_utc ASC, created_at_utc ASC
                        LIMIT $batchSize;
                        """;
                    selectCmd.Parameters.AddWithValue("$now", FormatUtc(utcNow));
                    selectCmd.Parameters.AddWithValue("$batchSize", Math.Clamp(batchSize, 1, 200));

                    claimed = await ReadOutboxMessagesAsync(selectCmd, cancellationToken).ConfigureAwait(false);
                }

                var leaseSeconds = _connectionFactory.Options.OutboxClaimLeaseSeconds;
                if (claimed.Count > 0 && leaseSeconds > 0)
                {
                    await using var leaseCmd = conn.CreateCommand();
                    leaseCmd.Transaction = tx;
                    leaseCmd.CommandText = """
                        UPDATE outbox_events
                        SET next_attempt_utc = $leaseUntil
                        WHERE event_id = $eventId;
                        """;
                    var pLeaseUntil = leaseCmd.Parameters.Add("$leaseUntil", SqliteType.Text);
                    pLeaseUntil.Value = FormatUtc(utcNow.AddSeconds(leaseSeconds));
                    var pEventId = leaseCmd.Parameters.Add("$eventId", SqliteType.Text);

                    for (var i = 0; i < claimed.Count; i++)
                    {
                        pEventId.Value = claimed[i].EventId.ToString("D");
                        await leaseCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }
                }

                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                return claimed;
            }
            catch
            {
                await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<OutboxMessage>> GetRecentOutboxMessagesAsync(
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT event_id, idempotency_key, event_type, payload_json,
                   status, attempt_count, max_attempts, next_attempt_utc,
                   last_error, created_at_utc, sent_at_utc
            FROM outbox_events
            ORDER BY created_at_utc DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));

        return await ReadOutboxMessagesAsync(cmd, cancellationToken).ConfigureAwait(false);
    }

    public async Task<OutboxCounts> GetOutboxCountsAsync(CancellationToken cancellationToken = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT status, COUNT(*)
            FROM outbox_events
            GROUP BY status;
            """;

        var pending = 0;
        var sent = 0;
        var deadLetter = 0;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var status = reader.GetString(0);
            var count = reader.GetInt32(1);

            if (string.Equals(status, nameof(OutboxStatus.Pending), StringComparison.OrdinalIgnoreCase))
            {
                pending = count;
            }
            else if (string.Equals(status, nameof(OutboxStatus.Sent), StringComparison.OrdinalIgnoreCase))
            {
                sent = count;
            }
            else if (string.Equals(status, nameof(OutboxStatus.DeadLetter), StringComparison.OrdinalIgnoreCase))
            {
                deadLetter = count;
            }
        }

        return new OutboxCounts(pending, sent, deadLetter);
    }

    public async Task MarkOutboxSentAsync(Guid eventId, DateTimeOffset sentAtUtc, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var conn = await GetOrOpenWriterConnectionAsync(configureWalMode: false, cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE outbox_events
                SET status = 'Sent',
                    sent_at_utc = $sentAtUtc,
                    last_error = NULL
                WHERE event_id = $eventId;
                """;
            cmd.Parameters.AddWithValue("$eventId", eventId.ToString("D"));
            cmd.Parameters.AddWithValue("$sentAtUtc", FormatUtc(sentAtUtc));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task MarkOutboxRetryAsync(
        Guid eventId,
        int attemptCount,
        DateTimeOffset nextAttemptUtc,
        string error,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var conn = await GetOrOpenWriterConnectionAsync(configureWalMode: false, cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE outbox_events
                SET status = 'Pending',
                    attempt_count = $attemptCount,
                    next_attempt_utc = $nextAttemptUtc,
                    last_error = $lastError
                WHERE event_id = $eventId;
                """;
            cmd.Parameters.AddWithValue("$eventId", eventId.ToString("D"));
            cmd.Parameters.AddWithValue("$attemptCount", attemptCount);
            cmd.Parameters.AddWithValue("$nextAttemptUtc", FormatUtc(nextAttemptUtc));
            cmd.Parameters.AddWithValue("$lastError", error);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task MarkOutboxDeadLetterAsync(
        Guid eventId,
        int attemptCount,
        string error,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var conn = await GetOrOpenWriterConnectionAsync(configureWalMode: false, cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE outbox_events
                SET status = 'DeadLetter',
                    attempt_count = $attemptCount,
                    last_error = $lastError
                WHERE event_id = $eventId;
                """;
            cmd.Parameters.AddWithValue("$eventId", eventId.ToString("D"));
            cmd.Parameters.AddWithValue("$attemptCount", attemptCount);
            cmd.Parameters.AddWithValue("$lastError", error);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<int> ResetPendingAttemptsToNowAsync(DateTimeOffset utcNow, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var conn = await GetOrOpenWriterConnectionAsync(configureWalMode: false, cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE outbox_events
                SET next_attempt_utc = $now
                WHERE status = 'Pending';
                """;
            cmd.Parameters.AddWithValue("$now", FormatUtc(utcNow));
            return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<int> ReplayDeadLettersAsync(DateTimeOffset utcNow, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var conn = await GetOrOpenWriterConnectionAsync(configureWalMode: false, cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE outbox_events
                SET status = 'Pending',
                    attempt_count = 0,
                    next_attempt_utc = $now,
                    last_error = NULL
                WHERE status = 'DeadLetter';
                """;
            cmd.Parameters.AddWithValue("$now", FormatUtc(utcNow));
            return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<RetentionCleanupResult> CleanupSentOutboxAndCheckpointAsync(
        DateTimeOffset olderThanUtc,
        CancellationToken cancellationToken = default,
        DateTimeOffset? passagesOlderThanUtc = null)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var conn = await GetOrOpenWriterConnectionAsync(configureWalMode: false, cancellationToken).ConfigureAwait(false);

            int deletedOutbox;
            await using (var deleteCmd = conn.CreateCommand())
            {
                deleteCmd.CommandText = """
                    DELETE FROM outbox_events
                    WHERE status = 'Sent' AND sent_at_utc IS NOT NULL AND sent_at_utc < $cutoff;
                    """;
                deleteCmd.Parameters.AddWithValue("$cutoff", FormatUtc(olderThanUtc));
                deletedOutbox = await deleteCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            var deletedPassages = 0;
            if (passagesOlderThanUtc.HasValue)
            {
                await using var passageDeleteCmd = conn.CreateCommand();
                passageDeleteCmd.CommandText = """
                    DELETE FROM gate_passages
                    WHERE captured_at_utc < $passageCutoff;
                    """;
                passageDeleteCmd.Parameters.AddWithValue("$passageCutoff", FormatUtc(passagesOlderThanUtc.Value));
                deletedPassages = await passageDeleteCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var ckptCmd = conn.CreateCommand())
            {
                ckptCmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                await ckptCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            return new RetentionCleanupResult(deletedOutbox, CheckpointExecuted: true, DeletedPassageRows: deletedPassages);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public void Dispose()
    {
        _writerConnection?.Dispose();
        _writerConnection = null;
        _connectionFactory.ClearPool();
        _instanceLockStream?.Dispose();
        _instanceLockStream = null;
        _writeLock.Dispose();
    }

    private async Task<SqliteConnection> GetOrOpenWriterConnectionAsync(
        bool configureWalMode,
        CancellationToken cancellationToken)
    {
        if (_writerConnection is { State: System.Data.ConnectionState.Open })
        {
            return _writerConnection;
        }

        _writerConnection?.Dispose();
        _writerConnection = await _connectionFactory
            .CreateOpenConnectionAsync(configureWalMode, cancellationToken)
            .ConfigureAwait(false);
        return _writerConnection;
    }

    private static async Task<IReadOnlyList<OutboxMessage>> ReadOutboxMessagesAsync(
        SqliteCommand cmd,
        CancellationToken cancellationToken)
    {
        var list = new List<OutboxMessage>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new OutboxMessage(
                EventId: Guid.Parse(reader.GetString(0)),
                IdempotencyKey: reader.GetString(1),
                EventType: reader.GetString(2),
                PayloadJson: reader.GetString(3),
                Status: Enum.Parse<OutboxStatus>(reader.GetString(4), ignoreCase: true),
                AttemptCount: reader.GetInt32(5),
                MaxAttempts: reader.GetInt32(6),
                NextAttemptUtc: ParseUtc(reader.GetString(7)),
                LastError: reader.IsDBNull(8) ? null : reader.GetString(8),
                CreatedAtUtc: ParseUtc(reader.GetString(9)),
                SentAtUtc: reader.IsDBNull(10) ? null : ParseUtc(reader.GetString(10))));
        }

        return list;
    }

    private static string FormatUtc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseUtc(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
