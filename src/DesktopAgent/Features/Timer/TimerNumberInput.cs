using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using DesktopAgent.Appearance;

namespace DesktopAgent.Features.Timer;

// Bounded number box (7-5a): 52×32 field with Galmuri Mono 13 digits and small up/down arrows inside on the right,
// then the unit (12, muted). Typing, the arrows, the mouse wheel and ↑↓ change it; editing may be empty and
// committing normalizes it (same rules as before).
public sealed class TimerNumberInput : StackPanel
{
    public TextBox Editor { get; }
    public int Maximum { get; }
    public int Value { get; private set; }
    public event Action? ValueChanged;

    public TimerNumberInput(int maximum, string unit)
    {
        Maximum = maximum;
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;
        Margin = new Thickness(8, 0, 0, 0);
        Editor = new TextBox
        {
            Text = "00", MaxLength = 2, FontFamily = AppTheme.PixelMonoFont, FontSize = 13, Tag = "ThemeSwatch",
            BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0),
            VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(9, 0, 0, 0), FocusVisualStyle = null
        };
        Editor.Template = PlainTextTemplate;
        Editor.SetResourceReference(TextBox.ForegroundProperty, "Theme.ink");
        Editor.SetResourceReference(TextBox.CaretBrushProperty, "Theme.accent");
        AutomationProperties.SetName(Editor, unit);
        Editor.PreviewTextInput += (_, e) => e.Handled = !Digits(e.Text);
        Editor.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Space) e.Handled = true;
            if (e.Key == Key.Enter) { Commit(); Editor.SelectAll(); e.Handled = true; }
            if (e.Key is Key.Up or Key.Down) { Step(e.Key == Key.Up ? 1 : -1); Editor.SelectAll(); e.Handled = true; }
        };
        DataObject.AddPastingHandler(Editor, (_, e) =>
        {
            if (!e.DataObject.GetDataPresent(DataFormats.UnicodeText) ||
                e.DataObject.GetData(DataFormats.UnicodeText) is not string text || !Digits(text))
                e.CancelCommand();
        });
        Editor.GotKeyboardFocus += (_, _) => Editor.SelectAll();
        Editor.LostKeyboardFocus += (_, _) => Commit();

        var arrows = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 3, 0) };
        arrows.Children.Add(Arrow("chevron-up", unit + " 증가", 1));
        arrows.Children.Add(Arrow("chevron-down", unit + " 감소", -1));
        var inner = new DockPanel();
        DockPanel.SetDock(arrows, Dock.Right); inner.Children.Add(arrows);
        inner.Children.Add(Editor);
        var box = new Border { Width = 52, Height = 32, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = inner, Cursor = Cursors.IBeam };
        box.SetResourceReference(Border.BackgroundProperty, "Theme.field");
        box.SetResourceReference(Border.BorderBrushProperty, "Theme.edge");
        box.MouseLeftButtonDown += (_, e) => { if (!Editor.IsKeyboardFocusWithin) { Editor.Focus(); e.Handled = true; } };
        box.MouseWheel += (_, e) => { if (!IsEnabled) return; Step(e.Delta > 0 ? 1 : -1); e.Handled = true; };
        // Focus shows the accent edge like the other inputs.
        Editor.GotKeyboardFocus += (_, _) => box.SetResourceReference(Border.BorderBrushProperty, "Theme.accent");
        Editor.LostKeyboardFocus += (_, _) => box.SetResourceReference(Border.BorderBrushProperty, "Theme.edge");
        Children.Add(box);
        var label = new TextBlock { Text = unit, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        Children.Add(label);
        IsEnabledChanged += (_, _) => Opacity = IsEnabled ? 1 : .45;
    }

    private RepeatButton Arrow(string icon, string name, int delta)
    {
        var button = new RepeatButton { Width = 14, Height = 13, Padding = new Thickness(0), Focusable = false, Cursor = Cursors.Hand,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Template = ArrowTemplate, Delay = 400, Interval = 80,
            Content = new LucideIcon { Kind = icon, Size = 12 } };
        ((LucideIcon)button.Content).SetResourceReference(LucideIcon.ForegroundProperty, "Theme.muted");
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => Step(delta);
        return button;
    }

    private void Step(int delta) { Commit(); SetValue(Value + delta); }

    private static readonly ControlTemplate PlainTextTemplate = (ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="TextBox">
          <ScrollViewer x:Name="PART_ContentHost" VerticalAlignment="Center" Focusable="False"/>
        </ControlTemplate>
        """);
    private static readonly ControlTemplate ArrowTemplate = (ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="RepeatButton">
          <Border x:Name="chrome" Background="Transparent" CornerRadius="3"><ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="chrome" Property="Background" Value="{DynamicResource Theme.hover-strong}"/></Trigger>
            <Trigger Property="IsPressed" Value="True"><Setter TargetName="chrome" Property="Background" Value="{DynamicResource Theme.selected}"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    private static bool Digits(string text) => text.Length > 0 && text.All(c => c >= '0' && c <= '9');
    public void Commit() => SetValue(int.TryParse(Editor.Text, NumberStyles.None,
        CultureInfo.InvariantCulture, out var value) ? value : 0);
    public void SetValue(int value)
    {
        Value = Math.Clamp(value, 0, Maximum);
        Editor.Text = Value.ToString("D2", CultureInfo.InvariantCulture);
        ValueChanged?.Invoke();
    }
}
