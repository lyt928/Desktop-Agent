using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DesktopAgent.Common.Events;
using Microsoft.Data.Sqlite;

internal static class RangeQueryTests
{
    internal static async Task RunAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "DesktopAgent-RF08-range-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var provider = new LocalProvider(Path.Combine(root, "range.db"));
            DateOnly[] dates = [new(2026, 3, 8), new(2026, 11, 1)];
            foreach (var day in dates)
            {
                for (int hour = -48; hour <= 48; hour += 6)
                {
                    var start = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddHours(hour);
                    await provider.CreateAsync(new WorkItem { Type = WorkItemType.Event, Title = "point", StartAt = start });
                    await provider.CreateAsync(new WorkItem { Type = WorkItemType.Event, Title = "span", StartAt = start, EndAt = start.AddHours(6), RecurrenceRule = "FREQ=DAILY" });
                }
                for (int offset = -2; offset <= 2; offset++)
                    await provider.CreateAsync(new WorkItem { Type = WorkItemType.Event, Title = "all-day", AllDay = true, StartDate = day.AddDays(offset), EndDateExclusive = day.AddDays(offset + 2) });
            }
            var all = await provider.ListAsync(new WorkItemQuery { Type = WorkItemType.Event });
            foreach (var day in dates)
            foreach (string zone in new[] { "UTC", "Asia/Seoul", "America/New_York" })
            {
                var query = new WorkItemQuery { Type = WorkItemType.Event, StartDate = day, EndDateExclusive = day.AddDays(1), TimeZoneId = zone };
                var range = query.GetUtcRange();
                var expected = all.Where(item => query.Includes(item, range.StartUtc, range.EndUtc)).Select(item => item.Id).ToArray();
                var measured = await provider.MeasureListAsync(query);
                if (!measured.Items.Select(item => item.Id).SequenceEqual(expected) || measured.RowsRead >= all.Count)
                    throw new InvalidOperationException("SQL range filtering changed boundary/order semantics: " + zone);
                Console.WriteLine("PASS RF08: bounded event query matches original filtering across DST, points, spans, all-day and recurrence anchors: " + zone);
            }
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(root, recursive: true); }
    }
}
