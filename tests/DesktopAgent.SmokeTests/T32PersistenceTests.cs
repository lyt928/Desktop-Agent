using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Notifications;
using Microsoft.Data.Sqlite;

internal static class T32PersistenceTests
{
    private const string Prefix = "DesktopAgent-T32Tests-";
    private static readonly Guid EventId = Guid.Parse("493975ed-dfaf-4bb9-ad7b-39a5ac4bffdf");
    private static readonly Guid TodoId = Guid.Parse("a94dcffc-eeb5-44fa-b075-156c0cd2dff6");
    private static readonly Guid MemoId = Guid.Parse("b1fe2298-0585-42d2-8c16-3e161ea83db0");
    private static readonly DateTimeOffset Start = new(2026, 10, 19, 15, 0, 0, TimeSpan.FromHours(9));

    public static async Task RunAsync()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string root = Path.Combine(local, Prefix + Guid.NewGuid().ToString("N"));
        if (Directory.Exists(root)) throw new IOException("Test directory already exists.");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "ownership.txt"), "T32 synthetic fixture only");
        try
        {
            string database = Path.Combine(root, "desktop-agent.db");
            RequireOwned(database);
            Check(Path.GetDirectoryName(new LocalProvider().DatabasePath) == Path.Combine(local, "DesktopAgent"),
                "runtime default selects LocalAppData/DesktopAgent without opening the user database");
            await ChildAsync("--t32-seed", database);
            await ChildAsync("--t32-verify", database);
            var reopened = new LocalProvider(database);
            Check((await reopened.GetAsync(EventId))?.Status == WorkItemStatus.Confirmed,
                "LocalAppData records survive two process exits and confirmation update");
            Check((await reopened.RecordNotificationsAsync(new[] { Key(), LaterKey() })).Count == 0,
                "both notification timestamps stay deduplicated after process exit");
            Check(Scalar(database, "PRAGMA integrity_check") == "ok", "LocalAppData SQLite integrity check passes");

            string cancelled = Path.Combine(root, "cancelled.db");
            using (var stop = new CancellationTokenSource())
            {
                stop.Cancel();
                bool rejected = false;
                try { await new LocalProvider(cancelled).InitializeAsync(stop.Token); }
                catch (OperationCanceledException) { rejected = true; }
                Check(rejected && !File.Exists(cancelled), "pre-cancelled initialization creates no database");
            }
            await SchemaGuardsAsync(root);
            string concurrent = Path.Combine(root, "concurrent.db");
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => new LocalProvider(concurrent).InitializeAsync()));
            Check(Scalar(concurrent, "PRAGMA user_version") == LocalProvider.CurrentSchemaVersion.ToString() && Scalar(concurrent, "PRAGMA integrity_check") == "ok",
                "independent providers initialize one fresh database concurrently without schema races");
            string processConcurrent = Path.Combine(root, "process-concurrent.db");
            await Task.WhenAll(ChildAsync("--t32-init", processConcurrent), ChildAsync("--t32-init", processConcurrent));
            Check(Scalar(processConcurrent, "PRAGMA user_version") == LocalProvider.CurrentSchemaVersion.ToString() && Scalar(processConcurrent, "PRAGMA integrity_check") == "ok",
                "two separate processes initialize the same LocalAppData fixture safely");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("T32 primary failure: " + ex);
            throw;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            RequireOwned(Path.Combine(root, "desktop-agent.db"));
            if (Directory.EnumerateDirectories(root).Any()) throw new IOException("Unexpected test subdirectory; refusing cleanup.");
            Directory.Delete(root, recursive: true);
        }
    }

    private static NotificationKey Key() => new(EventId, NotificationKind.StartReminder, Start.AddMinutes(-10));
    private static NotificationKey LaterKey() => Key() with { ScheduledForUtc = Key().ScheduledForUtc.AddMinutes(5) };

    public static async Task<int> ProcessAsync(string command, string path)
    {
        RequireOwned(path);
        var provider = new LocalProvider(path);
        if (command == "--t32-init")
        {
            await provider.InitializeAsync();
            Check(Scalar(path, "PRAGMA user_version") == LocalProvider.CurrentSchemaVersion.ToString(), "independent process initializes supported schema");
            return 0;
        }
        if (command == "--t32-seed")
        {
            await provider.CreateAsync(new WorkItem { Id = EventId, Type = WorkItemType.Event, Title = "T32 합성 일정",
                StartAt = Start, TimeZoneId = "Asia/Seoul", Status = WorkItemStatus.Pending, Source = WorkItemSource.Chat,
                RecurrenceRule = "FREQ=WEEKLY;BYDAY=MO", RemindAt = Key().ScheduledForUtc });
            await provider.CreateAsync(new WorkItem { Id = TodoId, Type = WorkItemType.Todo, Title = "T32 합성 Todo",
                DueDate = new DateOnly(2026, 10, 19), Source = WorkItemSource.Manual });
            await provider.CreateAsync(new WorkItem { Id = MemoId, Type = WorkItemType.Memo, Title = "T32 공통 자료형",
                Body = "합성 본문 — T30 화면에 영속 메모를 연결하지 않음", Source = WorkItemSource.Clipboard });
            await provider.CreateAsync(new WorkItem { Type = WorkItemType.Event, Title = "T32 합성 종일",
                AllDay = true, StartDate = new DateOnly(2026, 10, 19), EndDateExclusive = new DateOnly(2026, 10, 20) });
            Check((await provider.RecordNotificationsAsync(new[] { Key() })).Count == 1,
                "first process persists notification key in actual LocalAppData fixture");
            Check(File.Exists(path), "first process creates only the injected LocalAppData database");
            return 0;
        }
        if (command != "--t32-verify") throw new ArgumentException("Unknown T32 command.");
        var items = await provider.ListAsync();
        var item = await provider.GetAsync(EventId);
        Check(items.Count == 4 && item is { Title: "T32 합성 일정", Status: WorkItemStatus.Pending },
            "new process restores all shared record types and pending status");
        Check(item!.StartAt?.Offset == TimeSpan.Zero && item.StartAt == Start && item.EndAt == null &&
            item.TimeZoneId == "Asia/Seoul" && item.RecurrenceRule == "FREQ=WEEKLY;BYDAY=MO" && item.Source == WorkItemSource.Chat,
            "new process preserves UTC point time, zone, recurrence and source");
        Check(items.Single(x => x.Id == TodoId).DueDate == new DateOnly(2026, 10, 19) &&
            items.Single(x => x.Id == MemoId).Body == "합성 본문 — T30 화면에 영속 메모를 연결하지 않음" &&
            items.Single(x => x.AllDay).EndDateExclusive == new DateOnly(2026, 10, 20),
            "date-only Todo, all-day exclusive end and Unicode body survive relaunch");
        Check((await provider.RecordNotificationsAsync(new[] { Key() with { ScheduledForUtc = Key().ScheduledForUtc.ToUniversalTime() } })).Count == 0,
            "same instant with UTC offset cannot duplicate persisted notification key");
        Check((await provider.RecordNotificationsAsync(new[] { LaterKey() })).Count == 1,
            "a different scheduled timestamp can be recorded without changing the original key");
        Check(await provider.UpdateAsync(item! with { Status = WorkItemStatus.Confirmed }), "new process confirms existing item without copying it");
        return 0;
    }

    private static async Task SchemaGuardsAsync(string root)
    {
        string future = Path.Combine(root, "future.db");
        Execute(future, "CREATE TABLE future_data(value TEXT); INSERT INTO future_data VALUES('T32 sentinel'); PRAGMA user_version=99;");
        byte[] before = File.ReadAllBytes(future);
        bool refused = false;
        try { await new LocalProvider(future).InitializeAsync(); } catch (InvalidOperationException) { refused = true; }
        Check(refused && Scalar(future, "PRAGMA user_version") == "99" && Scalar(future, "SELECT value FROM future_data") == "T32 sentinel",
            "unsupported future schema fails closed and preserves its records");
        SqliteConnection.ClearAllPools();
        Check(File.ReadAllBytes(future).SequenceEqual(before) && Scalar(future, "PRAGMA journal_mode") == "delete",
            "unsupported schema is rejected before any database or journal mode mutation");

        string migration = Path.Combine(root, "migration.db");
        await new LocalProvider(migration).CreateAsync(new WorkItem { Id = MemoId, Type = WorkItemType.Memo, Title = "T32 migration sentinel" });
        Execute(migration, "DROP TABLE notification_delivery; DROP TABLE notification_log; CREATE INDEX ix_notification_log_created ON work_items(title); PRAGMA user_version=1;");
        bool failed = false;
        try { await new LocalProvider(migration).InitializeAsync(); } catch (SqliteException) { failed = true; }
        Check(failed && Scalar(migration, "PRAGMA user_version") == "1" &&
            Scalar(migration, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='notification_log'") == "0" &&
            Scalar(migration, "SELECT title FROM work_items") == "T32 migration sentinel",
            "mid-migration DDL failure rolls back schema version and new table while preserving data");
        Execute(migration, "DROP INDEX ix_notification_log_created;");
        var retry = new LocalProvider(migration);
        await retry.InitializeAsync();
        Check(Scalar(migration, "PRAGMA user_version") == LocalProvider.CurrentSchemaVersion.ToString() && (await retry.GetAsync(MemoId))?.Title == "T32 migration sentinel",
            "migration retries safely after the injected cause is removed");
        string corrupt = Path.Combine(root, "corrupt.db");
        File.WriteAllText(corrupt, "T32 deliberately invalid SQLite fixture");
        byte[] corruptBytes = File.ReadAllBytes(corrupt);
        bool corruptRejected = false;
        try { await new LocalProvider(corrupt).InitializeAsync(); } catch (SqliteException) { corruptRejected = true; }
        SqliteConnection.ClearAllPools();
        Check(corruptRejected && File.ReadAllBytes(corrupt).SequenceEqual(corruptBytes), "corrupt database is not replaced or silently reset");
    }

    private static void RequireOwned(string path)
    {
        string root = Path.GetDirectoryName(Path.GetFullPath(path))!;
        string local = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)).TrimEnd(Path.DirectorySeparatorChar);
        if (Path.GetDirectoryName(root) != local || !Path.GetFileName(root).StartsWith(Prefix, StringComparison.Ordinal) ||
            (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0 ||
            File.ReadAllText(Path.Combine(root, "ownership.txt")) != "T32 synthetic fixture only")
            throw new InvalidOperationException("Refusing access outside the owned T32 fixture.");
    }
    private static string Scalar(string path, string sql)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open(); using var command = db.CreateCommand(); command.CommandText = sql;
        return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture)!;
    }
    private static void Execute(string path, string sql)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open(); using var command = db.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery();
    }
    private static async Task ChildAsync(string command, string path)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add(command); info.ArgumentList.Add(path);
        using var child = Process.Start(info)!;
        Task<string> output = child.StandardOutput.ReadToEndAsync(), error = child.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try { await child.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { child.Kill(); await child.WaitForExitAsync(); throw; }
        Console.Write(await output);
        if (child.ExitCode != 0) throw new InvalidOperationException("T32 child failed: " + await error);
    }
    private static void Check(bool passed, string text)
    { if (!passed) throw new InvalidOperationException("FAIL T32: " + text); Console.WriteLine("PASS T32: " + text); }
}
