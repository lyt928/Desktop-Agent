using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.Intake;

// Kind is an extension hint, not verified content. An extractor must validate the format.
internal enum AssetKind { Document, Image, Audio, Video, Folder, Other }
internal enum IntakeReadiness { ExtractionNotConnected, StorageOnly, Unavailable }
internal sealed record IntakeAsset(Guid Id, string Path, string Name, AssetKind Kind,
    IntakeReadiness Readiness, string Status);
internal sealed record IntakeBatch(Guid Id, IReadOnlyList<IntakeAsset> Assets)
{
    public bool CanOfferStorage => Assets.Any(x => x.Readiness != IntakeReadiness.Unavailable);
    public bool NeedsExtractor => Assets.Any(x => x.Readiness == IntakeReadiness.ExtractionNotConnected);
}

internal static class FileIntake
{
    // Only inspects metadata. No body reads, network, extraction, model call or storage writes.
    public static Task<IntakeBatch> InspectAsync(IEnumerable<string> paths, CancellationToken stop)
    {
        var snapshot = paths.ToArray();
        return Task.Run(() =>
        {
            var assets = new List<IntakeAsset>();
            foreach (string path in snapshot)
            {
                stop.ThrowIfCancellationRequested();
                assets.Add(Inspect(path));
            }
            stop.ThrowIfCancellationRequested();
            return new IntakeBatch(Guid.NewGuid(), assets.AsReadOnly());
        }, stop);
    }

    private static IntakeAsset Inspect(string path)
    {
        try
        {
            string fullPath = System.IO.Path.GetFullPath(path);
            var attributes = File.GetAttributes(fullPath);
            bool directory = attributes.HasFlag(FileAttributes.Directory);
            var kind = directory ? AssetKind.Folder : ClassifyExtension(System.IO.Path.GetExtension(fullPath));
            bool extract = kind is AssetKind.Document or AssetKind.Image or AssetKind.Audio;
            return new(Guid.NewGuid(), fullPath,
                System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(fullPath)), kind,
                extract ? IntakeReadiness.ExtractionNotConnected : IntakeReadiness.StorageOnly,
                extract ? "내용 추출 미연결" : "창고 등록 가능");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or SecurityException)
        {
            return new(Guid.NewGuid(), path, path, AssetKind.Other, IntakeReadiness.Unavailable,
                "파일 위치 또는 접근 권한을 확인해 주세요");
        }
    }

    internal static AssetKind ClassifyExtension(string extension) => extension.ToLowerInvariant() switch
    {
        ".pdf" or ".doc" or ".docx" or ".hwp" or ".hwpx" or ".ppt" or ".pptx" or ".txt" or ".md" or ".rtf" => AssetKind.Document,
        ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" or ".tif" or ".tiff" or ".heic" => AssetKind.Image,
        ".wav" or ".mp3" or ".m4a" or ".flac" or ".ogg" or ".aac" or ".wma" => AssetKind.Audio,
        ".mp4" or ".mov" or ".avi" or ".mkv" or ".webm" or ".wmv" or ".mpeg" or ".mpg" => AssetKind.Video,
        _ => AssetKind.Other
    };

    internal static string KindLabel(AssetKind kind) => kind switch
    {
        AssetKind.Document => "문서", AssetKind.Image => "이미지", AssetKind.Audio => "음성",
        AssetKind.Video => "영상", AssetKind.Folder => "폴더", _ => "기타 파일"
    };
}
