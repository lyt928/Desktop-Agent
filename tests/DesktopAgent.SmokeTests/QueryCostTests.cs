using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DesktopAgent.Common.Events;
using Microsoft.Data.Sqlite;

internal static class QueryCostTests
{
    internal static async Task RunAsync()
    {
        // Synthetic, disposable data only. Population/warm-up are excluded from timings.
        string root = Path.Combine(Path.GetTempPath(), "DesktopAgent-RF08-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var provider = new LocalProvider(Path.Combine(root, "cost.db"));
            await provider.InitializeAsync();
            int populated = 0;
            foreach (int size in new[] { 1000, 10000, 50000 })
            {
                using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = provider.DatabasePath }.ToString()))
                {
                    connection.Open(); using var transaction = connection.BeginTransaction();
                    using var insert = connection.CreateCommand(); insert.Transaction = transaction;
                    insert.CommandText = "INSERT INTO work_items(id,type,title,start_at_utc,end_at_utc,status,source,created_at_utc,updated_at_utc) VALUES($id,'event','synthetic',$start,$end,'confirmed','manual',$start,$start)";
                    insert.Parameters.Add("$id", SqliteType.Text); insert.Parameters.Add("$start", SqliteType.Text); insert.Parameters.Add("$end", SqliteType.Text);
                    for (int i = populated; i < size; i++)
                    {
                        var start = new DateTime(2010, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(i % 3650);
                        insert.Parameters["$id"].Value = Guid.NewGuid().ToString();
                        insert.Parameters["$start"].Value = start.ToString("O", CultureInfo.InvariantCulture);
                        insert.Parameters["$end"].Value = start.AddHours(1).ToString("O", CultureInfo.InvariantCulture);
                        insert.ExecuteNonQuery();
                    }
                    transaction.Commit();
                }
                populated = size;
                var day = new DateOnly(2010, 1, 1).AddDays(500);
                var query = new WorkItemQuery { Type = WorkItemType.Event, StartDate = day, EndDateExclusive = day.AddDays(1), TimeZoneId = "UTC" };
                await provider.ListAsync(query);
                double[] samples = new double[5]; int returned = 0, rowsRead = 0;
                for (int i = 0; i < samples.Length; i++)
                {
                    var watch = Stopwatch.StartNew(); var result = await provider.MeasureListAsync(query); watch.Stop();
                    samples[i] = watch.Elapsed.TotalMilliseconds; returned = result.Items.Count; rowsRead = result.RowsRead;
                    if (returned != Enumerable.Range(0, size).Count(n => n % 3650 == 500)) throw new InvalidOperationException("Benchmark result mismatch");
                }
                Array.Sort(samples);
                Console.WriteLine(FormattableString.Invariant($"RF08 QUERY rows={size} materialized_rows={rowsRead} returned={returned} median_ms={samples[2]:F2} max_ms={samples[4]:F2}"));
            }
            Console.WriteLine("PASS RF08: synthetic query counts match for all sizes");
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(root, recursive: true); }
    }
}
