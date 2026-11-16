using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DesktopAgent.Appearance;

namespace DesktopAgent.Features.ClipboardShelf;

/// <summary>
/// 펫 창고 '글' tab (docs/features/menu-redesign.md 7-4a; the former 클립보드 서랍 window). Storage format, kinds and
/// the 10,000-character limit stay in <see cref="ClipboardShelfStore"/>; this is the screen only.
/// The host window places <see cref="Tools"/>, <see cref="Primary"/>, the detail panel and the status line.
/// </summary>
internal sealed class ClipboardShelfView : Grid
{
    private static readonly ClipboardShelfStore sharedStore = new();
    private static readonly List<WeakReference<ClipboardShelfView>> views = new();
    private static readonly string[] Kinds = ["전체", "링크", "명령어", "코드", "텍스트"];
    private readonly ClipboardShelfStore store = sharedStore;
    private IReadOnlyList<ShelfEntry> items = Array.Empty<ShelfEntry>();
    private readonly TextBox search = new() { Width = 240 };
    private readonly TextBlock searchHint = new() { Text = "보관한 글 검색", FontSize = 13, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(30, 0, 0, 0) };
    private readonly RadioButton[] kindTabs = new RadioButton[Kinds.Length];
    private readonly StackPanel rows = new() { Margin = new Thickness(12, 8, 12, 8) };
    private readonly ScrollViewer scroller = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    private readonly EmptyState empty = new() { Icon = "inbox", Visibility = Visibility.Collapsed };
    private readonly Dictionary<Guid, Border> rowById = new();
    private string kind = "전체";
    private Guid? selectedId;
    private bool busy, loaded;
    private (StatusKind? Kind, string? Text, string? ActionText, Action? Action) status;

    /// <summary>Search box and kind tabs (middle of the tool row).</summary>
    public UIElement Tools { get; }
    /// <summary>복사한 내용 보관 (right end of the tool row).</summary>
    public Button Primary { get; }
    public Action<UIElement?>? DetailRequested { get; set; }
    public Action<StatusKind?, string?, string?, Action?>? StatusChanged { get; set; }
    public Action<string?>? NoteChanged { get; set; }
    /// <summary>Owner for confirmation dialogs.</summary>
    public Func<Window?>? Owner { get; set; }

    public ClipboardShelfView()
    {
        lock (views) views.Add(new(this));

        // Tool row: search (240px, search icon 14px) · 전체 | 링크 | 명령어 | 코드 | 텍스트
        search.SetResourceReference(StyleProperty, "Ui.Input");
        search.Padding = new Thickness(12, 0, 4, 0);
        AutomationProperties.SetName(search, "보관한 글 검색");
        search.TextChanged += (_, _) => { searchHint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Render(); };
        searchHint.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        var glass = new LucideIcon { Kind = "search", Size = 14, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(11, 0, 0, 0) };
        glass.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.muted");
        var searchBox = new Grid { Children = { search, glass, searchHint }, VerticalAlignment = VerticalAlignment.Center };
        var group = new StackPanel { Orientation = Orientation.Horizontal };
        var tabs = new Border { Child = group, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        tabs.SetResourceReference(StyleProperty, "Ui.TabGroup");
        for (int i = 0; i < Kinds.Length; i++)
        {
            string value = Kinds[i];
            var tab = new RadioButton { Content = value, GroupName = "shelf-kind-" + GetHashCode(), IsChecked = i == 0 };
            tab.SetResourceReference(StyleProperty, "Ui.Tab");
            tab.Checked += (_, _) => { kind = value; Render(); };
            kindTabs[i] = tab; group.Children.Add(tab);
        }
        Tools = new StackPanel { Orientation = Orientation.Horizontal, Children = { searchBox, tabs } };

        Primary = new Button { Content = "복사한 내용 보관" };
        Primary.SetResourceReference(StyleProperty, "Ui.Button.Primary");
        UiPart.SetIcon(Primary, "clipboard-paste");
        AutomationProperties.SetName(Primary, "복사한 내용 보관");
        Primary.Click += async (_, _) => await RunAsync(SaveClipboardAsync);

        scroller.Content = rows;
        AutomationProperties.SetName(scroller, "보관한 글 목록");
        Children.Add(scroller);
        Children.Add(empty);
        // First read when the window is built (also while the 파일 tab is showing; the file is small).
        Loaded += async (_, _) => { if (!loaded) await OnShownAsync(); };
    }

    // ---- Host hooks --------------------------------------------------------------------------------------

    /// <summary>The tab became visible or the window came forward: read the list again (keeps the selection).</summary>
    public async Task OnShownAsync() { if (!busy) await RunAsync(LoadAsync); }

    /// <summary>Shows this tab's last status, note and detail again after switching back to it.</summary>
    public void Replay()
    {
        StatusChanged?.Invoke(status.Kind, status.Text, status.ActionText, status.Action);
        UpdateNote();
        ShowDetail();
    }

    /// <summary>Esc: clears the selection first; false when there was nothing to clear.</summary>
    public bool HandleEscape()
    {
        if (selectedId is null) return false;
        Select(null);
        return true;
    }

    /// <summary>
    /// The drop window's '펫 창고에 글로 보관' (text, or an image's text). Same store and rules as the button;
    /// an open 글 tab shows the result. Returns false when the same text was already kept.
    /// </summary>
    internal static async Task<bool> SaveDroppedTextAsync(string text)
    {
        var (entry, added) = await sharedStore.AddAsync(text);
        foreach (var view in LiveViews())
        {
            try { await view.ReloadAsync(entry.Id); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine("Shelf reload failed: " + ex); continue; }
            view.SetStatus(added ? StatusKind.Success : StatusKind.Info, added ? "보관됨" : "이미 보관한 내용");
        }
        return added;
    }

    private static ClipboardShelfView[] LiveViews()
    {
        lock (views)
        {
            views.RemoveAll(w => !w.TryGetTarget(out _));
            return views.Select(w => w.TryGetTarget(out var v) ? v : null).OfType<ClipboardShelfView>().Where(v => v.loaded).ToArray();
        }
    }

    // ---- Actions -----------------------------------------------------------------------------------------

    private async Task RunAsync(Func<Task> action)
    {
        if (busy) return;
        busy = true; Primary.IsEnabled = false;
        try { await action(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { SetStatus(StatusKind.Error, ex.Message); }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine("Shelf action failed: " + ex);
            SetStatus(StatusKind.Error, "글 저장 실패 · 잠시 후 다시");
        }
        finally { busy = false; Primary.IsEnabled = true; }
    }

    private async Task LoadAsync()
    {
        try { await ReloadAsync(selectedId); loaded = true; }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine("Shelf read failed: " + ex);
            SetStatus(StatusKind.Error, "글 목록 읽기 실패", "다시 시도", () => _ = RunAsync(LoadAsync));
            return;
        }
        if (status.Text == "글 목록 읽기 실패") SetStatus(null, null);
    }

    private async Task ReloadAsync(Guid? select)
    {
        items = await store.ListAsync();
        selectedId = select is Guid id && items.Any(x => x.Id == id) ? id : null;
        Render();
        UpdateNote();
    }

    private async Task SaveClipboardAsync()
    {
        string text;
        try { text = Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException)
        { SetStatus(StatusKind.Error, "클립보드 읽기 실패 · 잠시 후 다시"); return; }
        if (string.IsNullOrWhiteSpace(text)) { SetStatus(StatusKind.Warning, "복사한 글 없음"); return; }
        var (entry, added) = await store.AddAsync(text);
        // The new (or already kept) item is shown even when the search or kind would hide it.
        ClearFilters();
        await ReloadAsync(entry.Id);
        loaded = true;
        SetStatus(added ? StatusKind.Success : StatusKind.Info, added ? "보관됨" : "이미 보관한 내용");
        ScrollToSelected();
    }

    private void Copy(ShelfEntry item)
    {
        try { Clipboard.SetText(item.Text); SetStatus(StatusKind.Success, "복사됨"); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException)
        { SetStatus(StatusKind.Error, "복사 실패 · 잠시 후 다시"); }
    }

    private async Task DeleteAsync(ShelfEntry item)
    {
        if (ProductDialog.Show(Owner?.Invoke(), "선택한 글 삭제\n되돌릴 수 없음", "글 삭제",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No, danger: true) != MessageBoxResult.Yes) return;
        bool removed = await store.DeleteAsync(item.Id);
        await ReloadAsync(null);
        SetStatus(removed ? StatusKind.Success : StatusKind.Warning, removed ? "삭제됨" : "이미 없는 글 · 목록 다시 읽음");
    }

    private void OpenLink(ShelfEntry item)
    {
        if (LinkOf(item) is not Uri uri) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        { SetStatus(StatusKind.Error, "링크 열기 실패"); }
    }

    // Only a whole http(s) address opens (the store's 링크 rule); anything else is copied instead.
    private static Uri? LinkOf(ShelfEntry item)
    {
        if (item.Kind != "링크") return null;
        string text = item.Text.Trim();
        if (!text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 ? uri : null;
    }

    private void ClearFilters()
    {
        if (search.Text.Length > 0) search.Text = "";
        if (kind != "전체") kindTabs[0].IsChecked = true;
    }

    private void SetStatus(StatusKind? statusKind, string? text, string? actionText = null, Action? action = null)
    {
        status = (statusKind, text, actionText, action);
        StatusChanged?.Invoke(statusKind, text, actionText, action);
    }

    private void UpdateNote() => NoteChanged?.Invoke($"글 {items.Count.ToString("N0", CultureInfo.InvariantCulture)} · 한 항목 10,000자까지");

    // ---- List ----------------------------------------------------------------------------------------------

    private IEnumerable<ShelfEntry> Visible()
    {
        string term = search.Text.Trim();
        return items.Where(item => (kind == "전체" || item.Kind == kind) &&
            (term.Length == 0 || item.Text.Contains(term, StringComparison.OrdinalIgnoreCase)));
    }

    private void Render()
    {
        rows.Children.Clear(); rowById.Clear();
        var visible = Visible().ToArray();
        foreach (var item in visible) { var row = Row(item); rowById[item.Id] = row; rows.Children.Add(row); }
        if (selectedId is Guid id && !rowById.ContainsKey(id)) selectedId = null;
        bool filtered = search.Text.Trim().Length > 0 || kind != "전체";
        empty.Title = items.Count == 0 ? "보관한 글 없음" : "맞는 글 없음";
        empty.Text = items.Count == 0 ? "글을 복사한 뒤 '복사한 내용 보관'" : filtered ? "검색어·종류 바꾸기" : null;
        empty.Icon = items.Count == 0 ? "inbox" : "search";
        empty.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        PaintSelection();
        ShowDetail();
    }

    private static string IconOf(string kind) => kind switch { "링크" => "link", "명령어" => "terminal", "코드" => "code", _ => "text-align-start" };
    private static bool Mono(string kind) => kind is "명령어" or "코드";
    private static string FirstLine(string text)
    {
        string trimmed = text.TrimStart();
        int end = trimmed.IndexOfAny(['\r', '\n']);
        return end < 0 ? trimmed : trimmed[..end] + " …";
    }
    private static string Stamp(ShelfEntry item) => item.SavedAt.ToLocalTime().ToString("MM.dd HH:mm", CultureInfo.InvariantCulture);

    // 36px row: kind icon (16, muted) · first line (13; 명령어·코드 Galmuri Mono 12) · Galmuri Mono date.
    private Border Row(ShelfEntry item)
    {
        var hover = new Border { CornerRadius = new CornerRadius(8), Opacity = 0, IsHitTestVisible = false };
        hover.SetResourceReference(Border.BackgroundProperty, "Theme.hover");
        var content = new DockPanel { Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        var icon = new LucideIcon { Kind = IconOf(item.Kind), Size = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), ToolTip = item.Kind };
        icon.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.muted");
        DockPanel.SetDock(icon, Dock.Left); content.Children.Add(icon);
        var date = new TextBlock { Text = Stamp(item), FontSize = 12, FontFamily = AppTheme.PixelMonoFont, Tag = "ThemeTitle", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        date.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        DockPanel.SetDock(date, Dock.Right); content.Children.Add(date);
        var text = new TextBlock { Text = FirstLine(item.Text), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (Mono(item.Kind)) { text.FontFamily = AppTheme.PixelMonoFont; text.FontSize = 12; text.Tag = "ThemeTitle"; }
        else text.FontSize = 13;
        content.Children.Add(text);

        var row = new Border { Height = 36, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent,
            Background = Brushes.Transparent, Margin = new Thickness(0, 0, 0, 2), Focusable = true, FocusVisualStyle = null,
            Child = new Grid { Children = { hover, content } }, Tag = item };
        AutomationProperties.SetName(row, item.Kind + ": " + FirstLine(item.Text));
        void Hover(bool on)
        {
            if (AppTheme.ReducedMotion) { hover.BeginAnimation(OpacityProperty, null); hover.Opacity = on ? 1 : 0; return; }
            hover.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, MotionTokens.Hover));
        }
        row.MouseEnter += (_, _) => Hover(true);
        row.MouseLeave += (_, _) => Hover(false);
        row.MouseLeftButtonUp += (_, e) => { e.Handled = true; Select(item.Id); row.Focus(); };
        row.GotKeyboardFocus += (_, _) => { if (selectedId != item.Id) Select(item.Id); };
        row.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Down or Key.Up)
            {
                e.Handled = true;
                int index = rows.Children.IndexOf(row) + (e.Key == Key.Down ? 1 : -1);
                if (index >= 0 && index < rows.Children.Count) ((UIElement)rows.Children[index]).Focus();
            }
            else if (e.Key == Key.Enter) { e.Handled = true; Copy(item); }
        };
        return row;
    }

    private void Select(Guid? id)
    {
        selectedId = id;
        PaintSelection();
        ShowDetail();
    }

    // Selected row: --selected fill + 1px accent border (rule 2-1).
    private void PaintSelection()
    {
        foreach (var (id, row) in rowById)
        {
            bool on = id == selectedId;
            if (on) { row.SetResourceReference(Border.BackgroundProperty, "Theme.selected"); row.SetResourceReference(Border.BorderBrushProperty, "Theme.accent"); }
            else { row.Background = Brushes.Transparent; row.BorderBrush = Brushes.Transparent; }
        }
    }

    private void ScrollToSelected()
    {
        if (selectedId is Guid id && rowById.TryGetValue(id, out var row)) row.BringIntoView();
    }

    // ---- Detail (300px) --------------------------------------------------------------------------------

    private void ShowDetail()
    {
        var item = selectedId is Guid id ? items.FirstOrDefault(x => x.Id == id) : null;
        DetailRequested?.Invoke(item is null ? null : Detail(item));
    }

    private FrameworkElement Detail(ShelfEntry item)
    {
        var panel = new DockPanel { Margin = new Thickness(16, 14, 16, 14) };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var icon = new LucideIcon { Kind = IconOf(item.Kind), Size = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        icon.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.accent-text");
        DockPanel.SetDock(icon, Dock.Left); head.Children.Add(icon);
        var meta = new TextBlock { Text = $"{item.Text.Length.ToString("N0", CultureInfo.InvariantCulture)}자 · {Stamp(item)}", FontSize = 12,
            FontFamily = AppTheme.PixelMonoFont, Tag = "ThemeTitle", VerticalAlignment = VerticalAlignment.Center };
        meta.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        DockPanel.SetDock(meta, Dock.Right); head.Children.Add(meta);
        head.Children.Add(new TextBlock { Text = item.Kind, FontSize = 15, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(head, Dock.Top); panel.Children.Add(head);

        var actions = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = false };
        var copy = new Button { Content = "다시 복사" };
        copy.SetResourceReference(StyleProperty, "Ui.Button.Primary");
        UiPart.SetIcon(copy, "copy");
        copy.Click += (_, _) => Copy(item);
        DockPanel.SetDock(copy, Dock.Left); actions.Children.Add(copy);
        if (LinkOf(item) is not null)
        {
            var open = new Button { Content = "링크 열기", Margin = new Thickness(6, 0, 0, 0) };
            open.SetResourceReference(StyleProperty, "Ui.Button");
            UiPart.SetIcon(open, "external-link");
            open.Click += (_, _) => OpenLink(item);
            DockPanel.SetDock(open, Dock.Left); actions.Children.Add(open);
        }
        var delete = new Button { Content = "삭제" };
        delete.SetResourceReference(StyleProperty, "Ui.Button.Danger");
        delete.Click += async (_, _) => await RunAsync(() => DeleteAsync(item));
        DockPanel.SetDock(delete, Dock.Right); actions.Children.Add(delete);
        DockPanel.SetDock(actions, Dock.Bottom); panel.Children.Add(actions);

        var body = new TextBox { Text = item.Text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(6, 4, 6, 4) };
        body.SetResourceReference(StyleProperty, "Ui.TextArea");
        body.Height = double.NaN; body.VerticalAlignment = VerticalAlignment.Stretch;
        if (Mono(item.Kind)) { body.FontFamily = AppTheme.PixelMonoFont; body.FontSize = 12; }
        AutomationProperties.SetName(body, "보관한 글 전체");
        panel.Children.Add(body);
        return panel;
    }
}
