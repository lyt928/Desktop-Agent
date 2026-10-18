using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DesktopAgent.Features.Timer;

// Shared bounded numeric input. Editing may be empty; committing normalizes it.
public sealed class TimerNumberInput : StackPanel
{
    public TextBox Editor { get; }
    public int Maximum { get; }
    public int Value { get; private set; }
    public event Action? ValueChanged;

    public TimerNumberInput(int maximum, string unit, bool vertical = false)
    {
        Maximum = maximum;
        Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;
        Editor = new TextBox {
            Text = "00", Width = vertical ? 112 : 58, Height = 38,
            FontSize = 20, TextAlignment = TextAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Foreground = DesktopAgent.Appearance.ThemeControls.Foreground, Background = DesktopAgent.Appearance.ThemeControls.Surface,
            BorderBrush = DesktopAgent.Appearance.AppTheme.Brush("control-edge"), BorderThickness = new Thickness(1),
            MaxLength = 2, Margin = new Thickness(3)
        };
        System.Windows.Automation.AutomationProperties.SetName(Editor, unit);
        Editor.PreviewTextInput += (_, e) => e.Handled = !Digits(e.Text);
        Editor.PreviewKeyDown += (_, e) => {
            if (e.Key == Key.Space) e.Handled = true;
            if (e.Key == Key.Enter) { Commit(); Editor.SelectAll(); e.Handled = true; }
        };
        DataObject.AddPastingHandler(Editor, (_, e) => {
            if (!e.DataObject.GetDataPresent(DataFormats.UnicodeText) ||
                e.DataObject.GetData(DataFormats.UnicodeText) is not string text || !Digits(text))
                e.CancelCommand();
        });
        Editor.PreviewMouseLeftButtonDown += (_, e) => {
            if (!Editor.IsKeyboardFocusWithin) { Editor.Focus(); e.Handled = true; }
        };
        Editor.GotKeyboardFocus += (_, _) => Editor.SelectAll();
        Editor.LostKeyboardFocus += (_, _) => Commit();
        Button Step(string label, int delta) {
            var button = new Button { Content = label, Width = vertical ? 52 : 30, Height = 34,
                FontSize = 21, Margin = new Thickness(2), Foreground = DesktopAgent.Appearance.ThemeControls.Foreground,
                Background = DesktopAgent.Appearance.ThemeControls.Surface };
            System.Windows.Automation.AutomationProperties.SetName(button, unit + (delta > 0 ? " 증가" : " 감소"));
            button.Click += (_, _) => { Commit(); SetValue(Value + delta); };
            return button;
        }
        if (vertical) {
            Children.Add(new TextBlock { Text = unit, HorizontalAlignment = HorizontalAlignment.Center,
                FontSize = 17, Margin = new Thickness(0, 0, 0, 6) });
            Children.Add(Editor);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            buttons.Children.Add(Step("−", -1)); buttons.Children.Add(Step("+", 1)); Children.Add(buttons);
        } else {
            Children.Add(Step("−", -1)); Children.Add(Editor);
            Children.Add(new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center });
            Children.Add(Step("+", 1));
        }
    }

    private static bool Digits(string text) => text.Length > 0 && text.All(c => c >= '0' && c <= '9');
    public void Commit() => SetValue(int.TryParse(Editor.Text, NumberStyles.None,
        CultureInfo.InvariantCulture, out var value) ? value : 0);
    public void SetValue(int value) {
        Value = Math.Clamp(value, 0, Maximum);
        Editor.Text = Value.ToString("D2", CultureInfo.InvariantCulture);
        ValueChanged?.Invoke();
    }
}
