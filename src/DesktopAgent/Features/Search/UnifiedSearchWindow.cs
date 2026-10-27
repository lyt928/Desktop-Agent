using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Navigation;
using DesktopAgent.Features.Calendar;
using DesktopAgent.Features.Campus;
using DesktopAgent.Features.ClipboardShelf;

namespace DesktopAgent.Features.Search;

internal sealed class UnifiedSearchWindow : Appearance.ProductWindow
{
    private static UnifiedSearchWindow? current;
    private readonly IWorkItemProvider provider;
    private readonly ClipboardShelfStore shelf = new();
    private readonly TextBox query = new() { Margin = new Thickness(0, 0, 0, 10) };
    private readonly ListBox results = new() { MinHeight = 170 };
    private readonly TextBlock details = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button open = new() { Content = "항목 열기", Padding = new Thickness(11, 7, 11, 7), Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button source = new() { Content = "원본 공지 보기", Padding = new Thickness(11, 7, 11, 7), Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button copy = new() { Content = "내용 복사", Padding = new Thickness(11, 7, 11, 7) };
    private IReadOnlyList<WorkItem> workItems = Array.Empty<WorkItem>();
    private IReadOnlyList<ShelfEntry> shelfEntries = Array.Empty<ShelfEntry>();
    private bool loading;

    private UnifiedSearchWindow()
    {
        provider = ((App)Application.Current).WorkItems;
        Title = "통합 검색";
        Width = 660; Height = 630; MinWidth = 440; MinHeight = 420;
        ShowInTaskbar = true; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResize;

        var root = new DockPanel { Margin = new Thickness(18) };
        Content = root;
        var heading = new StackPanel();
        DockPanel.SetDock(heading, Dock.Top); root.Children.Add(heading);
        heading.Children.Add(new TextBlock { Text = "일정 · 할 일 · 클립보드 서랍", FontSize = 20,
            FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 9) });
        query.ToolTip = "찾을 단어 입력";
        query.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "통합 검색어");
        query.TextChanged += (_, _) => Render();
        heading.Children.Add(query);

        var bottom = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);
        bottom.Children.Add(new TextBlock { Text = "선택한 항목", FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 5) });
        var detailScroll = new ScrollViewer { Height = 100, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = details };
        bottom.Children.Add(detailScroll);
        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        actions.Children.Add(open); actions.Children.Add(source); actions.Children.Add(copy);
        bottom.Children.Add(actions);
        status.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        bottom.Children.Add(status);

        results.SelectionChanged += (_, _) => ShowSelection();
        root.Children.Add(results);
        open.Click += async (_, _) => await OpenSelectedAsync();
        source.Click += async (_, _) =>
        {
            if (Selected?.WorkItem is WorkItem item) await AnnouncementWindow.OpenSourceForTodoAsync(item.Id);
        };
        copy.Click += (_, _) =>
        {
            if (Selected?.ShelfEntry is not ShelfEntry entry) return;
            try { Clipboard.SetText(entry.Text); status.Text = "내용을 복사했어요."; }
            catch { status.Text = "복사하지 못했어요."; }
        };
        Loaded += async (_, _) => { await LoadAsync(); query.Focus(); };
        Activated += async (_, _) => { if (IsLoaded && !loading) await LoadAsync(); };
        Closed += (_, _) => { if (ReferenceEquals(current, this)) current = null; };
        ShowSelection();
    }

    internal static void Open()
    {
        if (current is null) { current = new UnifiedSearchWindow(); current.Show(); }
        else
        {
            if (current.WindowState == WindowState.Minimized) current.WindowState = WindowState.Normal;
            current.Show(); current.Activate(); current.query.Focus();
        }
    }

    private SearchHit? Selected => (results.SelectedItem as ListBoxItem)?.Tag as SearchHit;

    private async Task LoadAsync()
    {
        if (loading) return;
        loading = true;
        try
        {
            workItems = await provider.ListAsync();
            try { shelfEntries = await shelf.ListAsync(); }
            catch
            {
                shelfEntries = Array.Empty<ShelfEntry>();
                Render();
                status.Text = "일정·할 일은 검색할 수 있지만 클립보드 서랍을 읽지 못했어요.";
                return;
            }
            Render();
        }
        catch
        {
            workItems = Array.Empty<WorkItem>();
            shelfEntries = Array.Empty<ShelfEntry>();
            Render();
            status.Text = "검색 자료를 불러오지 못했어요. 창을 다시 열어 주세요.";
        }
        finally { loading = false; }
    }

    private void Render()
    {
        Guid? selectedId = Selected?.WorkItem?.Id ?? Selected?.ShelfEntry?.Id;
        results.Items.Clear();
        if (string.IsNullOrWhiteSpace(query.Text))
        {
            status.Text = "찾을 단어를 입력해 주세요.";
            ShowSelection();
            return;
        }
        var matches = UnifiedSearchIndex.Find(query.Text, workItems, shelfEntries);
        foreach (var hit in matches)
        {
            var row = new ListBoxItem { Tag = hit,
                Content = $"[{hit.Kind}] {hit.Title}", Padding = new Thickness(9),
                Margin = new Thickness(0, 0, 0, 4) };
            results.Items.Add(row);
            if ((hit.WorkItem?.Id ?? hit.ShelfEntry?.Id) == selectedId) results.SelectedItem = row;
        }
        status.Text = matches.Count == 0 ? "검색 결과가 없어요." : $"{matches.Count}개 결과";
        ShowSelection();
    }

    private void ShowSelection()
    {
        var hit = Selected;
        details.Text = hit is null ? "결과를 선택해 주세요." :
            string.IsNullOrWhiteSpace(hit.Detail) ? hit.Title : hit.Title + "\n\n" + hit.Detail;
        open.IsEnabled = hit?.WorkItem is not null;
        source.Visibility = hit?.HasAnnouncementSource == true ? Visibility.Visible : Visibility.Collapsed;
        copy.Visibility = hit?.ShelfEntry is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task OpenSelectedAsync()
    {
        if (Selected?.WorkItem is not WorkItem item) return;
        if (UnifiedSearchIndex.CalendarDate(item) is DateOnly date)
        {
            FeatureCatalog.Groups.SelectMany(group => group.Entries).First(entry => entry.Id == "Calendar").Open?.Invoke();
            if (Application.Current.Windows.OfType<CalendarWindow>().FirstOrDefault() is { } calendar)
                await calendar.NavigateToAsync(date);
        }
        else if (item.Type == WorkItemType.Todo) PersonalOrganizerWindow.OpenTodos();
    }
}
