using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace DesktopAgent.Features.ResourceMonitoring;

internal sealed partial class ResourceSampleStore
{
    private readonly SemaphoreSlim learningGate = new(1, 1);
    private const string RamTarget = "ram_available_gib_5m";
    private const string CpuTarget = "cpu_mean_next_60s";
    private sealed record Pending(string Session, string Origin, string Target, DateTimeOffset Due,
        double Predicted, double? CurrentBaseline, double? MeanBaseline, long TotalRam);
    private sealed record Observation(DateTimeOffset At, double Ram, double? Cpu, long TotalRam);

    private static void InitializeLearningTables(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS resource_learning_samples (
                session_id TEXT NOT NULL, captured_at_utc TEXT NOT NULL,
                total_physical_bytes INTEGER NOT NULL, available_gib REAL NOT NULL,
                cpu_percent REAL NULL CHECK(cpu_percent BETWEEN 0 AND 100),
                PRIMARY KEY(session_id,captured_at_utc)
            );
            CREATE INDEX IF NOT EXISTS idx_learning_time ON resource_learning_samples(captured_at_utc);
            CREATE TABLE IF NOT EXISTS resource_process_samples (
                session_id TEXT NOT NULL, captured_at_utc TEXT NOT NULL, process_name TEXT NOT NULL,
                process_count INTEGER NOT NULL, working_set_bytes INTEGER NOT NULL,
                cpu_percent REAL NULL, ram_change_bytes INTEGER NULL, cpu_change_pp REAL NULL,
                process_count_change INTEGER NULL, observation_seconds REAL NULL,
                ram_rank INTEGER NULL, cpu_rank INTEGER NULL,
                PRIMARY KEY(session_id,captured_at_utc,process_name)
            );
            CREATE INDEX IF NOT EXISTS idx_process_samples_time ON resource_process_samples(captured_at_utc);
            CREATE TABLE IF NOT EXISTS resource_forecast_log (
                session_id TEXT NOT NULL, origin_utc TEXT NOT NULL, target TEXT NOT NULL,
                target_at_utc TEXT NOT NULL, method TEXT NOT NULL, model_id TEXT NULL,
                predicted_value REAL NOT NULL, baseline_current REAL NULL, baseline_mean REAL NULL,
                total_physical_bytes INTEGER NOT NULL,
                status TEXT NOT NULL DEFAULT 'pending' CHECK(status IN ('pending','matched','missing_data')),
                actual_value REAL NULL, actual_observation_at_utc TEXT NULL, actual_offset_seconds REAL NULL,
                error_value REAL NULL, absolute_error REAL NULL, squared_error REAL NULL,
                baseline_current_absolute_error REAL NULL, baseline_mean_absolute_error REAL NULL,
                resolved_at_utc TEXT NULL, missing_reason TEXT NULL,
                PRIMARY KEY(session_id,origin_utc,target)
            );
            CREATE INDEX IF NOT EXISTS idx_forecast_pending ON resource_forecast_log(status,target_at_utc);
            CREATE INDEX IF NOT EXISTS idx_forecast_origin ON resource_forecast_log(origin_utc);
            """;
        command.ExecuteNonQuery();
    }

    internal async Task RecordLearningAsync(string session, ResourceSample sample,
        IReadOnlyList<ResourceProcessUsage> ramProcesses, IReadOnlyList<ResourceProcessUsage> cpuProcesses,
        IReadOnlyList<ResourceSample> history, MemoryForecast memory, CpuForecast cpu,
        CancellationToken stop)
    {
        await InitializeAsync(stop).ConfigureAwait(false);
        await learningGate.WaitAsync(stop).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                using var connection = new SqliteConnection(connectionString); connection.Open();
                using var transaction = connection.BeginTransaction(deferred: false);
                using var command = connection.CreateCommand(); command.Transaction = transaction;
                command.CommandText = """
                    INSERT OR IGNORE INTO resource_learning_samples
                        (session_id,captured_at_utc,total_physical_bytes,available_gib,cpu_percent)
                    VALUES($session,$at,$total,$ram,$cpu);
                    """;
                Add(command, "$session", session); Add(command, "$at", Stamp(sample.CapturedAtUtc));
                Add(command, "$total", sample.TotalPhysicalBytes); Add(command, "$ram", sample.AvailablePhysicalBytes / MemoryFeatures.GiB);
                Add(command, "$cpu", sample.CpuUsagePercent); command.ExecuteNonQuery();

                var selected = ramProcesses.Take(5).Concat(cpuProcesses.Take(5)).GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First());
                foreach (var item in selected)
                {
                    stop.ThrowIfCancellationRequested();
                    using var process = connection.CreateCommand(); process.Transaction = transaction;
                    process.CommandText = """
                        INSERT OR IGNORE INTO resource_process_samples
                        (session_id,captured_at_utc,process_name,process_count,working_set_bytes,cpu_percent,
                         ram_change_bytes,cpu_change_pp,process_count_change,observation_seconds,ram_rank,cpu_rank)
                        VALUES($session,$at,$name,$count,$ram,$cpu,$ramChange,$cpuChange,$countChange,$seconds,$ramRank,$cpuRank);
                        """;
                    Add(process, "$session", session); Add(process, "$at", Stamp(sample.CapturedAtUtc)); Add(process, "$name", item.Name);
                    Add(process, "$count", item.ProcessCount); Add(process, "$ram", item.WorkingSetBytes); Add(process, "$cpu", item.CpuUsagePercent);
                    Add(process, "$ramChange", item.WorkingSetChangeBytes); Add(process, "$cpuChange", item.CpuChangePercentagePoints);
                    Add(process, "$countChange", item.ProcessCountChange); Add(process, "$seconds", item.ObservationSeconds);
                    Add(process, "$ramRank", Rank(ramProcesses, item.Name)); Add(process, "$cpuRank", Rank(cpuProcesses, item.Name));
                    process.ExecuteNonQuery();
                }
                if (memory.PredictedAvailableBytes is { } ramPrediction)
                {
                    double? mean = history.Count == 0 ? null : history.Where(s => s.CapturedAtUtc >= sample.CapturedAtUtc.AddSeconds(-60))
                        .Select(s => (double?)(s.AvailablePhysicalBytes / MemoryFeatures.GiB)).Average();
                    InsertForecast(connection, transaction, session, sample, RamTarget, 300, memory.Method.ToString(), memory.ModelId,
                        ramPrediction / MemoryFeatures.GiB, sample.AvailablePhysicalBytes / MemoryFeatures.GiB, mean);
                }
                if (cpu.PredictedMeanPercent is { } cpuPrediction && double.IsFinite(cpuPrediction))
                {
                    double? mean = history.Where(s => s.CapturedAtUtc >= sample.CapturedAtUtc.AddSeconds(-60) && s.CpuUsagePercent is not null)
                        .Select(s => s.CpuUsagePercent).Average();
                    InsertForecast(connection, transaction, session, sample, CpuTarget, 60, cpu.Method.ToString(), cpu.ModelId,
                        cpuPrediction, sample.CpuUsagePercent, mean);
                }
                ResolveForecasts(connection, transaction, sample.CapturedAtUtc, stop);
                command.Parameters.Clear();
                command.CommandText = """
                    DELETE FROM resource_process_samples WHERE captured_at_utc < $cutoff;
                    DELETE FROM resource_learning_samples WHERE captured_at_utc < $cutoff;
                    DELETE FROM resource_forecast_log WHERE origin_utc < $cutoff;
                    """;
                Add(command, "$cutoff", Stamp(DateTimeOffset.UtcNow - Retention)); command.ExecuteNonQuery();
                stop.ThrowIfCancellationRequested(); transaction.Commit();
            }, stop).ConfigureAwait(false);
        }
        finally { learningGate.Release(); }
    }

    private static int? Rank(IReadOnlyList<ResourceProcessUsage> items, string name)
    {
        for (int i = 0; i < Math.Min(items.Count, 5); i++) if (items[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return i + 1;
        return null;
    }

    private static void InsertForecast(SqliteConnection connection, SqliteTransaction transaction, string session, ResourceSample sample,
        string target, int horizon, string method, string? modelId, double predicted, double? current, double? mean)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = """
            INSERT OR IGNORE INTO resource_forecast_log
            (session_id,origin_utc,target,target_at_utc,method,model_id,predicted_value,baseline_current,baseline_mean,total_physical_bytes)
            VALUES($session,$origin,$target,$due,$method,$model,$predicted,$current,$mean,$total);
            """;
        Add(command, "$session", session); Add(command, "$origin", Stamp(sample.CapturedAtUtc)); Add(command, "$target", target);
        Add(command, "$due", Stamp(sample.CapturedAtUtc.AddSeconds(horizon))); Add(command, "$method", method); Add(command, "$model", modelId);
        Add(command, "$predicted", predicted); Add(command, "$current", current); Add(command, "$mean", mean); Add(command, "$total", sample.TotalPhysicalBytes);
        command.ExecuteNonQuery();
    }

    private static void ResolveForecasts(SqliteConnection connection, SqliteTransaction transaction, DateTimeOffset now, CancellationToken stop)
    {
        var pending = new List<Pending>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT session_id,origin_utc,target,target_at_utc,predicted_value,baseline_current,baseline_mean,total_physical_bytes
                FROM resource_forecast_log WHERE status='pending' AND target_at_utc <= $mature
                ORDER BY target_at_utc LIMIT 100;
                """;
            Add(command, "$mature", Stamp(now.AddSeconds(-30)));
            using var reader = command.ExecuteReader();
            while (reader.Read()) pending.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture), reader.GetDouble(4),
                reader.IsDBNull(5) ? null : reader.GetDouble(5), reader.IsDBNull(6) ? null : reader.GetDouble(6), reader.GetInt64(7)));
        }
        foreach (var forecast in pending)
        {
            stop.ThrowIfCancellationRequested();
            DateTimeOffset origin = DateTimeOffset.Parse(forecast.Origin, CultureInfo.InvariantCulture);
            var observations = ReadObservations(connection, transaction, forecast.Session,
                forecast.Target == RamTarget ? forecast.Due.AddSeconds(-15) : origin, forecast.Due.AddSeconds(25));
            double? actual = null; DateTimeOffset? observedAt = null;
            if (forecast.Target == RamTarget)
            {
                var nearest = observations.Where(s => s.TotalRam == forecast.TotalRam && Math.Abs((s.At - forecast.Due).TotalSeconds) <= 15)
                    .OrderBy(s => Math.Abs((s.At - forecast.Due).TotalSeconds)).FirstOrDefault();
                if (nearest is not null) { actual = nearest.Ram; observedAt = nearest.At; }
            }
            else if (forecast.Target == CpuTarget && observations.Count > 1 && observations[0].At == origin)
            {
                DateTimeOffset previous = origin; double weighted = 0;
                foreach (var observation in observations.Skip(1))
                {
                    if (observation.Cpu is not { } cpu || !double.IsFinite(cpu) || cpu is < 0 or > 100 ||
                        observation.At <= previous || observation.At - previous > TimeSpan.FromSeconds(25)) break;
                    var end = observation.At < forecast.Due ? observation.At : forecast.Due;
                    weighted += cpu * (end - previous).TotalSeconds;
                    if (observation.At >= forecast.Due) { actual = weighted / 60; observedAt = observation.At; break; }
                    previous = observation.At;
                }
            }
            using var update = connection.CreateCommand(); update.Transaction = transaction;
            update.CommandText = """
                UPDATE resource_forecast_log SET status=$status, actual_value=$actual,actual_observation_at_utc=$observed,
                actual_offset_seconds=$offset,error_value=$error,absolute_error=$absolute,squared_error=$square,
                baseline_current_absolute_error=$currentError,baseline_mean_absolute_error=$meanError,
                resolved_at_utc=$resolved,missing_reason=$reason
                WHERE session_id=$session AND origin_utc=$origin AND target=$target AND status='pending';
                """;
            double? error = actual is { } a ? forecast.Predicted - a : null;
            Add(update, "$status", actual is null ? "missing_data" : "matched"); Add(update, "$actual", actual);
            Add(update, "$observed", observedAt is { } at ? Stamp(at) : null); Add(update, "$offset", (observedAt - forecast.Due)?.TotalSeconds);
            Add(update, "$error", error); Add(update, "$absolute", error is { } e ? Math.Abs(e) : null); Add(update, "$square", error * error);
            Add(update, "$currentError", actual is { } ac && forecast.CurrentBaseline is { } b ? Math.Abs(b - ac) : null);
            Add(update, "$meanError", actual is { } av && forecast.MeanBaseline is { } m ? Math.Abs(m - av) : null);
            Add(update, "$resolved", Stamp(now)); Add(update, "$reason", actual is null ? "same_session_observation_missing_or_gap" : null);
            Add(update, "$session", forecast.Session); Add(update, "$origin", forecast.Origin); Add(update, "$target", forecast.Target);
            update.ExecuteNonQuery();
        }
    }

    private static List<Observation> ReadObservations(SqliteConnection connection, SqliteTransaction transaction,
        string session, DateTimeOffset from, DateTimeOffset until)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = """
            SELECT captured_at_utc,available_gib,cpu_percent,total_physical_bytes FROM resource_learning_samples
            WHERE session_id=$session AND captured_at_utc >= $from AND captured_at_utc <= $until ORDER BY captured_at_utc;
            """;
        Add(command, "$session", session); Add(command, "$from", Stamp(from)); Add(command, "$until", Stamp(until));
        using var reader = command.ExecuteReader(); var rows = new List<Observation>();
        while (reader.Read()) rows.Add(new(DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture),
            reader.GetDouble(1), reader.IsDBNull(2) ? null : reader.GetDouble(2), reader.GetInt64(3)));
        return rows;
    }

    private static string Stamp(DateTimeOffset at) => at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    private static void Add(SqliteCommand command, string name, object? value) => command.Parameters.AddWithValue(name, value ?? DBNull.Value);
}
