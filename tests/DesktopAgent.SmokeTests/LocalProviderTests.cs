using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using DesktopAgent.Common.Events;
using Microsoft.Data.Sqlite;

internal static class LocalProviderTests
{
    public static async Task RunAsync()
    {
        SharedBoundaryTests.Run();
        await RangeQueryTests.RunAsync();
        string testDirectory = Path.Combine(
            Path.GetTempPath(),
            "DesktopAgent-LocalProviderTests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDirectory);

        try
        {
            string databasePath = Path.Combine(testDirectory, "work-items.db");
            var provider = new LocalProvider(databasePath);
            string expectedDefaultPath = Path.GetFullPath(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DesktopAgent",
                "desktop-agent.db"));
            Check(new LocalProvider().DatabasePath == expectedDefaultPath,
                "uses the LocalAppData database path by default");
            await provider.InitializeAsync();
            Check(File.Exists(databasePath), "initializes an isolated SQLite database");

            var workDate = new DateOnly(2026, 10, 6);
            var eventStart = new DateTimeOffset(2026, 10, 6, 15, 0, 0, TimeSpan.FromHours(9));
            var meeting = new WorkItem
            {
                Type = WorkItemType.Event,
                Title = "팀 회의",
                StartAt = eventStart,
                EndAt = eventStart.AddHours(1),
                TimeZoneId = TimeZoneInfo.Local.Id,
                RecurrenceRule = "FREQ=WEEKLY;BYDAY=TU",
                Status = WorkItemStatus.Pending,
                Source = WorkItemSource.Chat
            };
            var allDayEvent = new WorkItem
            {
                Type = WorkItemType.Event,
                Title = "워크숍",
                AllDay = true,
                StartDate = workDate,
                EndDateExclusive = workDate.AddDays(1),
                Source = WorkItemSource.Meeting
            };
            var todo = new WorkItem
            {
                Type = WorkItemType.Todo,
                Title = "회의록 정리",
                DueDate = workDate,
                Source = WorkItemSource.Voice
            };
            var memo = new WorkItem
            {
                Type = WorkItemType.Memo,
                Title = "회의 준비물",
                Body = "노트북과 어댑터",
                Source = WorkItemSource.Clipboard
            };

            await provider.CreateAsync(meeting);
            await provider.CreateAsync(allDayEvent);
            await provider.CreateAsync(todo);
            await provider.CreateAsync(memo);

            WorkItem readMeeting = await provider.GetAsync(meeting.Id)
                ?? throw new InvalidOperationException("The created event could not be read.");
            Check(readMeeting.Id == meeting.Id, "reads a created event by ID");
            Check(readMeeting.StartAt == eventStart.ToUniversalTime(), "stores timed event values in UTC");
            Check(readMeeting.Status == WorkItemStatus.Pending && readMeeting.Source == WorkItemSource.Chat,
                "round-trips pending status and source");
            Check(readMeeting.TimeZoneId == TimeZoneInfo.Local.Id &&
                  readMeeting.RecurrenceRule == "FREQ=WEEKLY;BYDAY=TU",
                "round-trips time zone and recurrence rule");

            bool updated = await provider.UpdateAsync(meeting with
            {
                Title = "주간 팀 회의",
                Status = WorkItemStatus.Confirmed
            });
            WorkItem? confirmedMeeting = await provider.GetAsync(meeting.Id);
            Check(updated && confirmedMeeting is
                { Title: "주간 팀 회의", Status: WorkItemStatus.Confirmed },
                "updates an event and confirms its status");

            IReadOnlyList<WorkItem> allItems = await provider.ListAsync();
            Check(allItems.Count == 4, "lists event, todo, and memo records");

            var sameDayEvents = await provider.ListAsync(new WorkItemQuery
            {
                Type = WorkItemType.Event,
                StartDate = workDate,
                EndDateExclusive = workDate.AddDays(1),
                TimeZoneId = TimeZoneInfo.Local.Id
            });
            Check(sameDayEvents.Count == 2, "lists timed and all-day events in a date range");

            var followingDayEvents = await provider.ListAsync(new WorkItemQuery
            {
                Type = WorkItemType.Event,
                StartDate = workDate.AddDays(1),
                EndDateExclusive = workDate.AddDays(2),
                TimeZoneId = TimeZoneInfo.Local.Id
            });
            Check(followingDayEvents.Count == 0, "treats the all-day end date as exclusive");

            var sameDayTodos = await provider.ListAsync(new WorkItemQuery
            {
                Type = WorkItemType.Todo,
                StartDate = workDate,
                EndDateExclusive = workDate.AddDays(1),
                TimeZoneId = TimeZoneInfo.Local.Id
            });
            Check(sameDayTodos.Count == 1 && sameDayTodos[0].DueDate == workDate,
                "lists a todo by its date-only due value");

            var reopenedProvider = new LocalProvider(databasePath);
            WorkItem? persistedMeeting = await reopenedProvider.GetAsync(meeting.Id);
            WorkItem? persistedMemo = await reopenedProvider.GetAsync(memo.Id);
            Check(persistedMeeting?.Status == WorkItemStatus.Confirmed &&
                  persistedMemo?.Body == "노트북과 어댑터",
                "preserves updated records after reopening the database");

            bool deleted = await reopenedProvider.DeleteAsync(memo.Id);
            bool existsAfterDelete = await reopenedProvider.GetAsync(memo.Id) is not null;
            bool deletedAgain = await reopenedProvider.DeleteAsync(memo.Id);
            Check(deleted && !existsAfterDelete && !deletedAgain,
                "deletes a memo and reports missing records consistently");

            string restartDatabasePath = Path.Combine(testDirectory, "process-restart.db");
            await RunChildProcessAsync("--storage-seed", restartDatabasePath);
            await RunChildProcessAsync("--storage-verify", restartDatabasePath);
            Console.WriteLine("PASS: preserves records after process exit and relaunch");
            await T32PersistenceTests.RunAsync();
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    public static async Task RunPersistenceCommandAsync(string operation, string databasePath)
    {
        var provider = new LocalProvider(databasePath);
        var knownId = Guid.Parse("af2fbdc2-375f-4e31-9b32-c827ef106dfa");

        if (operation == "--storage-seed")
        {
            await provider.CreateAsync(new WorkItem
            {
                Id = knownId,
                Type = WorkItemType.Event,
                Title = "Process persistence marker",
                StartAt = new DateTimeOffset(2026, 10, 6, 15, 0, 0, TimeSpan.FromHours(9)),
                Status = WorkItemStatus.Confirmed,
                Source = WorkItemSource.Manual
            });
            Check(File.Exists(databasePath), "child process creates persistence database");
            return;
        }

        if (operation == "--storage-verify")
        {
            WorkItem? item = await provider.GetAsync(knownId);
            Check(item is { Title: "Process persistence marker", Status: WorkItemStatus.Confirmed },
                "new child process reads persisted record");
            return;
        }

        throw new ArgumentException("Unknown storage persistence operation.", nameof(operation));
    }

    private static async Task RunChildProcessAsync(string operation, string databasePath)
    {
        string executable = Environment.ProcessPath
            ?? throw new InvalidOperationException("Could not locate the smoke-test executable.");
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add(operation);
        startInfo.ArgumentList.Add(databasePath);

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start the storage persistence child process.");
        Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
        Task<string> errorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        string output = await outputTask;
        string error = await errorTask;
        Console.Write(output);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Storage child process failed: {error}");
    }

    private static void Check(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException($"FAIL: {description}");

        Console.WriteLine($"PASS: {description}");
    }
}
