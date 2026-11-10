using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.Intake;

// Scores 300-800 character chunks with the local model and suggests registration when any chunk reaches the
// bundle threshold. Nothing is saved, logged or sent; the caller shows a choice and the user decides.
internal sealed class ModelContentRecommender : IContentRecommender
{
    private static readonly object gate = new();
    private static Task<WorkItemModel>? loading;
    private readonly string directory;
    private readonly int maxEvidenceChars;

    // maxEvidenceChars matches the announcement window input limit (8,000 characters).
    internal ModelContentRecommender(string? directory = null, int maxEvidenceChars = 8000)
    {
        this.directory = directory ?? WorkItemModel.DefaultDirectory;
        this.maxEvidenceChars = maxEvidenceChars;
    }

    // Loaded once on first use in the background and kept for the app session.
    // Resident memory and an unload policy are measured/decided separately.
    private Task<WorkItemModel> GetModelAsync()
    {
        lock (gate)
        {
            if (loading is null || loading.IsFaulted || loading.IsCanceled)
            {
                string dir = directory;
                loading = Task.Run(() => WorkItemModel.Load(dir));
            }
            return loading;
        }
    }

    public async Task<RecommendationResult> RecommendAsync(ExtractedContent content, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if (content.Status is not (ExtractionStatus.Ready or ExtractionStatus.Partial))
            return new(RecommendationStatus.Deferred, Array.Empty<ActionRecommendation>());
        if (!WorkItemModel.Exists(directory))
            return new(RecommendationStatus.ModelNotConnected, Array.Empty<ActionRecommendation>());
        var chunks = TextChunker.Split(content.Segments);
        if (chunks.Count == 0) return new(RecommendationStatus.None, Array.Empty<ActionRecommendation>());
        try
        {
            var model = await GetModelAsync().WaitAsync(stop);
            return await Task.Run(() =>
            {
                var scores = new double[chunks.Count];
                for (int i = 0; i < chunks.Count; i++)
                {
                    stop.ThrowIfCancellationRequested();
                    scores[i] = ScoreChunk(model, chunks[i].Text, stop);
                }
                double best = scores.Max();
                var hits = Enumerable.Range(0, chunks.Count).Where(i => scores[i] >= model.Threshold).ToList();
                if (hits.Count == 0)
                    return new RecommendationResult(RecommendationStatus.None, Array.Empty<ActionRecommendation>(), best, chunks.Count);
                // Highest scores first within the budget, then back to document order for the parser.
                var picked = new List<int>();
                int used = 0;
                foreach (int i in hits.OrderByDescending(i => scores[i]))
                {
                    int cost = chunks[i].Text.Length + (picked.Count > 0 ? 2 : 0);
                    if (used + cost > maxEvidenceChars) continue;
                    picked.Add(i);
                    used += cost;
                }
                var evidence = picked.Order().Select(i => chunks[i]).ToArray();
                return new RecommendationResult(RecommendationStatus.Suggested,
                    new[] { new ActionRecommendation(RecommendedAction.CreateWorkItem, content.AssetId, evidence) }, best, chunks.Count);
            }, stop);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            return new(RecommendationStatus.Failed, Array.Empty<ActionRecommendation>());
        }
    }

    // A chunk is far below the token limit unless it is mostly byte-fallback characters; split instead of truncating.
    private static double ScoreChunk(WorkItemModel model, string text, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        int[] ids = model.Tokenize(text);
        if (ids.Length <= model.MaxTokens) return model.Score(model.Embed(ids));
        int half = TextChunker.SafeCut(text, text.Length / 2);
        return Math.Max(ScoreChunk(model, text[..half], stop), ScoreChunk(model, text[half..], stop));
    }
}

internal static class TextChunker
{
    internal const int MinChars = 300, MaxChars = 800;

    // Paragraphs, then lines, then whitespace cuts, packed greedily up to MaxChars. Chunks may span pages;
    // Page is the first page of the chunk. Short documents give one short chunk.
    internal static IReadOnlyList<ContentSegment> Split(IReadOnlyList<ContentSegment> segments)
    {
        var chunks = new List<ContentSegment>();
        var current = new StringBuilder();
        int? currentPage = null;
        void Flush()
        {
            string text = current.ToString().Trim();
            if (text.Length > 0) chunks.Add(new ContentSegment(text, currentPage));
            current.Clear();
            currentPage = null;
        }
        foreach (var segment in segments)
        {
            string text = segment.Text.Replace("\r\n", "\n").Replace('\r', '\n');
            foreach (var (piece, separator) in Pieces(text))
            {
                if (current.Length > 0 && current.Length + separator.Length + piece.Length > MaxChars) Flush();
                if (current.Length == 0) currentPage = segment.Page;
                else current.Append(separator);
                current.Append(piece);
            }
        }
        Flush();
        return chunks;
    }

    private static IEnumerable<(string Piece, string Separator)> Pieces(string text)
    {
        foreach (string paragraph in text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string separator = "\n\n";
            foreach (string line in paragraph.Length <= MaxChars ? new[] { paragraph } : paragraph.Split('\n'))
            {
                string rest = line.Trim();
                while (rest.Length > MaxChars)
                {
                    int cut = rest.LastIndexOfAny(new[] { ' ', '\t' }, MaxChars - 1, MaxChars - MinChars);
                    cut = cut > 0 ? cut : SafeCut(rest, MaxChars);
                    yield return (rest[..cut].TrimEnd(), separator);
                    separator = " ";
                    rest = rest[cut..].TrimStart();
                }
                if (rest.Length > 0) yield return (rest, separator);
                separator = "\n";
            }
        }
    }

    // Avoid cutting between a surrogate pair.
    internal static int SafeCut(string text, int index) =>
        index > 0 && index < text.Length && char.IsLowSurrogate(text[index]) ? index - 1 : index;
}
