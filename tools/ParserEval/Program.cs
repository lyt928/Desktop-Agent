using System.IO;
using System.Text.Json;
using DesktopAgent.Features.Campus;

// Usage: ParserEval <data.jsonl>... [--show]
// Compares the parser's card kinds with detail_labels (schedule.create = 일정, todo.create = 할 일 kinds)
// on rows that have at least one label. --show prints each row's cards for manual date review.
bool show = args.Contains("--show");
var files = args.Where(a => !a.StartsWith("--")).ToArray();
int rows = 0, exact = 0, dateNeeded = 0, dateFilled = 0, timeNeeded = 0, timeFilled = 0;
var tp = new Dictionary<string, int>(); var fp = new Dictionary<string, int>(); var fn = new Dictionary<string, int>();
foreach (var file in files)
foreach (var line in File.ReadLines(file).Where(l => l.Trim().Length > 0))
{
    var row = JsonDocument.Parse(line).RootElement;
    var gold = row.TryGetProperty("detail_labels", out var d) ? d.EnumerateArray().Select(x => x.GetString()!).ToHashSet() : new();
    if (gold.Count == 0) continue;
    var today = DateOnly.FromDateTime(DateTimeOffset.Parse(row.GetProperty("reference_time").GetString()!).DateTime);
    string content = row.GetProperty("content").GetString()!;
    var drafts = AnnouncementParser.ParseAll(content, today);
    var predicted = drafts.Select(x => x.Kind == AnnouncementKind.Event ? "schedule.create" : "todo.create").ToHashSet();
    rows++;
    if (predicted.SetEquals(gold)) exact++;
    foreach (var label in new[] { "schedule.create", "todo.create" })
    {
        bool g = gold.Contains(label), p = predicted.Contains(label);
        if (g && p) tp[label] = tp.GetValueOrDefault(label) + 1;
        if (!g && p) fp[label] = fp.GetValueOrDefault(label) + 1;
        if (g && !p) fn[label] = fn.GetValueOrDefault(label) + 1;
    }
    foreach (var x in drafts.Where(x => x.Kind != AnnouncementKind.Todo))
    {
        dateNeeded++;
        if ((x.Kind == AnnouncementKind.Event ? x.StartDate : x.DueDate) is not null) dateFilled++;
    }
    if (show)
    {
        Console.WriteLine($"{row.GetProperty("id").GetString()} gold [{string.Join(",", gold.Select(Short))}] pred [{string.Join(",", predicted.Select(Short))}]{(predicted.SetEquals(gold) ? "" : "  ✗")}");
        Console.WriteLine("   " + content.Replace("\n", " / "));
        foreach (var x in drafts) Console.WriteLine("   - " + Describe(x));
    }
}
Console.WriteLine($"rows {rows} · kind set exact {exact} ({100.0 * exact / Math.Max(1, rows):F1}%)");
foreach (var label in new[] { "schedule.create", "todo.create" })
{
    int t = tp.GetValueOrDefault(label), f = fp.GetValueOrDefault(label), n = fn.GetValueOrDefault(label);
    Console.WriteLine($"{label}: precision {Pct(t, t + f)} recall {Pct(t, t + n)} (tp {t} fp {f} fn {n})");
}
Console.WriteLine($"dated cards (deadline/event) with date filled: {dateFilled}/{dateNeeded}");
return 0;

static string Pct(int a, int b) => b == 0 ? "-" : $"{100.0 * a / b:F1}%";
static string Short(string l) => l == "schedule.create" ? "일정" : "할일";
static string Describe(AnnouncementDraft x) => x.Kind switch
{
    AnnouncementKind.Event => $"일정 「{x.Title}」 {x.StartDate:yyyy-MM-dd} {x.StartTime}" + (x.DueDate is not null || x.DueTime is not null ? $" ~ {x.DueDate:yyyy-MM-dd} {x.DueTime}" : "") + (x.Location.Length > 0 ? $" @{x.Location}" : "") + (x.DateInferred ? " (추정)" : ""),
    AnnouncementKind.DeadlineTodo => $"기한 「{x.Title}」 " + (x.StartDate is not null ? $"{x.StartDate:yyyy-MM-dd} ~ " : "") + $"{x.DueDate:yyyy-MM-dd} {x.DueTime}" + (x.DateInferred ? " (추정)" : ""),
    _ => $"할일 「{x.Title}」"
};
