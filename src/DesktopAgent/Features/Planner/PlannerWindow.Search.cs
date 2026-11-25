using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DesktopAgent.Appearance;
using DesktopAgent.Common.Events;

namespace DesktopAgent.Features.Planner;

// 계획 창 검색 (docs/features/menu-redesign.md 7-4c; replaces the 통합 검색 window). The search button (or Ctrl+F)
// opens a 240px box in the tool row; results drop below it and open the item in its own tab.
internal sealed partial class PlannerWindow
{
    private const int VisibleResultRows = 8;
    private readonly Grid searchHost = new() { Width = 240, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center, RenderTransform = new TranslateTransform() };
    private readonly TextBox searchBox = new();
    private readonly TextBlock searchHint = new() { Text = "일정·할 일 검색", FontSize = 13, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(30, 0, 0, 0) };
    private readonly Popup resultsPopup = new() { AllowsTransparency = true, StaysOpen = true, Placement = PlacementMode.Bottom, VerticalOffset = 4 };
    private readonly StackPanel resultRows = new();
    private readonly ScrollViewer resultScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = VisibleResultRows * 34, Focusable = false };
    private readonly Border resultsBox = new() { Width = 360, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(4) };
    private Button searchButton = null!;
    private IReadOnlyList<WorkItem> searchItems = Array.Empty<WorkItem>();
    private IReadOnlyList<PlannerSearchHit> hits = Array.Empty<PlannerSearchHit>();
    private readonly List<Border> hitRows = new();
    private int highlighted = -1;
    private bool searchLoading;

    private UIElement BuildSearch(Button button)
    {
        searchButton = button;
        searchButton.Click += (_, _) => ExpandSearch();
        searchBox.SetResourceReference(StyleProperty, "Ui.Input");
        searchBox.Padding = new Thickness(12, 0, 4, 0);
        AutomationProperties.SetName(searchBox, "일정·할 일 검색");
        searchHint.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        var glass = new LucideIcon { Kind = "search", Size = 14, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(11, 0, 0, 0) };
        glass.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.muted");
        searchHost.Children.Add(searchBox); searchHost.Children.Add(glass); searchHost.Children.Add(searchHint);

        searchBox.TextChanged += (_, _) => { searchHint.Visibility = searchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; RenderHits(); };
        searchBox.GotKeyboardFocus += (_, _) => { if (searchBox.Text.Trim().Length > 0 && !resultsPopup.IsOpen) RenderHits(); };
        searchBox.PreviewKeyDown += SearchKeyDown;

        resultsBox.SetResourceReference(Border.BackgroundProperty, "Theme.solid");
        resultScroll.Content = resultRows;
        resultsBox.Child = resultScroll;
        AutomationProperties.SetName(resultScroll, "검색 결과");
        resultsPopup.Child = resultsBox;
        resultsPopup.PlacementTarget = searchHost;
        resultsPopup.Opened += (_, _) =>
        {
            resultsBox.BorderBrush = SystemParameters.HighContrast ? AppTheme.Brush("edge")
                : new LinearGradientBrush(AppTheme.Brush("accent").Color, AppTheme.Brush("accent-2").Color, new Point(0, 0), new Point(1, 1));
            // Right edges line up (the box sits next to 추가 at the window's right).
            resultsPopup.HorizontalOffset = searchHost.ActualWidth - resultsBox.Width;
        };

        // Ctrl+F opens the box from anywhere in the window; a click outside the box closes only the results.
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; ExpandSearch(); }
        };
        PreviewMouseDown += (_, e) => { if (resultsPopup.IsOpen && e.OriginalSource is DependencyObject d && !IsWithin(d, searchHost)) CloseResults(); };
        Deactivated += (_, _) => CloseResults();
        LocationChanged += (_, _) => CloseResults();
        SizeChanged += (_, _) => CloseResults();
        StateChanged += (_, _) => CloseResults();
        Activated += async (_, _) => { if (searchHost.Visibility == Visibility.Visible) await LoadSearchItemsAsync(); };
        Closed += (_, _) => resultsPopup.IsOpen = false;
        return searchHost;
    }

    /// <summary>Opens the search box (or focuses it) with the M2 side motion; <paramref name="term"/> fills it.</summary>
    internal async void ExpandSearch(string? term = null)
    {
        bool opening = searchHost.Visibility != Visibility.Visible;
        if (opening)
        {
            searchButton.Visibility = Visibility.Collapsed;
            searchHost.Visibility = Visibility.Visible;
            Slide(searchHost, show: true, done: null);
        }
        if (term is not null) { searchBox.Text = term; searchBox.CaretIndex = term.Length; }
        searchBox.Focus(); Keyboard.Focus(searchBox);
        if (opening) await LoadSearchItemsAsync();
    }

    private void CollapseSearch()
    {
        CloseResults();
        searchBox.Text = "";
        Slide(searchHost, show: false, done: () =>
        {
            searchHost.Visibility = Visibility.Collapsed;
            searchButton.Visibility = Visibility.Visible;
            searchButton.Focus();
        });
    }

    // M2 'sub': 6px sideways + fade, 160ms on the shared ease; reduced motion shows or hides at once.
    private static void Slide(FrameworkElement element, bool show, Action? done)
    {
        var shift = (TranslateTransform)element.RenderTransform;
        if (AppTheme.ReducedMotion)
        {
            element.BeginAnimation(OpacityProperty, null); shift.BeginAnimation(TranslateTransform.XProperty, null);
            element.Opacity = 1; shift.X = 0; done?.Invoke(); return;
        }
        var spline = show ? MotionTokens.Ease : MotionTokens.EaseClose;
        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(show ? 0 : element.Opacity, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new SplineDoubleKeyFrame(show ? 1 : 0, KeyTime.FromTimeSpan(MotionTokens.Sub), spline));
        var move = new DoubleAnimationUsingKeyFrames();
        move.KeyFrames.Add(new DiscreteDoubleKeyFrame(show ? MotionTokens.SlideSmall : 0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        move.KeyFrames.Add(new SplineDoubleKeyFrame(show ? 0 : MotionTokens.SlideSmall, KeyTime.FromTimeSpan(MotionTokens.Sub), spline));
        if (done is not null) fade.Completed += (_, _) => { element.BeginAnimation(OpacityProperty, null); shift.BeginAnimation(TranslateTransform.XProperty, null); element.Opacity = 1; shift.X = 0; done(); };
        element.BeginAnimation(OpacityProperty, fade);
        shift.BeginAnimation(TranslateTransform.XProperty, move);
    }

    private async Task LoadSearchItemsAsync()
    {
        if (searchLoading) return;
        searchLoading = true;
        try
        {
            searchItems = await ((App)Application.Current).WorkItems.ListAsync();
            if (searchHost.Visibility == Visibility.Visible && searchBox.IsKeyboardFocusWithin) RenderHits();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine("Planner search load failed: " + ex);
            SetStatus(StatusKind.Error, "검색 자료 읽기 실패", "다시 시도", () => _ = LoadSearchItemsAsync());
        }
        finally { searchLoading = false; }
    }

    // ---- Results -----------------------------------------------------------------------------------------

    private void RenderHits()
    {
        resultRows.Children.Clear(); hitRows.Clear(); highlighted = -1;
        string term = searchBox.Text.Trim();
        if (term.Length == 0) { CloseResults(); return; }
        hits = PlannerSearchIndex.Find(term, searchItems);
        if (hits.Count == 0)
        {
            var none = new TextBlock { Text = "맞는 일정·할 일 없음", FontSize = 13, Margin = new Thickness(8, 7, 8, 7) };
            none.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
            resultRows.Children.Add(none);
        }
        for (int i = 0; i < hits.Count; i++) { var row = HitRow(hits[i], i); hitRows.Add(row); resultRows.Children.Add(row); }
        resultScroll.ScrollToTop();
        resultsPopup.IsOpen = true;
        if (hits.Count > 0) Highlight(0);
    }

    // 32px row: kind icon · title · ('원문') · Galmuri Mono date.
    private Border HitRow(PlannerSearchHit hit, int index)
    {
        var item = hit.Item;
        bool isEvent = item.Type == WorkItemType.Event;
        var hover = new Border { CornerRadius = new CornerRadius(8), Opacity = 0, IsHitTestVisible = false };
        hover.SetResourceReference(Border.BackgroundProperty, "Theme.hover");
        var content = new DockPanel { Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var icon = new LucideIcon { Kind = isEvent ? "calendar" : "list-todo", Size = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        icon.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.muted");
        DockPanel.SetDock(icon, Dock.Left); content.Children.Add(icon);
        string date = PlannerSearchIndex.CalendarDate(item)?.ToString("MM.dd", CultureInfo.InvariantCulture) ?? "";
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        if (hit.SourceOnly) right.Children.Add(Mono("원문", muted: true, new Thickness(0, 0, date.Length > 0 ? 8 : 0, 0)));
        if (date.Length > 0) right.Children.Add(Mono(date, muted: false, new Thickness(0)));
        DockPanel.SetDock(right, Dock.Right); content.Children.Add(right);
        content.Children.Add(new TextBlock { Text = item.Title.ReplaceLineEndings(" "), FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

        var row = new Border { Height = 32, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent,
            Background = Brushes.Transparent, Margin = new Thickness(0, 0, 0, 2), Cursor = Cursors.Hand, Child = new Grid { Children = { hover, content } }, ToolTip = item.Title };
        AutomationProperties.SetName(row, (isEvent ? "일정 " : "할 일 ") + item.Title + (date.Length > 0 ? " " + date : ""));
        void Hover(bool on)
        {
            if (AppTheme.ReducedMotion) { hover.BeginAnimation(OpacityProperty, null); hover.Opacity = on ? 1 : 0; }
            else hover.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, MotionTokens.Hover));
        }
        row.MouseEnter += (_, _) => Hover(true);
        row.MouseLeave += (_, _) => Hover(false);
        row.MouseLeftButtonUp += async (_, e) => { e.Handled = true; await OpenHitAsync(hit); };
        return row;

        static TextBlock Mono(string text, bool muted, Thickness margin)
        {
            var block = new TextBlock { Text = text, FontSize = 12, FontFamily = AppTheme.PixelMonoFont, Tag = "ThemeTitle", VerticalAlignment = VerticalAlignment.Center, Margin = margin };
            if (muted) block.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
            return block;
        }
    }

    // Keyboard row: the menu's selected look (selected fill + accent 1px).
    private void Highlight(int index)
    {
        if (highlighted >= 0 && highlighted < hitRows.Count) { hitRows[highlighted].Background = Brushes.Transparent; hitRows[highlighted].BorderBrush = Brushes.Transparent; }
        highlighted = index;
        if (index < 0 || index >= hitRows.Count) return;
        hitRows[index].SetResourceReference(Border.BackgroundProperty, "Theme.selected");
        hitRows[index].SetResourceReference(Border.BorderBrushProperty, "Theme.accent");
        hitRows[index].BringIntoView();
    }

    private void CloseResults() { resultsPopup.IsOpen = false; highlighted = -1; }

    private async void SearchKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down or Key.Up:
                e.Handled = true;
                if (!resultsPopup.IsOpen) { RenderHits(); return; }
                if (hitRows.Count == 0) return;
                Highlight(Math.Clamp(highlighted + (e.Key == Key.Down ? 1 : -1), 0, hitRows.Count - 1));
                return;
            case Key.Enter:
                e.Handled = true;
                if (resultsPopup.IsOpen && highlighted >= 0 && highlighted < hits.Count) await OpenHitAsync(hits[highlighted]);
                return;
            case Key.Escape:
                // Esc: results first, then the box (the term is cleared).
                e.Handled = true;
                if (resultsPopup.IsOpen) CloseResults(); else CollapseSearch();
                return;
        }
    }

    // ---- Opening -----------------------------------------------------------------------------------------

    // A to-do opens in the 할 일 tab (its 보관함 / 휴지통 tab when it is there) with its panel; an event opens on its day
    // in the 캘린더 tab with its editor. Unsaved editor values ask first, the same as switching tabs.
    private async Task OpenHitAsync(PlannerSearchHit hit, DateOnly? day = null)
    {
        CloseResults();
        var item = hit.Item;
        if (item.Type == WorkItemType.Todo)
        {
            if (Select(PlannerTab.Todo)) todo.SelectById(item.Id);
            return;
        }
        if ((day ?? PlannerSearchIndex.CalendarDate(item)) is DateOnly date)
        {
            if (Select(PlannerTab.Calendar)) await calendar.OpenEventAsync(item.Id, date);
        }
        else Select(PlannerTab.Calendar);
    }

    /// <summary>
    /// '계획에서 보기' from a reminder (7-7a): the same opening as a search result (to-do tab / calendar day + editor).
    /// <paramref name="day"/> is the occurrence day for repeating events.
    /// </summary>
    internal static async Task OpenItemAsync(Guid id, DateOnly? day)
    {
        WorkItem? item;
        try { item = await ((App)Application.Current).WorkItems.GetAsync(id); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine("Planner open item failed: " + ex); item = null; }
        var window = current ?? Open(item?.Type == WorkItemType.Event ? PlannerTab.Calendar : PlannerTab.Todo);
        if (window is null) return;
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Show(); window.Activate();
        if (item is null) { window.SetStatus(StatusKind.Warning, "항목 없음 · 지워졌거나 바뀜"); return; }
        await window.OpenHitAsync(new PlannerSearchHit(item, false), day);
    }

    private static bool IsWithin(DependencyObject? node, DependencyObject target)
    {
        for (; node is not null; node = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node == target) return true;
        return false;
    }
}
