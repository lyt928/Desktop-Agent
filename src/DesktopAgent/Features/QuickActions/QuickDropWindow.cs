using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopAgent.Features.Campus;
using DesktopAgent.Features.ClipboardShelf;
using DesktopAgent.Features.StickyNotes;
using DesktopAgent.Features.Intake;
using DesktopAgent.Features.Recording;

namespace DesktopAgent.Features.QuickActions;

// A drop only opens choices. No imported content is saved before a choice is made.
internal sealed class QuickDropWindow : Appearance.ProductWindow
{
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private bool busy;
    private readonly CancellationTokenSource inspectionStop = new();
    private readonly IContentRecommender recommender = new ModelContentRecommender();
    private bool recommended, suggested, needsExtractor, audioOffered;
    private bool? canStore;
    private bool closed;

    private QuickDropWindow(CharacterWindow duck, string? text, string[]? paths)
    {
        Owner = duck;
        Title = "오리에게 맡기기";
        Width = 350;
        Height = 280;
        MinWidth = 310;
        MinHeight = 240;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        var work = SystemParameters.WorkArea;
        Left = Math.Max(work.Left, Math.Min(duck.Left + duck.Width + 8, work.Right - Width));
        Top = Math.Max(work.Top, Math.Min(duck.Top, work.Bottom - Height));

        var panel = new StackPanel { Margin = new Thickness(18, 8, 18, 15) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(new TextBlock {
            Text = paths is null ? "텍스트" :
                paths.Length == 1 ? Path.GetFileName(paths[0]) : $"파일·폴더 {paths.Length}개",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        });
        if (paths is not null)
        {
            // Existing storage flow owns scanning, confirmation and persistence.
            var files = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            panel.Children.Add(files);
            var storage = AddAction(panel, "펫 창고에 등록", async () =>
                await ((App)Application.Current).Storage.Show().ImportAsync(paths));
            storage.IsEnabled = false;
            status.Text = "파일 확인 중";
            Loaded += async (_, _) => await InspectFilesAsync(paths, files, storage);
        }
        else if (text is not null)
        {
            AddAction(panel, "클립보드 서랍에 보관", async () => {
                bool added = await ClipboardShelfWindow.SaveDroppedTextAsync(text);
                status.Text = added ? "서랍에 보관했어요." : "이미 보관한 내용이에요.";
            }, closeOnSuccess: false);
            AddAction(panel, "스티커 메모로 열기", () => {
                StickyNoteWindow.OpenDraft(Guid.NewGuid(), text);
                return Task.CompletedTask;
            });
            AddAction(panel, "일정·과제 찾기", () => {
                Planner.PlannerWindow.OpenNoticeText(text);
                return Task.CompletedTask;
            });
        }
        status.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        status.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(status);
        Closed += (_, _) => { closed = true; inspectionStop.Cancel(); inspectionStop.Dispose(); };
    }

    private async Task InspectFilesAsync(string[] paths, Panel files, Button storage)
    {
        if (closed) return;
        try
        {
            var stop = inspectionStop.Token;
            IntakeBatch batch = await FileIntake.InspectAsync(paths, stop);
            if (closed) return;
            files.Children.Clear();
            storage.IsEnabled = batch.CanOfferStorage;
            status.Text = "파일 내용을 확인하고 있어요. 창고에 바로 등록할 수도 있어요.";
            foreach (var asset in batch.Assets)
            {
                var block = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
                var item = new TextBlock { Text = $"{asset.Name}\n{FileIntake.KindLabel(asset.Kind)} · {asset.Status}", TextWrapping = TextWrapping.Wrap };
                block.Children.Add(item);
                files.Children.Add(block);
                IContentExtractor? extractor = PdfTextExtractor.Supports(asset) ? new PdfTextExtractor()
                    : PlainTextExtractor.Supports(asset) ? new PlainTextExtractor()
                    : OfficeTextExtractor.Supports(asset) ? new OfficeTextExtractor()
                    : ImageTextExtractor.Supports(asset) ? new ImageTextExtractor() : null;
                if (asset.Readiness != IntakeReadiness.Unavailable && extractor is not null)
                    await ReadAssetAsync(asset, extractor, block, item, batch.Assets.Count == 1, stop);
                else if (asset.Readiness != IntakeReadiness.Unavailable && asset.Kind == AssetKind.Audio)
                    await OfferAudioAsync(asset, block, item, batch.Assets.Count == 1, stop);
                else if (asset.Readiness != IntakeReadiness.Unavailable && OfficeTextExtractor.IsUnsupportedDocument(asset))
                    item.Text = $"{asset.Name}\n문서 · 이 형식(.doc·.ppt·.hwp·.hwpx·.rtf)은 본문을 읽지 않아요. 펫 창고에는 등록할 수 있어요." +
                        "\nWord·PowerPoint 파일은 .docx·.pptx로 저장하면 내용을 읽을 수 있어요.";
                if (closed) return;
            }
            storage.IsEnabled = batch.CanOfferStorage;
            needsExtractor = batch.NeedsExtractor;
            canStore = batch.CanOfferStorage;
            UpdateStatus();
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!closed) status.Text = "파일을 확인하지 못했어요. 다시 넣어 주세요.";
        }
    }

    // Reads one file, shows its result and the choices it allows. Runs again for "다시 읽기".
    private async Task ReadAssetAsync(IntakeAsset asset, IContentExtractor extractor, StackPanel block, TextBlock item, bool single, CancellationToken stop)
    {
        while (block.Children.Count > 1) block.Children.RemoveAt(block.Children.Count - 1);
        bool isPdf = extractor is PdfTextExtractor, isImage = extractor is ImageTextExtractor;
        string kind = isImage ? "이미지" : "문서";
        item.Text = $"{asset.Name}\n{kind} · {(isImage ? "글자 읽는 중…" : "본문 읽는 중…")}";
        var content = await extractor.ExtractAsync(asset, stop);
        if (closed) return;
        bool slides = extractor is OfficeTextExtractor && asset.Path.EndsWith(".pptx", StringComparison.OrdinalIgnoreCase);
        string result = isImage ? ImageResult(content)
            : extractor is OfficeTextExtractor ? OfficeResult(content, slides) : DocumentResult(content, isPdf);
        item.Text = $"{asset.Name}\n{kind} · {result}";
        string Prefix(string label) => single ? label : $"{asset.Name} · {label}";
        if (isImage && content.Status is ExtractionStatus.Failed or ExtractionStatus.InvalidContent)
        {
            // A failure is not "no text": offer to read again. Storage stays available above.
            AddAction(block, Prefix("다시 읽기"), () => ReadAssetAsync(asset, extractor, block, item, single, inspectionStop.Token), closeOnSuccess: false);
            return;
        }
        if (content.Status is not (ExtractionStatus.Ready or ExtractionStatus.Partial)) return;
        if (isImage)
        {
            // Code-provided choices for any image with text; not a model label.
            string text = string.Join("\n", content.Segments.Select(x => x.Text));
            AddAction(block, Prefix("글자 복사"), () => {
                Clipboard.SetText(text);
                status.Text = "읽은 글자를 복사했어요.";
                return Task.CompletedTask;
            }, closeOnSuccess: false);
            AddAction(block, Prefix("클립보드 서랍에 보관"), async () => {
                if (text.Length > 10000) { status.Text = "서랍에는 10,000자까지 보관할 수 있어요. 글자 복사를 이용해 주세요."; return; }
                bool added = await ClipboardShelfWindow.SaveDroppedTextAsync(text);
                status.Text = added ? "읽은 글자를 서랍에 보관했어요." : "이미 보관한 내용이에요.";
            }, closeOnSuccess: false);
        }
        item.Text = $"{asset.Name}\n{kind} · {result}\n등록할 일정·할 일을 찾는 중…";
        var recommendation = await recommender.RecommendAsync(content, stop);
        if (closed) return;
        recommended = true;
        item.Text = $"{asset.Name}\n{kind} · {result}\n{RecommendationText(recommendation, content.Status, slides)}";
        var workItem = recommendation.Actions.FirstOrDefault(x => x.Action == RecommendedAction.CreateWorkItem);
        if (workItem is { Evidence.Count: > 0 })
        {
            suggested = true;
            string evidence = string.Join("\n\n", workItem.Evidence.Select(x => x.Text));
            // The dashboard's waiting list keeps only title, date, kind and source of what was found here.
            var pending = RememberCandidatesAsync(asset.Name, workItem.Evidence[0].Page, evidence);
            // Opens the announcement cards for review; saving still needs the user's confirmation there.
            AddAction(block, Prefix("일정·할 일로 등록"), async () => {
                Planner.PlannerWindow.OpenNoticeText(evidence);
                try { if (await pending is string batch) await Dashboard.PendingCandidates.RemoveBatchAsync(batch); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the dashboard list prunes itself after 7 days
            });
        }
        UpdateStatus();
    }

    /// <summary>A failure here only means the dashboard will not list the item; the drop flow itself continues.</summary>
    private static async Task<string?> RememberCandidatesAsync(string source, int? page, string evidence)
    {
        try { return await Dashboard.PendingCandidates.AddAsync(source, page, AnnouncementParser.ParseAll(evidence)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    // Audio: code-provided choices '요약' (import into the recording feature) and storage; no model, no sending.
    private async Task OfferAudioAsync(IntakeAsset asset, StackPanel block, TextBlock item, bool single, CancellationToken stop)
    {
        item.Text = $"{asset.Name}\n음성 · 길이 확인 중…";
        var probe = await Task.Run(() => RecordingStore.Probe(asset.Path), stop);
        if (closed) return;
        string length = $"{(int)probe.Seconds / 60}분 {(int)probe.Seconds % 60}초";
        item.Text = $"{asset.Name}\n음성 · " + probe.Status switch
        {
            AudioImportStatus.Ready => $"{length}\n‘요약’을 누르면 녹음 기능으로 가져와요(원본은 그대로). 전사·요약은 녹음 창에서 보낼 내용과 비용을 확인한 뒤에만 진행돼요.",
            AudioImportStatus.TooLong => $"{length} · 녹음 기능은 5분 이내 음성만 전사·요약할 수 있어요. 펫 창고에는 등록할 수 있어요.",
            AudioImportStatus.Empty => "재생 길이가 없는 음성이에요. 펫 창고에는 등록할 수 있어요.",
            _ => "이 음성은 열 수 없어요. mp3·m4a·aac·wav·wma·flac 파일인지, 손상되지 않았는지 확인해 주세요. 펫 창고에는 등록할 수 있어요."
        };
        if (probe.Status != AudioImportStatus.Ready) return;
        audioOffered = true;
        AddAction(block, single ? "요약" : $"{asset.Name} · 요약", async () =>
        {
            var app = (App)Application.Current;
            status.Text = "녹음 기능으로 가져오는 중…";
            var result = await Task.Run(() => new RecordingStore(app.RecordingStoreRoot).Import(asset.Path, inspectionStop.Token));
            if (result.Status != AudioImportStatus.Ready || result.Recording is null)
                throw new InvalidOperationException(result.Status == AudioImportStatus.Failed
                    ? "음성을 가져오지 못했어요. 저장 공간과 파일 상태를 확인해 주세요." : "이 음성은 가져올 수 없어요.");
            await app.OpenRecordingAsync(result.Recording.Id);
        });
    }

    private void UpdateStatus()
    {
        if (closed || canStore is null) return;
        status.Text = suggested ? "‘일정·할 일로 등록’을 누르면 공지 화면에서 항목을 확인한 뒤 저장해요."
            : audioOffered ? "음성은 ‘요약’으로 녹음 기능에 가져오거나 펫 창고에 등록할 수 있어요."
            : recommended && canStore == true ? "창고에 등록할 수도 있어요."
            : needsExtractor ? "이 형식의 내용 추천은 아직 준비 중이에요. 창고 등록은 사용할 수 있어요."
            : canStore == true ? "내용 분석 없이 창고에 등록할 수 있어요." : "등록할 수 있는 파일이 없어요.";
    }

    private static string ImageResult(ExtractedContent content) => content.Status switch
    {
        ExtractionStatus.Ready => $"글자 읽기 완료 · {content.Segments.Sum(x => x.Text.Length):N0}자",
        ExtractionStatus.NoText => "글자를 찾지 못했어요. 펫 창고에 보관할 수 있어요.",
        ExtractionStatus.RecognizerMissing => "한국어 글자 인식기가 없어요. Windows 설정 › 시간 및 언어 › 언어 및 지역에서 한국어 언어 팩을 설치한 뒤 다시 넣어 주세요.",
        ExtractionStatus.LimitExceeded => "이미지가 50MB를 넘어 글자를 읽지 않았어요.",
        ExtractionStatus.InvalidContent => "이미지를 열지 못했어요. 지원하는 형식인지, 파일이 손상되지 않았는지 확인해 주세요.",
        _ => "글자를 읽지 못했어요. 다시 읽거나 펫 창고에 보관할 수 있어요."
    };

    private static string OfficeResult(ExtractedContent content, bool slides) => content.Status switch
    {
        ExtractionStatus.Ready => $"본문 읽기 완료 · {content.Segments.Sum(x => x.Text.Length):N0}자" +
            (slides ? $" · 슬라이드 {content.TotalPages}장" : ""),
        ExtractionStatus.Partial => $"일부 본문 읽음 · {content.Segments.Sum(x => x.Text.Length):N0}자\n슬라이드 {content.TotalPages}장 중 {content.TextlessPages}장은 글자가 없어요(그림만 있는 슬라이드).",
        ExtractionStatus.NoText => "읽을 글자가 없어요. 펫 창고에 등록할 수 있어요.",
        ExtractionStatus.LimitExceeded => slides ? "읽기 제한을 넘었어요 (10 MiB · 슬라이드 200장 · 50만 자)." : "읽기 제한을 넘었어요 (10 MiB · 50만 자).",
        ExtractionStatus.PasswordRequired => "암호로 보호된 파일이에요. 암호를 해제한 사본을 넣어 주세요.",
        ExtractionStatus.InvalidContent => "파일이 손상됐거나 확장자와 내용이 달라요. 펫 창고에는 등록할 수 있어요.",
        _ => "본문을 읽지 못했어요. 파일 접근 상태를 확인해 주세요."
    };

    private static string DocumentResult(ExtractedContent content, bool isPdf) => content.Status switch
    {
        ExtractionStatus.Ready => $"본문 읽기 완료 · {content.Segments.Sum(x => x.Text.Length):N0}자" +
            (content.TotalPages is int pages ? $" · {pages}쪽" : ""),
        ExtractionStatus.Partial => $"일부 본문 읽음 · {content.Segments.Sum(x => x.Text.Length):N0}자\n전체 {content.TotalPages}쪽 중 {content.TextlessPages}쪽은 텍스트가 없어요. 스캔된 쪽은 OCR이 필요해요.",
        ExtractionStatus.NoText when isPdf => "추출할 텍스트가 없어요. 스캔본이라면 OCR이 필요해요.",
        ExtractionStatus.NoText => "읽을 내용이 없어요",
        ExtractionStatus.LimitExceeded when isPdf => "PDF 읽기 제한을 넘었어요 (10 MiB · 100쪽 · 50만 자).",
        ExtractionStatus.LimitExceeded => "1 MiB를 넘어 본문을 읽지 않았어요",
        ExtractionStatus.PasswordRequired => "암호로 보호된 PDF예요. 암호를 해제한 사본을 넣어 주세요.",
        ExtractionStatus.InvalidContent when isPdf => "PDF 형식을 확인할 수 없어요.",
        ExtractionStatus.UnsupportedEncoding => "문자 인식을 위해 UTF-8로 저장해 주세요",
        ExtractionStatus.InvalidContent => "일반 텍스트로 읽을 수 없는 내용이에요",
        _ => isPdf ? "PDF를 읽지 못했어요. 파일 손상 또는 접근 상태를 확인해 주세요."
            : "본문을 읽지 못했어요. 파일 접근 상태를 확인해 주세요"
    };

    private static string RecommendationText(RecommendationResult result, ExtractionStatus read, bool slides = false) => result.Status switch
    {
        RecommendationStatus.Suggested => "등록할 일정·할 일이 있어 보여요" +
            (result.Actions[0].Evidence[0].Page is int page ? (slides ? $" · {page}번 슬라이드부터" : $" · {page}쪽부터") : ""),
        RecommendationStatus.None when read == ExtractionStatus.Partial => "읽은 부분에서는 등록할 일정·할 일을 찾지 못했어요",
        RecommendationStatus.None => "등록할 일정·할 일을 찾지 못했어요",
        RecommendationStatus.ModelNotConnected => "추천 모델이 설치되지 않아 내용 추천은 건너뛰었어요",
        RecommendationStatus.Failed => "추천 모델을 실행하지 못했어요",
        _ => "내용 추천을 보류했어요"
    };

    internal static bool CanAccept(IDataObject data) =>
        data.GetDataPresent(DataFormats.FileDrop) ||
        data.GetDataPresent(DataFormats.UnicodeText) || data.GetDataPresent(DataFormats.Text);

    internal static void Open(CharacterWindow duck, IDataObject data)
    {
        string[]? paths = data.GetData(DataFormats.FileDrop) as string[];
        if (paths is { Length: 0 }) paths = null;
        string? text = paths is null
            ? data.GetData(DataFormats.UnicodeText) as string ?? data.GetData(DataFormats.Text) as string
            : null;
        if (paths is null && string.IsNullOrWhiteSpace(text)) return;
        var window = new QuickDropWindow(duck, text, paths?.ToArray());
        duck.SetMenuOpen(true);
        window.Closed += (_, _) => duck.SetMenuOpen(false);
        window.Show();
        window.Activate();
    }

    private Button AddAction(Panel panel, string label, Func<Task> action, bool closeOnSuccess = true)
    {
        var button = new Button { Content = label, Padding = new Thickness(10, 7, 10, 7),
            HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 6) };
        button.Click += async (_, _) =>
        {
            if (busy) return;
            busy = true;
            button.IsEnabled = false;
            try { await action(); if (closeOnSuccess) Close(); }
            catch (Exception ex) { status.Text = "실행하지 못했어요: " + ex.Message; }
            finally { busy = false; button.IsEnabled = true; }
        };
        panel.Children.Add(button);
        return button;
    }
}
