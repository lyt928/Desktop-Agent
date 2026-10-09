using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent.Features.Timer;

internal static class TimerUiTests
{
    public static async Task RunAsync()
    {
        var window = new TimerWindow();
        try {
            window.Show();
            await Task.Delay(100);
            Check(window.DisplayTime == "00:00:00" && window.ExtraRepeats.Value == 0, "zero defaults");
            var editor = window.FocusMinutes.Editor;
            var invalidText = new TextCompositionEventArgs(Keyboard.PrimaryDevice,
                new TextComposition(InputManager.Current, editor, "x")) { RoutedEvent = TextCompositionManager.PreviewTextInputEvent };
            editor.RaiseEvent(invalidText);
            Check(invalidText.Handled, "letters blocked at input boundary");
            var paste = new DataObjectPastingEventArgs(new DataObject(DataFormats.UnicodeText, "-5"), false, DataFormats.UnicodeText);
            editor.RaiseEvent(paste);
            Check(paste.CommandCancelled, "invalid paste blocked");
            editor.Focus();
            Check(editor.SelectionLength == editor.Text.Length, "focus selects existing digits");
            editor.Text = "9";
            editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor), 0, Key.Enter)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Check(editor.Text == "09" && window.FocusMinutes.Value == 9, "Enter commits and formats");
            window.FocusMinutes.Editor.Text = "7"; window.FocusMinutes.Commit();
            Check(window.FocusMinutes.Editor.Text == "07" && window.DisplayTime == "00:07:00", "commit updates display");
            window.FocusMinutes.Editor.Text = ""; window.FocusMinutes.Commit();
            Check(window.FocusMinutes.Value == 0, "empty commit becomes zero");
            window.FocusMinutes.Editor.Text = "99"; window.FocusMinutes.Commit();
            Check(window.FocusMinutes.Value == 59, "minutes bounded");
            window.FocusMinutes.SetValue(0);
            window.LongMinutes.SetValue(15); window.LongBreakEnabled.IsChecked = false;
            Check(!window.LongMinutes.IsEnabled && window.LongMinutes.Value == 15, "OFF preserves disabled long break");
            window.LongBreakEnabled.IsChecked = true;
            Check(window.LongMinutes.IsEnabled, "ON restores long break editing");
            window.LongMinutes.SetValue(0);
            window.Minutes.SetValue(55); window.AddSeconds(600);
            Check(window.Hours.Value == 1 && window.Minutes.Value == 5, "quick add carries minutes");
            window.Hours.SetValue(99); window.Minutes.SetValue(59); window.Seconds.SetValue(59); window.AddSeconds(3600);
            Check(window.Hours.Value == 99 && window.Minutes.Value == 59 && window.Seconds.Value == 59, "quick add saturates at max");
            window.Hours.SetValue(0); window.Minutes.SetValue(0); window.Seconds.SetValue(0);
            Render(window, "pomodoro-preview.png");
            window.GeneralTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(window.DisplayTime == "00:00:00", "general tab has independent time");
            Render(window, "timer-preview.png");
        } finally { window.Close(); }
    }
    internal static void Render(TimerWindow window, string name) {
            window.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            var output = Path.Combine(AppContext.BaseDirectory, name);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(output); encoder.Save(file);
            Console.WriteLine("Timer UI render: " + output);
    }
    private static void Check(bool passed, string message) {
        if (!passed) throw new InvalidOperationException("Timer UI: " + message);
        Console.WriteLine("PASS: Timer UI " + message);
    }
}
