using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.Intake;

// Future adapters must preserve source identity and extraction coverage.
internal enum ExtractionStatus { Ready, Partial, NoText, Unavailable, Failed, LimitExceeded, UnsupportedEncoding, InvalidContent, PasswordRequired, RecognizerMissing }
internal sealed record ContentSegment(string Text, int? Page = null, double? StartSeconds = null);
internal sealed record ExtractedContent(Guid AssetId, string SourceVersion,
    ExtractionStatus Status, IReadOnlyList<ContentSegment> Segments, int? TotalPages = null, int TextlessPages = 0);
internal interface IContentExtractor
{
    Task<ExtractedContent> ExtractAsync(IntakeAsset asset, CancellationToken stop);
}

// Storage, OCR text copy and audio summary are code-provided choices, not learned labels. Translation/chat/document summary are excluded.
// One learned action: there is something to register. The date parser decides todo / dated todo / event per item.
internal enum RecommendedAction { CreateWorkItem }
internal enum RecommendationStatus { ModelNotConnected, Suggested, None, Deferred, Failed }
// Evidence: chunks at or above the threshold in document order. They are handed to the date parser, not saved.
internal sealed record ActionRecommendation(RecommendedAction Action, Guid AssetId,
    IReadOnlyList<ContentSegment> Evidence);
// BestScore is an uncalibrated model score for diagnostics, not a confidence shown to users.
internal sealed record RecommendationResult(RecommendationStatus Status,
    IReadOnlyList<ActionRecommendation> Actions, double? BestScore = null, int Chunks = 0);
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
