using System;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using DesktopAgent.Appearance;
using DesktopAgent.Services;

namespace DesktopAgent.Views
{
    // 음성 자막 (docs/features/menu-redesign.md 7-7c): a band at the bottom centre of the screen. SpeechService (recognition,
    // model checks, microphone handling) is unchanged; the model file is chosen in 설정 › 음성 자막 (7-5b).
    public partial class SubtitleWindow : ProductWindow
    {
        private readonly SpeechService service;
        private bool closed, closing, allowClose, ready, stopped, checking;
        private Task? shutdown;
        private int readinessVersion;
        internal Task Ready { get; }
        /// <summary>'설정 열기' on the missing-model line (opens 설정 › 음성 자막).</summary>
        internal static Action? OpenSettings { get; set; }
        public SubtitleWindow() : this(new SpeechService()) { }
        internal SubtitleWindow(SpeechService service)
        {
            this.service = service;
            SkipEntrance = true; PreserveSurface = true; // the band draws its own surface (no window frame)
            InitializeComponent();
            PaintBand(); AppTheme.Changed += PaintBand;
            UpdateLabel();
            service.StatusChanged += Changed;
            service.TextRecognized += Recognized;
            StateLine.ActionClick += (_, _) => OpenSettings?.Invoke();
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
            MouseEnter += (_, _) => ShowControls(true);
            MouseLeave += (_, _) => ShowControls(false);
            Band.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not System.Windows.Controls.Button) DragMove(); };
            Loaded += (_, _) => PlaceAtBottom();
            SizeChanged += (_, e) => { if (e.HeightChanged && IsLoaded) PlaceAtBottom(keepLeft: true); };
            Closed += (_, _) => { closed = true; AppTheme.Changed -= PaintBand; service.StatusChanged -= Changed; service.TextRecognized -= Recognized; };
            Ready = RefreshReadyAsync();
        }

        // Bottom centre of the work area; 720 wide, or the work area minus 48 on narrow screens.
        private void PlaceAtBottom(bool keepLeft = false)
        {
            var area = SystemParameters.WorkArea;
            Width = Math.Min(720, Math.Max(320, area.Width - 48));
            if (!keepLeft) Left = area.Left + (area.Width - Width) / 2;
            Top = area.Bottom - ActualHeight - 24;
        }

        private void PaintBand() => BandFill.Color = AppTheme.Brush("solid").Color;

        private void UpdateLabel()
        {
            string model = Path.GetFileNameWithoutExtension(service.ModelPath);
            if (model.StartsWith("ggml-", StringComparison.OrdinalIgnoreCase)) model = model[5..];
            ModelLabel.Text = $"음성 자막 · {model} 모델";
            ModelLabel.ToolTip = service.ModelPath;
        }

        // The control row shows while the pointer is over the band, and always while not listening (to start or close).
        private void ShowControls(bool hover)
        {
            bool show = hover || !service.IsBusy || SubtitleTextBlock.Visibility != Visibility.Visible;
            double target = show ? 1 : 0;
            if (show) Controls.Visibility = Visibility.Visible;
            if (AppTheme.ReducedMotion) { Controls.BeginAnimation(OpacityProperty, null); Controls.Opacity = target; if (!show) Controls.Visibility = Visibility.Collapsed; return; }
            var fade = new DoubleAnimation(target, MotionTokens.Sub);
            if (!show) fade.Completed += (_, _) => { if (Controls.Opacity == 0) Controls.Visibility = Visibility.Collapsed; };
            Controls.BeginAnimation(OpacityProperty, fade);
        }

        private void Changed(object? sender, SpeechStatus update) => Dispatch(() => {
            if (update.RunId != service.RunId || update != service.Status) return;
            if (update.State == SpeechState.ModelMissing) ready = false;
            if (update.State is SpeechState.Idle or SpeechState.Stopping or SpeechState.Failed or SpeechState.ModelMissing) ClearLines();
            Update();
        });
        private void Recognized(object? sender, SpeechText text) => Dispatch(() => {
            if (text.RunId != service.RunId || service.Status.State != SpeechState.Listening || !service.IsBusy) return;
            // The line before stays above in small muted text; the new one is the large line.
            if (SubtitleTextBlock.Text.Length > 0) { PreviousLine.Text = SubtitleTextBlock.Text; PreviousLine.Visibility = Visibility.Visible; }
            SubtitleTextBlock.Text = text.OriginalText; SubtitleTextBlock.Visibility = Visibility.Visible;
            TranslatedSubtitleTextBlock.Text = text.TranslatedText;
            TranslatedSubtitleTextBlock.Visibility = string.IsNullOrEmpty(text.TranslatedText) ? Visibility.Collapsed : Visibility.Visible;
            Update();
            if (!IsMouseOver) ShowControls(false);
        });
        private void ClearLines()
        {
            PreviousLine.Text = SubtitleTextBlock.Text = TranslatedSubtitleTextBlock.Text = "";
            PreviousLine.Visibility = SubtitleTextBlock.Visibility = TranslatedSubtitleTextBlock.Visibility = Visibility.Collapsed;
        }
        private void Dispatch(Action action)
        {
            if (closed || closing || Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(new Action(() => { if (!closed && !closing) action(); }));
        }
        private async Task RefreshReadyAsync()
        {
            int version = ++readinessVersion;
            ready = false; checking = true; Update();
            bool found = await service.CheckReadyAsync();
            if (closed || closing || version != readinessVersion) return;
            ready = found; checking = false; Update();
        }
        /// <summary>설정 › 음성 자막 (7-5b): the same model change from the settings window. False while listening.</summary>
        internal async Task<bool> UseModelAsync(string path)
        {
            if (service.IsBusy || closing) return false;
            service.ModelPath = path; UpdateLabel(); await RefreshReadyAsync();
            return true;
        }
        internal string ModelPath => service.ModelPath;
        private void Start(object sender, RoutedEventArgs e)
        {
            if (closing || !ready || service.IsBusy) return;
            stopped = false;
            string lang = TargetLanguageComboBox.SelectedItem is ComboBoxItem { Tag: string tag } ? tag : "None";
            service.StartListening(lang); Update();
        }
        private async void Stop(object sender, RoutedEventArgs e)
        { await service.StopAsync(); if (!closed && !closing) { stopped = true; ClearLines(); Update(); } }
        private void CloseClick(object sender, RoutedEventArgs e) => Close();

        // Plan-B line from the service state (its own longer sentence stays in the tooltip).
        private void Update()
        {
            bool busy = service.IsBusy;
            var state = service.Status.State;
            StartButton.IsEnabled = ready && !busy && !closing;
            StartButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
            StopButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            StopButton.IsEnabled = busy && state != SpeechState.Stopping && !closing;
            TargetLanguageComboBox.IsEnabled = !busy && !closing;
            LiveDot.Visibility = state == SpeechState.Listening ? Visibility.Visible : Visibility.Collapsed;
            bool showing = SubtitleTextBlock.Visibility == Visibility.Visible;
            (StatusKind kind, string text, string? action) = state switch
            {
                SpeechState.ModelMissing => (StatusKind.Warning, "음성 인식 모델 없음", "설정 열기"),
                SpeechState.Failed => (StatusKind.Error, "음성 인식 실패 · 모델·마이크 확인", (string?)null),
                SpeechState.Starting => (StatusKind.Info, "준비 중", null),
                SpeechState.Listening => (StatusKind.Info, "듣는 중 · 이 띠에만 표시", null),
                SpeechState.Stopping => (StatusKind.Info, "중지 중", null),
                _ when checking => (StatusKind.Info, "모델 확인 중", null),
                _ when stopped => (StatusKind.Info, "중지됨", null),
                _ => (StatusKind.Info, "시작 전 · 마이크 사용 안 함", null)
            };
            StateLine.Kind = kind; StateLine.Text = text; StateLine.ActionText = action is null || OpenSettings is null ? null : action;
            StateLine.ToolTip = service.Status.Message;
            StateLine.Visibility = showing ? Visibility.Collapsed : Visibility.Visible;
            if (!IsMouseOver) ShowControls(false);
        }
        internal Task ShutdownAsync() => shutdown ??= ShutdownCoreAsync();
        private async Task ShutdownCoreAsync()
        {
            closing = true; Update();
            await service.DisposeAsync();
            if (!closed) { allowClose = true; Close(); }
        }
        protected override void OnClosing(CancelEventArgs e)
        {
            if (!allowClose)
            {
                e.Cancel = true;
                Dispatcher.BeginInvoke(new Action(async () => await ShutdownAsync()));
                return;
            }
            base.OnClosing(e);
        }
    }
}
