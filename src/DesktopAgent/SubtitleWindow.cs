using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DesktopAgent.Services;
using Microsoft.Win32;

namespace DesktopAgent.Views
{
    public partial class SubtitleWindow : DesktopAgent.Appearance.ProductWindow
    {
        private readonly SpeechService service;
        private bool closed, closing, allowClose, ready;
        private Task? shutdown;
        private int readinessVersion;
        internal Task Ready { get; }
        internal Func<string?> ChooseModel { get; set; } = () =>
        {
            var dialog = new OpenFileDialog { Title = "음성 인식 모델 선택", Filter = "Whisper 모델 (*.bin)|*.bin", CheckFileExists = true, Multiselect = false };
            return dialog.ShowDialog() == true ? dialog.FileName : null;
        };
        public SubtitleWindow() : this(new SpeechService()) { }
        internal SubtitleWindow(SpeechService service)
        {
            this.service = service;
            SkipEntrance = true;
            InitializeComponent();
            ModelPathText.Text = service.ModelPath;
            service.StatusChanged += Changed;
            service.TextRecognized += Recognized;
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
            Closed += (_, _) => { closed = true; service.StatusChanged -= Changed; service.TextRecognized -= Recognized; };
            Ready = RefreshReadyAsync();
        }
        private void Changed(object? sender, SpeechStatus update) => Dispatch(() =>
        {
            if (update.RunId != service.RunId || update != service.Status) return;
            StateText.Text = update.Message;
            if (update.State == SpeechState.ModelMissing) ready = false;
            if (update.State is SpeechState.Idle or SpeechState.Stopping or SpeechState.Failed or SpeechState.ModelMissing)
            {
                SubtitleTextBlock.Text = "시작을 누른 뒤 인식한 원문 문장이 여기에 표시됩니다.";
                TranslatedSubtitleTextBlock.Text = "번역 자막이 여기에 표시됩니다.";
                TranslatedSubtitleTextBlock.Visibility = Visibility.Visible;
            }
            Update();
        });

        private void Recognized(object? sender, SpeechText text) => Dispatch(() =>
        {
            if (text.RunId == service.RunId && service.Status.State == SpeechState.Listening && service.IsBusy)
            {
                SubtitleTextBlock.Text = text.OriginalText;

                if (!string.IsNullOrEmpty(text.TranslatedText))
                {
                    TranslatedSubtitleTextBlock.Text = text.TranslatedText;
                    TranslatedSubtitleTextBlock.Visibility = Visibility.Visible;
                }
                else
                {
                    TranslatedSubtitleTextBlock.Visibility = Visibility.Collapsed;
                }
            }
        });

        private void Dispatch(Action action)
        {
            if (closed || closing || Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(new Action(() => { if (!closed && !closing) action(); }));
        }
        private async Task RefreshReadyAsync()
        {
            int version = ++readinessVersion;
            ready = false; Update();
            bool found = await service.CheckReadyAsync();
            if (closed || closing || version != readinessVersion) return;
            ready = found;
            StateText.Text = service.Status.Message; Update();
        }
        private async void CheckReady(object sender, RoutedEventArgs e) => await RefreshReadyAsync();
        private async void SelectModel(object sender, RoutedEventArgs e)
        {
            if (service.IsBusy || closing) return;
            string? path = ChooseModel(); if (path is null) return;
            try { service.ModelPath = path; ModelPathText.Text = service.ModelPath; await RefreshReadyAsync(); }
            catch (Exception) { StateText.Text = "모델 경로를 확인하지 못했습니다. 파일을 다시 선택해 주세요."; }
        }
        private void Start(object sender, RoutedEventArgs e)
        {
            if (closing || !ready || service.IsBusy) return;

            string selectedLang = "None";
            if (TargetLanguageComboBox.SelectedItem is ComboBoxItem selectedItem && selectedItem.Tag is string tag)
            {
                selectedLang = tag;
            }

            service.StartListening(selectedLang);
            Update();
        }
        private async void Stop(object sender, RoutedEventArgs e)
        {
            await service.StopAsync();
            if (!closed && !closing)
            {
                SubtitleTextBlock.Text = "중지했습니다.";
                TranslatedSubtitleTextBlock.Text = "";
                Update();
            }
        }
        private void Update()
        {
            bool busy = service.IsBusy;
            StartButton.IsEnabled = ready && !busy && !closing;
            StopButton.IsEnabled = busy && service.Status.State != SpeechState.Stopping && !closing;
            SelectModelButton.IsEnabled = CheckButton.IsEnabled = TargetLanguageComboBox.IsEnabled = !busy && !closing;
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
