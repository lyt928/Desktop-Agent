using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DesktopAgent.Features.ClipboardShelf;

internal sealed class ClipboardShelfWindow : Appearance.ProductWindow
{
    private static ClipboardShelfWindow? current;
    private static readonly ClipboardShelfStore sharedStore = new();
    private readonly ClipboardShelfStore store = sharedStore;
    private IReadOnlyList<ShelfEntry> items = Array.Empty<ShelfEntry>();
    private readonly TextBox search = new() { Margin = new Thickness(0, 0, 0, 9) };
    private readonly ComboBox kind = new() { Width = 115, Margin = new Thickness(8, 0, 0, 9) };
    private readonly ListBox results = new() { MinHeight = 170 };
    private readonly TextBox contents = new() { IsReadOnly = true, AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 100 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private bool busy;

    private ClipboardShelfWindow()
    {
        Title = "클립보드 서랍";
        Width = 560; Height = 640; MinWidth = 420; MinHeight = 440;
        ShowInTaskbar = true; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResize;
        var root = new DockPanel { Margin = new Thickness(18, 6, 18, 18) };
        Content = root;

        var top = new StackPanel();
        DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
        top.Children.Add(new TextBlock { Text = "복사한 내용을 직접 선택해 보관합니다. 자동으로 기록하지 않아요.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        var save = new Button { Content = "현재 복사한 내용 보관", Padding = new Thickness(12, 7, 12, 7),
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) };
        save.Click += async (_, _) => await RunAsync(SaveClipboardAsync);
        top.Children.Add(save);
        var filters = new DockPanel();
        top.Children.Add(filters);
        kind.ItemsSource = new[] { "전체", "링크", "명령어", "코드", "텍스트" };
        kind.SelectedIndex = 0;
        DockPanel.SetDock(kind, Dock.Right); filters.Children.Add(kind);
        search.ToolTip = "보관한 내용 검색";
        search.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "보관한 내용 검색");
        filters.Children.Add(search);
        search.TextChanged += (_, _) => Render();
        kind.SelectionChanged += (_, _) => Render();

        var bottom = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);
        bottom.Children.Add(new TextBlock { Text = "선택한 내용", Margin = new Thickness(0, 0, 0, 5) });
        contents.Height = 105;
        bottom.Children.Add(contents);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 9, 0, 0) };
        bottom.Children.Add(actions);
        var copy = new Button { Content = "다시 복사", Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 8, 0) };
        copy.Click += (_, _) => CopySelected(); actions.Children.Add(copy);
        var delete = new Button { Content = "삭제", Padding = new Thickness(10, 6, 10, 6) };
        delete.Click += async (_, _) => await RunAsync(DeleteSelectedAsync); actions.Children.Add(delete);
        status.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        bottom.Children.Add(status);

        results.SelectionChanged += (_, _) =>
            contents.Text = (results.SelectedItem as ListBoxItem)?.Tag is ShelfEntry selected ? selected.Text : "";
        root.Children.Add(results);
        Loaded += async (_, _) => await RunAsync(LoadAsync);
        Closed += (_, _) => { if (ReferenceEquals(current, this)) current = null; };
    }

    internal static void Open()
    {
        if (current is null) { current = new ClipboardShelfWindow(); current.Show(); }
        else { if (current.WindowState == WindowState.Minimized) current.WindowState = WindowState.Normal;
            current.Show(); current.Activate(); }
    }

    internal static async Task<bool> SaveDroppedTextAsync(string text)
    {
        var (_, added) = await sharedStore.AddAsync(text);
        if (current is not null)
        {
            current.items = await sharedStore.ListAsync();
            current.Render();
            current.status.Text = added ? "드롭한 내용을 보관했어요." : "이미 보관한 내용이에요.";
        }
        return added;
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        try { await action(); }
        catch (Exception ex) { status.Text = "처리하지 못했어요: " + ex.Message; }
        finally { busy = false; }
    }

    private async Task LoadAsync()
    {
        items = await store.ListAsync();
        Render();
        status.Text = $"{items.Count}개 보관 중";
    }

    private async Task SaveClipboardAsync()
    {
        if (!Clipboard.ContainsText()) throw new InvalidOperationException("복사한 텍스트가 없어요.");
        var text = Clipboard.GetText();
        var (_, added) = await store.AddAsync(text);
        items = await store.ListAsync();
        Render();
        status.Text = added ? "서랍에 보관했어요." : "이미 보관한 내용이에요.";
    }

    private void Render()
    {
        Guid? selected = (results.SelectedItem as ListBoxItem)?.Tag is ShelfEntry prior ? prior.Id : null;
        results.Items.Clear();
        string term = search.Text.Trim();
        string category = kind.SelectedItem as string ?? "전체";
        foreach (var item in items.Where(item =>
                     (category == "전체" || item.Kind == category) &&
                     (term.Length == 0 || item.Text.Contains(term, StringComparison.OrdinalIgnoreCase))))
        {
            string preview = item.Text.Replace('\r', ' ').Replace('\n', ' ');
            if (preview.Length > 95) preview = preview[..95] + "…";
            var row = new ListBoxItem { Tag = item, Content = $"[{item.Kind}] {preview}\n{item.SavedAt.ToLocalTime():yyyy-MM-dd HH:mm}",
                Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 4) };
            results.Items.Add(row);
            if (item.Id == selected) results.SelectedItem = row;
        }
        if (results.SelectedItem is null) contents.Text = "";
    }

    private void CopySelected()
    {
        if ((results.SelectedItem as ListBoxItem)?.Tag is not ShelfEntry item)
        { status.Text = "다시 복사할 항목을 선택해 주세요."; return; }
        try { Clipboard.SetText(item.Text); status.Text = "선택한 내용을 복사했어요."; }
        catch (Exception ex) { status.Text = "복사하지 못했어요: " + ex.Message; }
    }

    private async Task DeleteSelectedAsync()
    {
        if ((results.SelectedItem as ListBoxItem)?.Tag is not ShelfEntry item)
        { status.Text = "삭제할 항목을 선택해 주세요."; return; }
        if (Appearance.ProductDialog.Show(this, "선택한 보관 내용을 삭제할까요? 삭제 후 되돌릴 수 없습니다.",
                "클립보드 서랍", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        if (!await store.DeleteAsync(item.Id)) throw new InvalidOperationException("항목을 찾지 못했어요. 목록을 다시 불러와 주세요.");
        items = await store.ListAsync();
        Render();
        status.Text = "삭제했어요.";
    }
}
