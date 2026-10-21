using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopAgent.Features.Campus;
using DesktopAgent.Features.ClipboardShelf;
using DesktopAgent.Features.StickyNotes;

namespace DesktopAgent.Features.QuickActions;

// A drop only opens choices. No imported content is saved before a choice is made.
internal sealed class QuickDropWindow : Appearance.ProductWindow
{
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private bool busy;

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
        Content = panel;
        panel.Children.Add(new TextBlock {
            Text = paths is null ? "드롭한 문장으로 무엇을 할까요?" :
                paths.Length == 1 ? $"{Path.GetFileName(paths[0])}으로 무엇을 할까요?" :
                $"파일·폴더 {paths.Length}개로 무엇을 할까요?",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        });
        if (paths is not null)
            AddAction(panel, "펫 창고에 등록 · 원본 유지", async () =>
                await ((App)Application.Current).Storage.Show().ImportAsync(paths));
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
                AnnouncementWindow.OpenText(text);
                return Task.CompletedTask;
            });
        }
        status.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        status.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(status);
    }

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

    private void AddAction(Panel panel, string label, Func<Task> action, bool closeOnSuccess = true)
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
    }
}
