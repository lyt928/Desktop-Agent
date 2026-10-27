using System.Globalization;
using DesktopAgent.Features.ResourceMonitoring;
using Microsoft.Data.Sqlite;

namespace DesktopAgent.ResourceAnalysis;

internal sealed record SampleReadResult(int RawRows, int InvalidRows, int DuplicateRows, ResourceSample[] Samples);

internal static class SampleReader
{
    public static SampleReadResult Read(string databasePath)
    {
        string path = Path.GetFullPath(databasePath);
        if (!File.Exists(path))
            throw new FileNotFoundException("수집 DB가 없습니다. 모니터링을 켜서 기록을 모은 뒤 실행하세요.", path);

        // Never use ResourceSampleStore: initializing it creates schema and prunes old samples.
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        connection.Open();
        using (var queryOnly = connection.CreateCommand())
        {
            queryOnly.CommandText = "PRAGMA query_only=ON;";
            queryOnly.ExecuteNonQuery();
        }
        // A deferred transaction provides a consistent snapshot while collection continues.
        using var transaction = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT captured_at_utc, total_physical_bytes, available_physical_bytes
            FROM resource_samples;
            """;
        using var reader = command.ExecuteReader();
        int raw = 0;
        int invalid = 0;
        var samples = new List<ResourceSample>();
        while (reader.Read())
        {
            raw++;
            if (reader.GetValue(0) is not string timestamp ||
                !DateTimeOffset.TryParseExact(timestamp, "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out DateTimeOffset captured) ||
                reader.GetValue(1) is not long total || total <= 0 ||
                reader.GetValue(2) is not long available || available < 0 || available > total)
            {
                invalid++;
                continue;
            }
            samples.Add(new ResourceSample(captured.ToUniversalTime(), total, available));
        }

        // Different offset strings can describe the same instant despite the TEXT primary key.
        // Reject every copy of an ambiguous instant instead of silently choosing one value.
        var groups = samples.GroupBy(s => s.CapturedAtUtc).ToArray();
        int duplicates = groups.Where(g => g.Count() > 1).Sum(g => g.Count());
        ResourceSample[] unique = groups.Where(g => g.Count() == 1).Select(g => g.Single())
            .OrderBy(s => s.CapturedAtUtc).ToArray();
        return new SampleReadResult(raw, invalid, duplicates, unique);
    }
}
