using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.Intake;

// Future adapters must preserve source identity and extraction coverage.
internal enum ExtractionStatus { Ready, Partial, NoText, Unavailable, Failed, LimitExceeded, UnsupportedEncoding, InvalidContent, PasswordRequired }
internal sealed record ContentSegment(string Text, int? Page = null, double? StartSeconds = null);
internal sealed record ExtractedContent(Guid AssetId, string SourceVersion,
    ExtractionStatus Status, IReadOnlyList<ContentSegment> Segments, int? TotalPages = null, int TextlessPages = 0);
internal interface IContentExtractor
{
    Task<ExtractedContent> ExtractAsync(IntakeAsset asset, CancellationToken stop);
}

// Storage is a code-provided choice, not a learned label. Translation/chat are excluded.
internal enum RecommendedAction { Summarize, CreateSchedule, CreateTodo }
internal enum RecommendationStatus { ModelNotConnected, Suggested, None, Deferred }
internal sealed record ActionRecommendation(RecommendedAction Action, Guid AssetId);
internal sealed record RecommendationResult(RecommendationStatus Status,
    IReadOnlyList<ActionRecommendation> Actions);
internal interface IContentRecommender
{
    Task<RecommendationResult> RecommendAsync(ExtractedContent content, CancellationToken stop);
}

internal sealed class UnconnectedRecommender : IContentRecommender
{
    public Task<RecommendationResult> RecommendAsync(ExtractedContent content, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        return Task.FromResult(new RecommendationResult(RecommendationStatus.ModelNotConnected,
            Array.Empty<ActionRecommendation>()));
    }
}
