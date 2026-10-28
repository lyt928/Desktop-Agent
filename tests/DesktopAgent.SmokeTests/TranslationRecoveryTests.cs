using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent.Common.Navigation;
using DesktopAgent.Services;
using DesktopAgent.Views;

internal static class TranslationRecoveryTests
{
    private sealed class Session : ISpeechSession
    {
        public int Disposed; public bool Fail, HoldCleanup;

        public Action<string, string>? Emit;

        public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task RunAsync(string path, string targetLanguage, Action listening, Action<string, string> text, CancellationToken stop)
        {
            Emit = text;
            if (Fail) throw new IOException("Synthetic engine failure");
            listening(); Started.SetResult();
            try { await Task.Delay(Timeout.Infinite, stop); }
            finally { if (HoldCleanup) await Release.Task; }
        }
        public void Dispose() => Disposed++;
    }
    public static async Task RunAsync()
    {
        await ServiceAsync(); await UiAsync(); await MenuAsync();
    }
    private static async Task ServiceAsync()
    {
        int creates = 0; bool available = false;
        var sessions = new List<Session>();
        await using var service = new SpeechService(_ => available, () => { creates++; var s = new Session(); sessions.Add(s); return s; });
        Check(creates == 0 && !service.IsBusy, "constructing service does not open a microphone or engine");
        Check(!await service.CheckReadyAsync() && creates == 0, "missing model preflight creates no engine");
        await service.StartAsync();
        Check(!service.IsBusy && service.Status.State == SpeechState.ModelMissing && creates == 0, "missing model failure resets lifetime without capture");
        await service.StartAsync();
        Check(service.RunId == 2 && !service.IsBusy, "missing model can retry without an intervening stop");
        available = true;
        var firstRun = service.StartAsync(); await WaitAsync(() => sessions.Count == 1 && service.Status.State == SpeechState.Listening);
        Check(ReferenceEquals(firstRun, service.StartAsync()) && creates == 1, "duplicate start shares the running worker");
        int textCount = 0; service.TextRecognized += (_, _) => textCount++;
        var first = sessions[0];

        first.Emit!("합성 원문", string.Empty);
        Check(textCount == 1, "active run emits only current transcript");

        first.HoldCleanup = true; var stopping = service.StopAsync();
        Check(service.IsBusy && service.Status.State == SpeechState.Stopping && !stopping.IsCompleted, "stop waits for worker cleanup without premature idle");
        Check(ReferenceEquals(firstRun, service.StartAsync()) && creates == 1, "start during cleanup cannot overlap a second capture");

        first.Emit("늦은 합성 문장", string.Empty);
        Check(textCount == 1, "cancelled run drops late text before cleanup ends");

        first.Release.SetResult(); await stopping;
        Check(!service.IsBusy && first.Disposed == 1 && service.Status.State == SpeechState.Idle, "stop drains and disposes the owned session once");
        _ = service.StartAsync(); await WaitAsync(() => sessions.Count == 2 && service.Status.State == SpeechState.Listening);

        first.Emit("이전 실행 문장", string.Empty);
        Check(textCount == 1, "previous run cannot publish into a restarted session");

        await service.StopAsync(); Check(sessions[1].Disposed == 1, "restarted session independently releases its resources");
        int failures = 0; var brokenSessions = new List<Session>();
        await using var broken = new SpeechService(_ => true, () => { failures++; var s = new Session { Fail = true }; brokenSessions.Add(s); return s; });
        await broken.StartAsync(); await broken.StartAsync();
        Check(failures == 2 && !broken.IsBusy && broken.Status.State == SpeechState.Failed, "engine initialization failure is retryable and never reports listening");
        Check(brokenSessions.All(s => s.Disposed == 1), "failed engine sessions are also disposed exactly once");
        int factoryCalls = 0;
        await using var factoryFailure = new SpeechService(_ => true, () => { factoryCalls++; throw new IOException("Synthetic native library failure"); });
        await factoryFailure.StartAsync(); await factoryFailure.StartAsync();
        Check(factoryCalls == 2 && !factoryFailure.IsBusy && factoryFailure.Status.State == SpeechState.Failed, "native session factory failure also resets for explicit retry");
        using var gate = new ManualResetEventSlim(); using var entered = new ManualResetEventSlim(); int blockedCreates = 0;
        await using var blocked = new SpeechService(_ => { entered.Set(); gate.Wait(); return true; }, () => { blockedCreates++; return new Session(); });
        _ = blocked.StartAsync(); await WaitAsync(() => entered.IsSet);
        var stopped = blocked.StopAsync(); gate.Set(); await stopped;
        Check(blockedCreates == 0 && !blocked.IsBusy, "stop during readiness check prevents later capture creation");
        await using var actual = new SpeechService();
        actual.ModelPath = Path.Combine(Path.GetTempPath(), "DesktopAgent-T20-absent-" + Guid.NewGuid().ToString("N"), "ggml-base.bin");
        await actual.StartAsync(); await actual.StartAsync();
        Check(!actual.IsBusy && actual.Status.State == SpeechState.ModelMissing && actual.RunId == 2, "real missing-file service retries without model download or native capture");
        await actual.DisposeAsync(); bool rejected = false;
        try { actual.StartListening(); } catch (ObjectDisposedException) { rejected = true; }
        Check(rejected, "disposed window service cannot be restarted");
    }
    private static async Task UiAsync()
    {
        var sessions = new List<Session>();
        bool available = true;
        var service = new SpeechService(_ => available, () => { var s = new Session(); sessions.Add(s); return s; });
        var window = new SubtitleWindow(service); window.Show();
        try
        {
            await window.Ready; await Task.Delay(30);
            Check(sessions.Count == 0 && window.StartButton.IsEnabled && !window.StopButton.IsEnabled, "opening ready window waits for explicit start");
            window.ChooseModel = () => null; Click(window.SelectModelButton);
            Check(service.ModelPath == SpeechService.DefaultModelPath && sessions.Count == 0, "file picker cancel preserves path without starting");
            window.ChooseModel = () => Path.Combine(Path.GetTempPath(), "T20 chosen model reference.bin"); Click(window.SelectModelButton);
            await WaitAsync(() => window.ModelPathText.Text.EndsWith("T20 chosen model reference.bin", StringComparison.Ordinal));
            Check(sessions.Count == 0, "explicit model selection references a path without copying or running a model");
            await WaitAsync(() => window.StartButton.IsEnabled);
            available = false; Click(window.StartButton);
            await WaitAsync(() => service.Status.State == SpeechState.ModelMissing && !service.IsBusy && !window.StartButton.IsEnabled && window.SelectModelButton.IsEnabled);
            Check(sessions.Count == 0 && window.SelectModelButton.IsEnabled, "model disappearing after preflight fails without capture and leaves recovery controls usable");
            available = true; Click(window.CheckButton);
            await WaitAsync(() => window.StartButton.IsEnabled);
            Check(sessions.Count == 0, "readiness refresh recovers the missing-file state without automatically starting");
            Click(window.StartButton); await WaitAsync(() => service.Status.State == SpeechState.Listening && sessions.Count == 1);
            Check(!window.SelectModelButton.IsEnabled && !window.StartButton.IsEnabled && window.StopButton.IsEnabled, "listening disables duplicate start and model changes");

            // 🌟 수정: 인자 2개 전달
            sessions[0].Emit!("검증용 합성 자막", string.Empty);
            await WaitAsync(() => window.SubtitleTextBlock.Text == "검증용 합성 자막");

            window.Width = 360; await Task.Delay(30); Preview(window, "t20-listening-compact.png");
            Click(window.StopButton); await WaitAsync(() => !service.IsBusy && window.StartButton.IsEnabled);
            Check(window.SubtitleTextBlock.Text != "검증용 합성 자막" && sessions[0].Disposed == 1, "stop discards transcript and releases session");
            Click(window.StartButton); await WaitAsync(() => sessions.Count == 2 && service.Status.State == SpeechState.Listening);

            sessions[1].HoldCleanup = true; window.Close(); await Task.Delay(40);
            Check(window.IsVisible && service.Status.State == SpeechState.Stopping, "close defers destruction until capture cleanup finishes");
            bool dispatched = false; await window.Dispatcher.InvokeAsync(() => dispatched = true);
            Check(dispatched, "closing active capture keeps WPF dispatcher responsive");

            // 🌟 수정: 인자 2개 전달
            sessions[1].Emit!("닫힌 창으로 늦은 합성 문장", string.Empty);
            sessions[1].Release.SetResult();

            await window.ShutdownAsync(); Check(!window.IsVisible && sessions[1].Disposed == 1, "close drains active worker and removes subtitle window");
        }
        finally { foreach (var s in sessions) s.Release.TrySetResult(); await window.ShutdownAsync(); }
    }
    private static async Task MenuAsync()
    {
        var entry = FeatureCatalog.Groups.SelectMany(x => x.Entries).Single(x => x.Id == "Translation");
        Check(entry.Label.Contains("번역 준비 중"), "menu identifies the original-subtitle prototype accurately");
        entry.Open!(); var first = Application.Current.Windows.OfType<SubtitleWindow>().Single(); await first.Ready;
        entry.Open(); Check(Application.Current.Windows.OfType<SubtitleWindow>().Count() == 1, "repeated menu activation reuses one subtitle window");
        Check(Find<Button>(first).Any(x => AutomationProperties.GetName(x) == "닫기"), "real menu window exposes an accessible close button");
        first.Width = 420; await Task.Delay(40); Preview(first, "t20-ready-or-missing.png");
        first.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(first), 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        await WaitAsync(() => !first.IsVisible);
        Check(!Application.Current.Windows.OfType<SubtitleWindow>().Any(), "Esc closes the idle or model-missing notice");
        entry.Open(); var reopened = Application.Current.Windows.OfType<SubtitleWindow>().Single(); await reopened.Ready;
        Check(!ReferenceEquals(first, reopened), "closed notice can reopen as a fresh window");
        Click(Find<Button>(reopened).Single(x => AutomationProperties.GetName(x) == "닫기"));
        await WaitAsync(() => !reopened.IsVisible);
        entry.Open(); await FeatureCatalog.StopTranslationAsync();
        Check(!Application.Current.Windows.OfType<SubtitleWindow>().Any(), "app shutdown boundary closes the subtitle window without starting capture");
    }
    private static void Click(Button button) { Check(button.IsEnabled, "requested WPF control is enabled"); button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
    private static async Task WaitAsync(Func<bool> condition) { for (int i = 0; i < 200 && !condition(); i++) await Task.Delay(20); Check(condition(), "speech recovery action completes"); }
    private static IEnumerable<T> Find<T>(DependencyObject node) where T : DependencyObject
    { if (node is T match) yield return match; for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) foreach (var value in Find<T>(VisualTreeHelper.GetChild(node, i))) yield return value; }
    private static void Preview(Window window, string name)
    {
        window.UpdateLayout(); var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32); bitmap.Render(window);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap)); using var file = File.Create(Path.Combine(AppContext.BaseDirectory, name)); png.Save(file);
    }
    private static void Check(bool ok, string message) { if (!ok) throw new Exception("FAIL T20 recovery: " + message); Console.WriteLine("PASS T20 recovery: " + message); }
}