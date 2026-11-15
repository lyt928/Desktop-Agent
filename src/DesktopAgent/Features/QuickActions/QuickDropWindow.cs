using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using DesktopAgent.Appearance;
using DesktopAgent.Features.Campus;
using DesktopAgent.Features.ClipboardShelf;
using DesktopAgent.Features.StickyNotes;
using DesktopAgent.Features.Intake;
using DesktopAgent.Features.Recording;

namespace DesktopAgent.Features.QuickActions;

// '가져오기' (docs/features/menu-redesign.md 7-2; formerly '오리에게 맡기기'). A drop only opens choices: nothing
// imported is saved before a choice is made. Layout: a row per file or text (icon cell · name · Galmuri Mono
// summary) → one plan-B status line → actions (one filled primary, the rest 32px menu rows).
// File inspection, body reading, recommendation, the dashboard waiting list and every action are unchanged.
internal sealed class QuickDropWindow : ProductWindow
{
    private const double Gap = 10;
    private readonly StackPanel body = new() { Margin = new Thickness(16, 14, 16, 16) };
    private readonly StackPanel rows = new();
    private readonly StatusLine status = new() { FontSize = 12, MinHeight = 20, Visibility = Visibility.Collapsed };
    private readonly StackPanel actions = new();
    private readonly CancellationTokenSource inspectionStop = new();
    private readonly IContentRecommender recommender = new ModelContentRecommender();
    private readonly List<AssetState> assets = new();
    private readonly string[]? paths;
    private readonly string? text;
    private (StatusKind Kind, string Text)? actionResult;
    private bool inspected, canStore, inspectionFailed;
    private bool busy;
    private bool closed;

    // What one file has become: summary under its name, its status, and which actions it offers.
    private sealed class AssetState(IntakeAsset asset, TextBlock summary, ContentControl rowAction)
    {
        public IntakeAsset Asset { get; } = asset;
        public TextBlock Summary { get; } = summary;
        public ContentControl RowAction { get; } = rowAction;
        public StatusKind? Kind { get; set; }
        public string? Status { get; set; }
        public string? Tip { get; set; }
        public bool Candidate { get; set; }
        public string? Evidence { get; set; }
        public Task<string?>? Pending { get; set; }
        public string? ImageText { get; set; }
        public Func<Task>? Retry { get; set; }
        public bool AudioReady { get; set; }
        public void Set(StatusKind kind, string text, string? tip = null) { Kind = kind; Status = text; Tip = tip; }
    }

    private QuickDropWindow(CharacterWindow duck, string? text, string[]? paths)
    {
        this.text = text; this.paths = paths;
        Owner = duck;
        Title = "가져오기";
        Width = 350;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;   // title bar: close only
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        var work = SystemParameters.WorkArea;
        MaxHeight = work.Height;
        Left = Math.Max(work.Left, Math.Min(duck.Left + duck.Width + 8, work.Right - Width));
        Top = Math.Max(work.Top, Math.Min(duck.Top, work.Bottom - 280));
        // Height follows the content; once known, keep the window above the bottom of the work area.
        SizeChanged += (_, _) =>
        {
            if (Top + ActualHeight > work.Bottom) Top = Math.Max(work.Top, work.Bottom - ActualHeight);
        };

        // Only the body scrolls when it is taller than the work area.
        Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        body.Children.Add(rows);
        status.Margin = new Thickness(0, Gap, 0, 0);
        body.Children.Add(status);
        actions.Margin = new Thickness(0, Gap + 4, 0, 0);
        body.Children.Add(actions);

        if (paths is not null)
        {
            Loaded += async (_, _) => await InspectFilesAsync();
        }
        else if (text is not null)
        {
            rows.Children.Add(FileRow("file-text", "텍스트", $"{text.Length:N0}자", out _, out _));
            // The first two lines of what was dropped.
            var preview = new TextBlock { Text = text.Trim(), FontSize = 12, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 40, LineHeight = 19, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Margin = new Thickness(0, Gap, 0, 0) };
            preview.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
            rows.Children.Add(preview);
        }
        // The status line's [다시 시도] after a failed inspection.
        status.ActionClick += async (_, _) => { if (inspectionFailed) await InspectFilesAsync(); };
        Render();
        Closed += (_, _) => { closed = true; inspectionStop.Cancel(); inspectionStop.Dispose(); };
    }

    // ---- File rows ---------------------------------------------------------------------------------------

    // 32px icon cell (corner 8, hover fill, 16px accent icon) · name (13 Medium, one line) / summary (Galmuri Mono 12).
    private static FrameworkElement FileRow(string icon, string name, string summary, out TextBlock summaryText, out ContentControl rowAction)
    {
        var row = new DockPanel();
        var cell = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        cell.SetResourceReference(Border.BackgroundProperty, "Theme.hover");
        var glyph = new LucideIcon { Kind = icon, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        glyph.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.accent-text");
        cell.Child = glyph;
        DockPanel.SetDock(cell, Dock.Left); row.Children.Add(cell);
        rowAction = new ContentControl { Focusable = false, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6, 4, 0, 0) };
        DockPanel.SetDock(rowAction, Dock.Right); row.Children.Add(rowAction);
        var lines = new StackPanel { Margin = new Thickness(0, 1, 0, 0) };
        lines.Children.Add(new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = name });
        summaryText = new TextBlock { Text = summary, FontFamily = AppTheme.PixelMonoFont, FontSize = 12, Tag = "ThemeTitle", TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
        summaryText.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        lines.Children.Add(summaryText);
        row.Children.Add(lines);
        return row;
    }

    private static string IconFor(IntakeAsset asset) => asset.Kind switch
    {
        AssetKind.Image => "image", AssetKind.Audio => "mic", AssetKind.Folder => "folder", _ => "file-text"
    };

    private static string KindName(IntakeAsset asset) =>
        asset.Path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? "PDF" : FileIntake.KindLabel(asset.Kind);

    private static string Size(IntakeAsset asset)
    {
        try
        {
            if (asset.Kind == AssetKind.Folder) return "";
            long bytes = new FileInfo(asset.Path).Length;
            return bytes >= 1024 * 1024 ? $" · {bytes / 1024d / 1024d:0.#}MB" : $" · {Math.Max(1, bytes / 1024)}KB";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return ""; }
    }

    private async Task InspectFilesAsync()
    {
        if (closed || paths is null) return;
        inspectionFailed = false; inspected = false;
        rows.Children.Clear(); assets.Clear();
        Render();
        try
        {
            var stop = inspectionStop.Token;
            IntakeBatch batch = await FileIntake.InspectAsync(paths, stop);
            if (closed) return;
            foreach (var asset in batch.Assets)
            {
                if (rows.Children.Count > 0) rows.Children.Add(new Border { Height = Gap });
                rows.Children.Add(FileRow(IconFor(asset), asset.Name, KindName(asset) + Size(asset), out var summary, out var rowAction));
                assets.Add(new AssetState(asset, summary, rowAction));
            }
            canStore = batch.CanOfferStorage;
            inspected = true;
            Render();
            foreach (var state in assets.ToArray())
            {
                var asset = state.Asset;
                IContentExtractor? extractor = PdfTextExtractor.Supports(asset) ? new PdfTextExtractor()
                    : PlainTextExtractor.Supports(asset) ? new PlainTextExtractor()
                    : OfficeTextExtractor.Supports(asset) ? new OfficeTextExtractor()
                    : ImageTextExtractor.Supports(asset) ? new ImageTextExtractor() : null;
                if (asset.Readiness == IntakeReadiness.Unavailable)
                { state.Summary.Text = "파일 확인 실패"; state.Set(StatusKind.Error, "파일 확인 실패 · 위치·권한 확인"); }
                else if (extractor is not null) await ReadAssetAsync(state, extractor, stop);
                else if (asset.Kind == AssetKind.Audio) await OfferAudioAsync(state, stop);
                else if (OfficeTextExtractor.IsUnsupportedDocument(asset))
                {
                    state.Summary.Text = "문서 · 본문 읽기 미지원";
                    state.Set(StatusKind.Warning, $"{Path.GetExtension(asset.Name).ToLowerInvariant()} 본문 읽기 미지원 · 창고 등록 가능",
                        "Word·PowerPoint 파일은 .docx·.pptx로 저장하면 내용을 읽을 수 있음");
                }
                else state.Set(StatusKind.Info, "창고 등록 가능");
                if (closed) return;
                Render();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (closed) return;
            System.Diagnostics.Trace.WriteLine("Drop inspection failed: " + ex);
            inspectionFailed = true;
            Render();
        }
    }

    // Reads one file, shows its result and what it allows. Runs again for "다시 읽기".
    private async Task ReadAssetAsync(AssetState state, IContentExtractor extractor, CancellationToken stop)
    {
        var asset = state.Asset;
        bool isPdf = extractor is PdfTextExtractor, isImage = extractor is ImageTextExtractor;
        bool slides = extractor is OfficeTextExtractor && asset.Path.EndsWith(".pptx", StringComparison.OrdinalIgnoreCase);
        string kind = KindName(asset);
        state.Retry = null; state.ImageText = null; state.Candidate = false; state.Evidence = null;
        state.Summary.Text = isImage ? "이미지 · 글자 읽는 중…" : $"{kind} · 본문 읽는 중…";
        state.Kind = null; state.Status = null;
        Render();
        var content = await extractor.ExtractAsync(asset, stop);
        if (closed) return;
        int characters = content.Segments.Sum(x => x.Text.Length);
        bool readable = content.Status is ExtractionStatus.Ready or ExtractionStatus.Partial;
        state.Summary.Text = !readable ? kind + Size(asset)
            : isImage ? $"이미지 · 글자 {characters:N0}자"
            : slides ? $"슬라이드 {content.TotalPages}장 · {characters:N0}자"
            : content.TotalPages is int pages && isPdf ? $"PDF · {pages}쪽 · {characters:N0}자" : $"{kind} · {characters:N0}자";
        if (content.Status == ExtractionStatus.NoText && isImage) state.Summary.Text = "이미지 · 글자 없음";
        var (statusKind, statusText, tip) = isImage ? ImageResult(content)
            : extractor is OfficeTextExtractor ? OfficeResult(content, slides) : DocumentResult(content, isPdf);
        if (statusText is not null) state.Set(statusKind, statusText, tip);
        if (isImage && content.Status is ExtractionStatus.Failed or ExtractionStatus.InvalidContent)
        {
            // A failure is not "no text": offer to read again. Storage stays available.
            state.Retry = () => ReadAssetAsync(state, extractor, inspectionStop.Token);
            Render();
            return;
        }
        if (!readable) { Render(); return; }
        if (isImage) state.ImageText = string.Join("\n", content.Segments.Select(x => x.Text));
        string? partial = content.Status == ExtractionStatus.Partial ? state.Status : null;
        state.Set(StatusKind.Info, "일정·할 일 찾는 중…");
        Render();
        var recommendation = await recommender.RecommendAsync(content, stop);
        if (closed) return;
        var (recommendKind, recommendText) = RecommendationText(recommendation, content.Status, slides);
        // A partial read keeps its warning unless a candidate was found (then both in one line).
        if (partial is not null && recommendation.Status != RecommendationStatus.Suggested) state.Set(StatusKind.Warning, partial);
        else state.Set(recommendKind, partial is null ? recommendText : $"{recommendText} · 일부만 읽음");
        var workItem = recommendation.Actions.FirstOrDefault(x => x.Action == RecommendedAction.CreateWorkItem);
        if (workItem is { Evidence.Count: > 0 })
        {
            state.Candidate = true;
            state.Evidence = string.Join("\n\n", workItem.Evidence.Select(x => x.Text));
            // The dashboard's waiting list keeps only title, date, kind and source of what was found here.
            state.Pending = RememberCandidatesAsync(asset.Name, workItem.Evidence[0].Page, state.Evidence);
        }
        Render();
    }

    /// <summary>A failure here only means the dashboard will not list the item; the drop flow itself continues.</summary>
    private static async Task<string?> RememberCandidatesAsync(string source, int? page, string evidence)
    {
        try { return await Dashboard.PendingCandidates.AddAsync(source, page, AnnouncementParser.ParseAll(evidence)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    // Audio: code-provided choices (import into the recording feature) and storage; no model, no sending.
    private async Task OfferAudioAsync(AssetState state, CancellationToken stop)
    {
        state.Summary.Text = "음성 · 길이 확인 중…";
        Render();
        var probe = await Task.Run(() => RecordingStore.Probe(state.Asset.Path), stop);
        if (closed) return;
        string length = $"{(int)probe.Seconds / 60}분 {(int)probe.Seconds % 60}초";
        state.Summary.Text = probe.Status is AudioImportStatus.Ready or AudioImportStatus.TooLong ? $"음성 · {length}" : "음성" + Size(state.Asset);
        switch (probe.Status)
        {
            case AudioImportStatus.Ready: state.Set(StatusKind.Info, "원본 유지 · 전송 전 녹음 창에서 확인", "전사·요약은 녹음 창에서 보낼 내용과 비용을 확인한 뒤에만 진행"); state.AudioReady = true; break;
            case AudioImportStatus.TooLong: state.Set(StatusKind.Warning, "5분 초과 · 창고 등록 가능", "녹음 기능은 5분 이내 음성만 전사·요약"); break;
            case AudioImportStatus.Empty: state.Set(StatusKind.Warning, "재생 길이 없음 · 창고 등록 가능"); break;
            default: state.Set(StatusKind.Error, "음성 열기 실패 · 형식·손상 확인", "mp3·m4a·aac·wav·wma·flac 파일인지, 손상되지 않았는지 확인"); break;
        }
    }

    // ---- Status line and actions --------------------------------------------------------------------------

    // One line: the latest action result, else the most important file status (error > warning > candidate > info).
    private void RenderStatus()
    {
        StatusKind kind; string? line; string? tip = null; string? retry = null;
        if (inspectionFailed) { kind = StatusKind.Error; line = "파일 확인 실패"; retry = "다시 시도"; }
        else if (actionResult is { } result) { kind = result.Kind; line = result.Text; }
        else
        {
            var top = assets.Where(x => x.Status is not null)
                .OrderBy(x => x.Kind switch { StatusKind.Error => 0, StatusKind.Warning => 1, _ => x.Candidate ? 2 : 3 }).FirstOrDefault();
            if (paths is not null && !inspected) { kind = StatusKind.Info; line = "파일 확인 중"; }
            else if (top is null) { kind = StatusKind.Info; line = null; }
            else { kind = top.Kind ?? StatusKind.Info; line = top.Status; tip = top.Tip; }
        }
        status.Kind = kind; status.Text = line; status.ToolTip = tip;
        status.ActionText = retry;
        status.Visibility = string.IsNullOrEmpty(line) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Render()
    {
        if (closed) return;
        RenderStatus();
        actions.Children.Clear();
        if (text is not null)
        {
            Primary("일정·할 일 찾기", "search", () => { Planner.PlannerWindow.OpenNoticeText(text); return Task.CompletedTask; });
            MenuRow("클립보드 서랍에 보관", "inbox", async () => ShowResult(await ClipboardShelfWindow.SaveDroppedTextAsync(text)), closeOnSuccess: false);
            MenuRow("스티커 메모로 열기", "sticky-note", () => { StickyNoteWindow.OpenDraft(Guid.NewGuid(), text); return Task.CompletedTask; });
            return;
        }
        int storable = assets.Count(x => x.Asset.Readiness != IntakeReadiness.Unavailable);
        if (assets.Count > 1)
        {
            // Several files: row text buttons, and one primary for storage.
            foreach (var state in assets)
                state.RowAction.Content = state.Candidate ? RowButton("일정 등록", () => RegisterCandidatesAsync(state))
                    : state.AudioReady ? RowButton("요약 가져오기", () => ImportAudioAsync(state))
                    : state.Retry is { } again ? RowButton("다시 읽기", again, closeOnSuccess: false) : null;
            var storeAll = Primary($"펫 창고에 {storable}개 등록", "archive", StoreAsync);
            storeAll.IsEnabled = inspected && canStore;
            return;
        }
        var single = assets.FirstOrDefault();
        if (single is not null)
        {
            if (single.Candidate) Primary("일정·할 일로 등록", "calendar-plus", () => RegisterCandidatesAsync(single));
            if (single.AudioReady) Primary("녹음 요약으로 가져오기", "mic", () => ImportAudioAsync(single));
            if (single.ImageText is string imageText)
            {
                MenuRow("글자 복사", "copy", () => { Clipboard.SetText(imageText); actionResult = (StatusKind.Success, "글자 복사됨"); RenderStatus(); return Task.CompletedTask; }, closeOnSuccess: false);
                MenuRow("클립보드 서랍에 보관", "inbox", async () =>
                {
                    if (imageText.Length > 10000) { actionResult = (StatusKind.Warning, "서랍은 10,000자까지 · 글자 복사 사용"); RenderStatus(); return; }
                    ShowResult(await ClipboardShelfWindow.SaveDroppedTextAsync(imageText));
                }, closeOnSuccess: false);
            }
            if (single.Retry is { } again) MenuRow("다시 읽기", "refresh-cw", again, closeOnSuccess: false);
        }
        // Storage stays disabled until inspection has finished (as before).
        var store = MenuRow("펫 창고에 등록", "archive", StoreAsync);
        store.IsEnabled = inspected && canStore;
    }

    private void ShowResult(bool added)
    {
        actionResult = added ? (StatusKind.Success, "서랍에 보관됨") : (StatusKind.Info, "이미 보관한 내용");
        RenderStatus();
    }

    // Existing storage flow owns scanning, confirmation and persistence.
    private async Task StoreAsync() { if (paths is not null) await ((App)Application.Current).Storage.Show().ImportAsync(paths); }

    // Opens the planner's 공지에서 찾기 panel with the evidence (7-1e); saving still needs confirmation there.
    private async Task RegisterCandidatesAsync(AssetState state)
    {
        if (state.Evidence is null) return;
        Planner.PlannerWindow.OpenNoticeText(state.Evidence);
        try { if (state.Pending is not null && await state.Pending is string batch) await Dashboard.PendingCandidates.RemoveBatchAsync(batch); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the dashboard list prunes itself after 7 days
    }

    private async Task ImportAudioAsync(AssetState state)
    {
        var app = (App)Application.Current;
        actionResult = (StatusKind.Info, "녹음 기능으로 가져오는 중…"); RenderStatus();
        var result = await Task.Run(() => new RecordingStore(app.RecordingStoreRoot).Import(state.Asset.Path, inspectionStop.Token));
        if (result.Status != AudioImportStatus.Ready || result.Recording is null)
            throw new ActionFailure(result.Status == AudioImportStatus.Failed ? "음성 가져오기 실패 · 저장 공간·파일 확인" : "가져올 수 없는 음성");
        await app.OpenRecordingAsync(result.Recording.Id);
    }

    /// <summary>A failure whose short text is shown as is (2-2); anything else shows '실행 실패' and goes to the log.</summary>
    private sealed class ActionFailure(string message) : Exception(message);

    // Primary: filled 32px accent button, full width, icon + label. Only one per state.
    private Button Primary(string label, string icon, Func<Task> action, bool closeOnSuccess = true)
    {
        var button = Action(label, icon, "Ui.Button.Primary", action, closeOnSuccess);
        button.Margin = new Thickness(0, 0, 0, 4);
        return button;
    }

    // The rest: 32px menu rows (quiet button: icon + 13 Medium, no fill until hover).
    private Button MenuRow(string label, string icon, Func<Task> action, bool closeOnSuccess = true) =>
        Action(label, icon, "Ui.Button.Quiet", action, closeOnSuccess);

    private Button Action(string label, string icon, string style, Func<Task> action, bool closeOnSuccess)
    {
        var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch };
        button.SetResourceReference(StyleProperty, style);
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        UiPart.SetIcon(button, icon);
        Wire(button, action, closeOnSuccess);
        actions.Children.Add(button);
        return button;
    }

    // A file row's text button (several files): 12 Medium accent.
    private Button RowButton(string label, Func<Task> action, bool closeOnSuccess = true)
    {
        var button = new Button { Content = label, Height = 24, Padding = new Thickness(6, 0, 6, 0), FontSize = 12 };
        button.SetResourceReference(StyleProperty, "Ui.Button.Quiet");
        button.SetResourceReference(ForegroundProperty, "Theme.accent-text");
        Wire(button, action, closeOnSuccess);
        return button;
    }

    private void Wire(Button button, Func<Task> action, bool closeOnSuccess)
    {
        button.Click += async (_, _) =>
        {
            if (busy) return;
            busy = true;
            button.IsEnabled = false;
            try { await action(); if (closeOnSuccess) Close(); }
            catch (Exception ex)
            {
                if (ex is not ActionFailure) System.Diagnostics.Trace.WriteLine("Drop action failed: " + ex);
                actionResult = (StatusKind.Error, ex is ActionFailure ? ex.Message : "실행 실패");
                RenderStatus();
            }
            finally { busy = false; button.IsEnabled = true; }
        };
    }

    // ---- Result wording (rule 2-2: short noun phrases; limits only where they matter) ----------------------

    private static (StatusKind, string?, string?) ImageResult(ExtractedContent content) => content.Status switch
    {
        ExtractionStatus.Ready => (StatusKind.Info, null, null),
        ExtractionStatus.NoText => (StatusKind.Warning, "글자 없음 · 창고 등록 가능", null),
        ExtractionStatus.RecognizerMissing => (StatusKind.Error, "한국어 글자 인식기 없음", "Windows 설정 › 시간 및 언어 › 언어 및 지역에서 한국어 언어 팩 설치"),
        ExtractionStatus.LimitExceeded => (StatusKind.Warning, "50MB 초과 · 글자 읽지 않음", null),
        ExtractionStatus.InvalidContent => (StatusKind.Error, "이미지 열기 실패 · 형식·손상 확인", null),
        _ => (StatusKind.Error, "글자 읽기 실패", null)
    };

    private static (StatusKind, string?, string?) OfficeResult(ExtractedContent content, bool slides) => content.Status switch
    {
        ExtractionStatus.Ready => (StatusKind.Info, null, null),
        ExtractionStatus.Partial => (StatusKind.Warning, $"일부만 읽음 · 슬라이드 {content.TotalPages}장 중 {content.TextlessPages}장 글자 없음", "그림만 있는 슬라이드"),
        ExtractionStatus.NoText => (StatusKind.Warning, "글자 없음 · 창고 등록 가능", null),
        ExtractionStatus.LimitExceeded => (StatusKind.Warning, "읽기 제한 초과", slides ? "10 MiB · 슬라이드 200장 · 50만 자" : "10 MiB · 50만 자"),
        ExtractionStatus.PasswordRequired => (StatusKind.Error, "암호 보호 파일 · 해제한 사본 필요", null),
        ExtractionStatus.InvalidContent => (StatusKind.Error, "손상 또는 형식 불일치 · 창고 등록 가능", null),
        _ => (StatusKind.Error, "본문 읽기 실패 · 파일 접근 확인", null)
    };

    private static (StatusKind, string?, string?) DocumentResult(ExtractedContent content, bool isPdf) => content.Status switch
    {
        ExtractionStatus.Ready => (StatusKind.Info, null, null),
        ExtractionStatus.Partial => (StatusKind.Warning, $"일부만 읽음 · {content.TotalPages}쪽 중 {content.TextlessPages}쪽 글자 없음", "스캔된 쪽은 글자 인식(OCR) 필요"),
        ExtractionStatus.NoText when isPdf => (StatusKind.Warning, "스캔본 · 글자 없음", "스캔본은 글자 인식(OCR) 필요"),
        ExtractionStatus.NoText => (StatusKind.Warning, "읽을 내용 없음", null),
        ExtractionStatus.LimitExceeded when isPdf => (StatusKind.Warning, "읽기 제한 초과 · 10 MiB·100쪽", "10 MiB · 100쪽 · 50만 자"),
        ExtractionStatus.LimitExceeded => (StatusKind.Warning, "1 MiB 초과 · 본문 읽지 않음", null),
        ExtractionStatus.PasswordRequired => (StatusKind.Error, "암호 보호 PDF · 해제한 사본 필요", null),
        ExtractionStatus.InvalidContent when isPdf => (StatusKind.Error, "PDF 형식 확인 실패", null),
        ExtractionStatus.UnsupportedEncoding => (StatusKind.Warning, "UTF-8로 저장 필요", null),
        ExtractionStatus.InvalidContent => (StatusKind.Error, "일반 텍스트로 읽을 수 없음", null),
        _ => (StatusKind.Error, isPdf ? "PDF 읽기 실패 · 손상·접근 확인" : "본문 읽기 실패 · 파일 접근 확인", null)
    };

    private static (StatusKind, string) RecommendationText(RecommendationResult result, ExtractionStatus read, bool slides) => result.Status switch
    {
        RecommendationStatus.Suggested => (StatusKind.Info, "일정·할 일 후보" +
            (result.Actions[0].Evidence[0].Page is int page ? (slides ? $" · {page}번 슬라이드부터" : $" · {page}쪽부터") : "")),
        RecommendationStatus.None when read == ExtractionStatus.Partial => (StatusKind.Info, "읽은 부분에 일정·할 일 후보 없음"),
        RecommendationStatus.None => (StatusKind.Info, "일정·할 일 후보 없음"),
        RecommendationStatus.ModelNotConnected => (StatusKind.Info, "추천 모델 미설치 · 내용 추천 건너뜀"),
        RecommendationStatus.Failed => (StatusKind.Warning, "추천 모델 실행 실패"),
        _ => (StatusKind.Info, "내용 추천 보류")
    };

    // ---- Entry (unchanged) ---------------------------------------------------------------------------------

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

}
