using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Features.Campus;

namespace DesktopAgent.Features.Dashboard;

/// <summary>
/// A found-but-unconfirmed item from the drop window. Only title, date, kind and source are kept — never the document text.
/// Kind: todo | deadline | event. Date is yyyy-MM-dd, Time HH:mm. Batch groups the items found in one dropped file.
/// </summary>
public sealed record PendingCandidate(string Id, string Batch, string Title, string Kind, string? Date, string? Time,
    string Source, int? Page, DateTimeOffset AddedAt);

/// <summary>Local list behind the "확인 대기" tile. Kept 7 days (user decision 2026-11-11); confirm, register or ignore removes it.</summary>
public static class PendingCandidates
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(7);
    public const int MaxItems = 50;
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "pending-candidates.json");
    internal static string StorePath { get; set; } = DefaultPath;
    public static event Action? Changed;
    private static readonly SemaphoreSlim gate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Drops entries 7 days old or older; keeps the newest MaxItems.</summary>
    public static IReadOnlyList<PendingCandidate> Prune(IEnumerable<PendingCandidate> items, DateTimeOffset now) =>
        items.Where(c => now - c.AddedAt < KeepFor).OrderByDescending(c => c.AddedAt).Take(MaxItems).ToList();

    public static async Task<IReadOnlyList<PendingCandidate>> ListAsync()
    {
        await gate.WaitAsync();
        try
        {
            var stored = await ReadAsync();
            var kept = Prune(stored, DateTimeOffset.Now);
            if (kept.Count != stored.Count)
                try { await WriteAsync(kept); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // retried next read
            return kept;
        }
        finally { gate.Release(); }
    }

    /// <summary>Converts parser drafts to minimal candidates. A repeat of the same item from the same source replaces the older one.</summary>
    internal static async Task<string?> AddAsync(string source, int? page, IEnumerable<AnnouncementDraft> drafts)
    {
        string batch = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.Now;
        var found = drafts.Select(d => FromDraft(d, batch, source, page, now)).Where(c => c is not null).Select(c => c!).ToList();
        if (found.Count == 0) return null;
        await ChangeAsync(list => list
            .Where(old => !found.Any(n => n.Title == old.Title && n.Date == old.Date && n.Kind == old.Kind && n.Source == old.Source))
            .Concat(found));
        return batch;
    }

    public static Task RemoveBatchAsync(string batch) => ChangeAsync(list => list.Where(c => c.Batch != batch));

    private static PendingCandidate? FromDraft(AnnouncementDraft d, string batch, string source, int? page, DateTimeOffset now)
    {
        string title = (d.Subject.Trim().Length == 0 ? d.Title.Trim() : $"{d.Subject.Trim()} · {d.Title.Trim()}");
        if (title.Length == 0) return null;
        if (title.Length > 200) title = title[..200];
        bool isEvent = d.Kind == AnnouncementKind.Event;
        var date = isEvent ? d.StartDate : d.DueDate;
        string kind = isEvent ? "event" : d.Kind == AnnouncementKind.Todo ? "todo" : "deadline";
        return new PendingCandidate(Guid.NewGuid().ToString("N"), batch, title, kind, date?.ToString("yyyy-MM-dd"),
            isEvent ? d.StartTime : d.DueTime, source.Length > 120 ? source[..120] : source, page, now);
    }

    /// <summary>Rebuilds review cards from the stored fields; the announcement window still asks the user before saving.</summary>
    internal static IReadOnlyList<AnnouncementDraft> ToDrafts(IEnumerable<PendingCandidate> items) => items.Select(c =>
    {
        DateTime? date = DateOnly.TryParse(c.Date, out var day) ? day.ToDateTime(TimeOnly.MinValue) : null;
        var kind = c.Kind == "event" ? AnnouncementKind.Event : c.Kind == "todo" ? AnnouncementKind.Todo : AnnouncementKind.DeadlineTodo;
        return kind == AnnouncementKind.Event
            ? new AnnouncementDraft("", c.Title, null, null, "", "", "") { Kind = kind, StartDate = date, StartTime = c.Time }
            : new AnnouncementDraft("", c.Title, date, c.Time, "", "", "") { Kind = kind };
    }).ToList();

    private static async Task ChangeAsync(Func<IReadOnlyList<PendingCandidate>, IEnumerable<PendingCandidate>> change)
    {
        await gate.WaitAsync();
        try { await WriteAsync(Prune(change(await ReadAsync()), DateTimeOffset.Now)); }
        finally { gate.Release(); }
        Changed?.Invoke();
    }

    private static async Task<IReadOnlyList<PendingCandidate>> ReadAsync()
    {
        try
        {
            if (!File.Exists(StorePath)) return Array.Empty<PendingCandidate>();
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(StorePath));
            if (doc.RootElement.GetProperty("version").GetInt32() != 1) return Array.Empty<PendingCandidate>();
            return doc.RootElement.GetProperty("items").Deserialize<List<PendingCandidate>>(Json)?
                .Where(c => c is not null && !string.IsNullOrWhiteSpace(c.Id) && !string.IsNullOrWhiteSpace(c.Title)).ToList()
                ?? new List<PendingCandidate>();
        }
        // A damaged list is only a convenience list: start empty rather than block the dashboard.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        { return Array.Empty<PendingCandidate>(); }
    }

    private static async Task WriteAsync(IReadOnlyList<PendingCandidate> items)
    {
        string path = Path.GetFullPath(StorePath), temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(new { version = 1, items }, Json));
            File.Move(temporary, path, true);
        }
        finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { } }
    }
}
