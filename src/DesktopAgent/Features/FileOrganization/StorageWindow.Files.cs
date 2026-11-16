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
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using DesktopAgent.Appearance;

namespace DesktopAgent.Features.FileOrganization;

// 펫 창고 파일 tab in WPF (docs/features/menu-redesign.md 7-4b; replaces storage.html/js/css). Inventory layout:
// 48px square cells, 4px apart, on a darker board that is always filled with empty cells; names only in tooltips.
// Every former page command is a WPF action here and calls the same StorageWindow methods as before.
public sealed partial class StorageWindow
{
    private const double Cell = 48, Gap = 4, Pitch = Cell + Gap, BoardInset = 6;
    // The board and its cells are one step darker than the window: the design's values on dark themes; light themes
    // use the theme's own faint tint (black on a light window looked muddy).
    private static readonly Brush DarkBoardFill = Frozen(Color.FromArgb(0x1F, 0, 0, 0));
    private static readonly Brush DarkCellFill = Frozen(Color.FromArgb(0x29, 0, 0, 0));
    private static Brush CellFill => AppTheme.Current.Dark ? DarkCellFill : AppTheme.Brush("hover");
    private void PaintBoard()
    {
        if (AppTheme.Current.Dark) board.Background = DarkBoardFill; else board.SetResourceReference(Border.BackgroundProperty, "Theme.hover");
    }
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico", ".svg" };
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".wav", ".m4a", ".aac", ".flac", ".ogg", ".wma", ".opus" };
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mov", ".avi", ".mkv", ".wmv", ".webm" };
    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase) { ".doc", ".docx", ".txt", ".md", ".rtf", ".odt", ".hwp", ".hwpx", ".ppt", ".pptx", ".xls", ".xlsx", ".csv" };

    private StoragePhase? statusPhase;
    private (string? Text, Action? Run) statusAction;
    private IReadOnlyList<StorageItem> currentSource = Array.Empty<StorageItem>();
    private readonly StackPanel filesTools = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button formatButton = new(), sortButton = new();
    private readonly StackPanel categoryRows = new();
    private readonly StackPanel crumbs = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock countText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Tag = "ThemeTitle" };
    private readonly ScrollViewer gridScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    private readonly Border board = new() { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent, Padding = new Thickness(BoardInset - 1),
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Focusable = true, FocusVisualStyle = null };
    private readonly Canvas cells = new() { Background = Brushes.Transparent, ClipToBounds = true };
    private readonly Rectangle marquee = new() { StrokeThickness = 1, Visibility = Visibility.Collapsed, IsHitTestVisible = false, RadiusX = 2, RadiusY = 2 };
    private readonly EmptyState gridEmpty = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Dictionary<int, (Border Chrome, StorageItem Item)> cellViews = new();
    private Dictionary<string, int> childCounts = new(StringComparer.OrdinalIgnoreCase);
    private int columns = 1, rows = 1;
    private bool renderQueued;
    private string? renderedCategoriesKey, renderedDetailKey;
    private string? editingCategory; // category id being renamed, "+" for a new one
    private (Point Start, string[] Base, bool Moved)? marqueeDrag;

    private bool CanMutate => !IsBusy && !HasPreview && session.LoadError is null;
    private static SolidColorBrush Frozen(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }

    // ---- Layout ------------------------------------------------------------------------------------------

    private void BuildFilesTab()
    {
        // Tool row (after the 파일 | 글 tabs): rule · 모든 형식 ▾ · 이름순 ▾ (자료 추가 is the frame's primary button).
        var rule = new Border { Width = 1, Height = 20, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        rule.SetResourceReference(Border.BackgroundProperty, "Theme.rule");
        filesTools.Children.Add(rule);
        foreach (var button in new[] { formatButton, sortButton })
        {
            button.SetResourceReference(StyleProperty, "Ui.Button");
            button.Height = 28; button.FontSize = 12; button.Padding = new Thickness(10, 0, 10, 0); button.Margin = new Thickness(0, 0, 6, 0);
            filesTools.Children.Add(button);
        }
        formatButton.Click += (_, _) => OpenMenu(formatButton, ChoiceMenu(formatFilter.Items.Cast<string>(), Format, FormatLabel, value => { attentionOnly = false; formatFilter.SelectedItem = value; }));
        sortButton.Click += (_, _) => OpenMenu(sortButton, ChoiceMenu(sortFilter.Items.Cast<string>(), sortFilter.SelectedItem as string, x => x, value => sortFilter.SelectedItem = value));
        AutomationProperties.SetName(formatButton, "파일 형식");
        AutomationProperties.SetName(sortButton, "정렬");

        // Left: categories (190px).
        var left = new Border { Width = 190, BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(12) };
        left.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
        var leftPanel = new StackPanel();
        var head = new TextBlock { Text = "분류", FontSize = 12, FontWeight = FontWeights.Bold, Margin = new Thickness(10, 2, 10, 6) };
        head.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        leftPanel.Children.Add(head);
        leftPanel.Children.Add(categoryRows);
        left.Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = leftPanel, Focusable = false };
        AutomationProperties.SetName(categoryRows, "분류 목록");

        // Center: location · count · hint, then the inventory board.
        var center = new DockPanel { Margin = new Thickness(16, 12, 16, 12) };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var hint = new TextBlock { Text = "이름은 마우스를 올리면", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        DockPanel.SetDock(hint, Dock.Right); header.Children.Add(hint);
        countText.FontFamily = AppTheme.PixelMonoFont;
        countText.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        header.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { crumbs, countText } });
        DockPanel.SetDock(header, Dock.Top); center.Children.Add(header);

        PaintBoard();
        AppTheme.Changed += OnFilesThemeChanged;
        Closed += (_, _) => AppTheme.Changed -= OnFilesThemeChanged;
        marquee.SetResourceReference(Shape.StrokeProperty, "Theme.accent");
        marquee.SetResourceReference(Shape.FillProperty, "Theme.accent-soft");
        cells.Children.Add(marquee);
        board.Child = cells;
        gridScroll.Content = board;
        AutomationProperties.SetName(board, "자료 칸 · 빈 곳을 끌어 여러 개 선택 · Ctrl+A 전체 선택");
        var gridHost = new Grid { Children = { gridScroll, gridEmpty } };
        center.Children.Add(gridHost);

        var layout = new DockPanel();
        DockPanel.SetDock(left, Dock.Left); layout.Children.Add(left);
        layout.Children.Add(center);
        fileSurface.Children.Add(layout);

        gridScroll.SizeChanged += (_, _) => { LayoutGrid(); RenderCells(); };
        gridScroll.ScrollChanged += (_, e) => { if (e.VerticalChange != 0 || e.ViewportHeightChange != 0) RenderCells(); };
        board.PreviewMouseLeftButtonDown += BoardMouseDown;
        board.MouseMove += BoardMouseMove;
        board.MouseLeftButtonUp += BoardMouseUp;
        board.LostMouseCapture += (_, _) => EndMarquee(commit: false);
        board.PreviewMouseRightButtonDown += BoardRightClick;
        board.KeyDown += BoardKeyDown;
        // Dragging files over the grid: the board edge turns accent; dropping uses the window's import (unchanged).
        gridHost.DragOver += (_, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop) && CanMutate) board.SetResourceReference(Border.BorderBrushProperty, "Theme.accent"); };
        gridHost.DragLeave += (_, e) => { var p = e.GetPosition(gridHost); if (p.X <= 0 || p.Y <= 0 || p.X >= gridHost.ActualWidth || p.Y >= gridHost.ActualHeight) board.BorderBrush = Brushes.Transparent; };
        gridHost.Drop += (_, _) => board.BorderBrush = Brushes.Transparent;
        DragLeave += (_, _) => board.BorderBrush = Brushes.Transparent;
    }

    private void OnFilesThemeChanged() { PaintBoard(); RenderCells(); }

    private static string FormatLabel(string format) => format == "구조" ? "모든 형식" : format;

    private static ContextMenu ChoiceMenu(IEnumerable<string> values, string? current, Func<string, string> label, Action<string> choose)
    {
        var menu = new ContextMenu();
        foreach (var value in values)
        {
            var item = new MenuItem { Header = label(value), IsCheckable = true, IsChecked = value == current };
            item.Click += (_, _) => choose(value);
            menu.Items.Add(item);
        }
        return menu;
    }

    private static void OpenMenu(FrameworkElement target, ContextMenu menu)
    {
        menu.PlacementTarget = target; menu.Placement = PlacementMode.Bottom; menu.IsOpen = true;
    }

    private static StackPanel DropLabel(string text)
    {
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        label.Children.Add(new LucideIcon { Kind = "chevron-down", Size = 14, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return label;
    }

    // ---- Rendering ---------------------------------------------------------------------------------------

    /// <summary>Redraws the tab after state changes (coalesced to one pass per dispatcher turn).</summary>
    private void RenderFiles()
    {
        if (!workspaceReady || renderQueued) return;
        renderQueued = true;
        Dispatcher.InvokeAsync(() => { renderQueued = false; RenderFilesNow(); }, DispatcherPriority.Background);
    }

    private void RenderFilesNow()
    {
        if (!workspaceReady) return;
        formatButton.Content = DropLabel(FormatLabel(Format));
        sortButton.Content = DropLabel(sortFilter.SelectedItem as string ?? "이름순");
        formatButton.IsEnabled = formatFilter.IsEnabled;
        sortButton.IsEnabled = sortFilter.IsEnabled;
        childCounts = currentSource.GroupBy(i => ParentPath(i.Path) ?? "", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        RenderCategories();
        RenderHeader();
        LayoutGrid();
        RenderCells();
        RenderEmpty();
        if (tab != StorageTab.Files) return;
        RenderStatus();
        RenderDetail();
    }

    private void RenderStatus()
    {
        int attention = session.Items.Count(i => !i.Accessible);
        bool shown = !string.IsNullOrEmpty(status.Text) && statusPhase is not StoragePhase.Loaded;
        if (shown)
        {
            var kind = statusPhase switch
            {
                StoragePhase.Failed => StatusKind.Error,
                null => noticeKind,
                StoragePhase.ConnectionRequired or StoragePhase.Partial or StoragePhase.Cancelled => StatusKind.Warning,
                StoragePhase.Registered or StoragePhase.Updated => StatusKind.Success,
                _ => StatusKind.Info
            };
            // A cancel action only while the operation can still be cancelled.
            var action = statusAction.Text == "조회 취소" || statusAction.Text == "취소" ? (operations.CanCancel ? statusAction : default) : statusAction;
            frame.SetStatus(kind, status.Text, action.Text, action.Run);
            frame.SetStatusToolTip(status.ToolTip);
        }
        else if (attention > 0 && pending is null && session.LoadError is null)
        {
            frame.SetStatus(StatusKind.Warning, $"원본 확인 필요 {attention}개", "확인", ShowAttention);
            frame.SetStatusToolTip("원본 위치에서 찾을 수 없는 자료 · [확인]은 그 자료만 보기");
        }
        else { frame.SetStatus(null, null); frame.SetStatusToolTip(null); }
        frame.SetNote("파일 " + session.Items.Count.ToString("N0", CultureInfo.InvariantCulture));
    }

    // '원본 확인 필요 N개 [확인]': shows only those items (across categories and folders) and selects the first.
    private void ShowAttention()
    {
        if (!categoryFilter.IsEnabled) return;
        attentionOnly = true; currentFolder = null;
        Notice("원본 확인 필요 자료만 표시 · 상세에서 새 위치 연결", StatusKind.Info);
        Refresh();
        if (visibleItems.FirstOrDefault() is { } first) SelectItem(first.Path);
        board.Focus();
    }

    private void ExitAttention() { attentionOnly = false; Notice(""); Browse(null); }

    // ---- Categories (left, 190px) ------------------------------------------------------------------------

    private void RenderCategories()
    {
        var categories = session.Categories;
        string key = string.Join("|", categories.Select(c => c.Id + ":" + c.Name)) + "/" + Category + "/" + attentionOnly + "/" + categoryFilter.IsEnabled
            + "/" + CanMutate + "/" + editingCategory + "/" + session.Items.Count + "/" + string.Join(",", categories.Select(c => session.Query(c.Id).Count));
        if (key == renderedCategoriesKey) return;
        renderedCategoriesKey = key;
        categoryRows.Children.Clear();
        categoryRows.Children.Add(CategoryRow(null, "전체", session.Items.Count));
        foreach (var category in categories) categoryRows.Children.Add(CategoryRow(category, category.Name, session.Query(category.Id).Count));
        categoryRows.Children.Add(editingCategory == "+" ? NameEditor(null) : AddCategoryRow());
    }

    private FrameworkElement CategoryRow(StorageCategory? category, string name, int count)
    {
        if (category is not null && editingCategory == category.Id) return NameEditor(category);
        bool selected = !attentionOnly && Category == category?.Id;
        var hover = new Border { CornerRadius = new CornerRadius(8), Opacity = 0, IsHitTestVisible = false };
        hover.SetResourceReference(Border.BackgroundProperty, "Theme.hover");
        var content = new DockPanel { Margin = new Thickness(10, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        var icon = new LucideIcon { Kind = category is null ? "archive" : "tag", Size = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.muted");
        DockPanel.SetDock(icon, Dock.Left); content.Children.Add(icon);
        Button? more = null;
        if (category is not null)
        {
            more = new Button { Width = 24, Height = 24, Padding = new Thickness(0), Visibility = Visibility.Hidden, ToolTip = "분류 관리", Margin = new Thickness(4, 0, 0, 0) };
            more.SetResourceReference(StyleProperty, "Ui.Button.Icon");
            UiPart.SetIcon(more, "ellipsis");
            AutomationProperties.SetName(more, name + " 분류 관리");
            more.Click += (_, e) => { e.Handled = true; OpenMenu(more, CategoryMenu(category)); };
            DockPanel.SetDock(more, Dock.Right); content.Children.Add(more);
        }
        var number = new TextBlock { Text = count.ToString("N0", CultureInfo.InvariantCulture), FontSize = 12, FontFamily = AppTheme.PixelMonoFont, Tag = "ThemeTitle", VerticalAlignment = VerticalAlignment.Center };
        number.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        DockPanel.SetDock(number, Dock.Right); content.Children.Add(number);
        content.Children.Add(new TextBlock { Text = name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = name });

        var row = new Border { Height = 32, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 2),
            Background = Brushes.Transparent, BorderBrush = Brushes.Transparent, Focusable = true, FocusVisualStyle = null, Cursor = Cursors.Hand,
            Child = new Grid { Children = { hover, content } }, IsEnabled = categoryFilter.IsEnabled };
        if (selected) { row.SetResourceReference(Border.BackgroundProperty, "Theme.selected"); row.SetResourceReference(Border.BorderBrushProperty, "Theme.accent"); }
        AutomationProperties.SetName(row, $"{name} · {count}개");
        void Hover(bool on)
        {
            if (AppTheme.ReducedMotion) { hover.BeginAnimation(OpacityProperty, null); hover.Opacity = on ? 1 : 0; }
            else hover.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, MotionTokens.Hover));
            if (more is not null) more.Visibility = on || row.IsKeyboardFocusWithin ? Visibility.Visible : Visibility.Hidden;
        }
        row.MouseEnter += (_, _) => Hover(true);
        row.MouseLeave += (_, _) => Hover(false);
        void Choose()
        {
            if (!categoryFilter.IsEnabled) return;
            attentionOnly = false;
            var target = categoryFilter.Items.Cast<StorageCategory>().FirstOrDefault(c => c.Id == category?.Id) ?? categoryFilter.Items[0];
            if (ReferenceEquals(categoryFilter.SelectedItem, target)) Browse(null); else categoryFilter.SelectedItem = target;
        }
        row.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is DependencyObject d && IsInside(d, more)) return; e.Handled = true; Choose(); };
        row.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space) { e.Handled = true; Choose(); }
            else if (e.Key == Key.F2 && category is not null) { e.Handled = true; StartEditing(category.Id); }
        };
        if (category is not null)
        {
            row.ContextMenu = CategoryMenu(category);
            row.GotKeyboardFocus += (_, _) => { if (more is not null) more.Visibility = Visibility.Visible; };
            row.LostKeyboardFocus += (_, _) => { if (more is not null && !row.IsMouseOver && !row.IsKeyboardFocusWithin) more.Visibility = Visibility.Hidden; };
        }
        return row;
    }

    private ContextMenu CategoryMenu(StorageCategory category)
    {
        var menu = new ContextMenu();
        var rename = new MenuItem { Header = "이름 바꾸기", IsEnabled = CanMutate, Icon = MenuIcon("tag") };
        rename.Click += (_, _) => StartEditing(category.Id);
        var remove = new MenuItem { Header = "분류 제거", IsEnabled = CanMutate, Icon = MenuIcon("trash") };
        remove.Click += async (_, _) =>
        {
            if (Confirm("이 분류의 연결만 제거\n자료와 원본은 그대로", "분류 제거", danger: true))
                await ChangeAsync(() => session.DeleteCategoryAsync(category.Id), "분류 제거됨 · 자료와 원본 그대로");
        };
        menu.Items.Add(rename); menu.Items.Add(remove);
        return menu;
    }

    private FrameworkElement AddCategoryRow()
    {
        var outline = new Rectangle { RadiusX = 8, RadiusY = 8, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 }, IsHitTestVisible = false };
        outline.SetResourceReference(Shape.StrokeProperty, "Theme.edge");
        var label = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        var plus = new LucideIcon { Kind = "plus", Size = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        plus.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.muted");
        var text = new TextBlock { Text = "분류 추가", FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        label.Children.Add(plus); label.Children.Add(text);
        var row = new Border { Height = 32, Margin = new Thickness(0, 6, 0, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand, Focusable = true,
            Child = new Grid { Children = { outline, label } }, IsEnabled = CanMutate };
        AutomationProperties.SetName(row, "분류 추가");
        row.MouseLeftButtonUp += (_, e) => { e.Handled = true; StartEditing("+"); };
        row.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; StartEditing("+"); } };
        return row;
    }

    private void StartEditing(string id)
    {
        if (!CanMutate) return;
        editingCategory = id; renderedCategoriesKey = null; RenderCategories();
    }

    // Inline name box in the row's place: Enter saves, Esc or leaving cancels.
    private FrameworkElement NameEditor(StorageCategory? category)
    {
        var box = new TextBox { Text = category?.Name ?? "", MaxLength = 40, Margin = new Thickness(0, category is null ? 6 : 0, 0, 2) };
        box.SetResourceReference(StyleProperty, "Ui.Input");
        AutomationProperties.SetName(box, category is null ? "새 분류 이름" : "분류 이름");
        bool done = false;
        void Finish() { if (done) return; done = true; editingCategory = null; renderedCategoriesKey = null; RenderCategories(); }
        box.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Finish(); }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                string name = box.Text.Trim();
                done = true; editingCategory = null;
                if (category is null)
                {
                    int before = session.Categories.Count;
                    await ChangeAsync(() => session.CreateCategoryAsync(name), "분류 추가됨");
                    var created = session.Categories.FirstOrDefault(c => c.Name == name);
                    if (session.Categories.Count > before && created is not null)
                        categoryFilter.SelectedItem = categoryFilter.Items.Cast<StorageCategory>().Single(c => c.Id == created.Id);
                }
                else await ChangeAsync(() => session.RenameCategoryAsync(category.Id, name), "분류 이름 바뀜");
                renderedCategoriesKey = null; RenderCategories();
            }
        };
        box.LostKeyboardFocus += (_, _) => Dispatcher.InvokeAsync(Finish, DispatcherPriority.Background);
        box.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return box;
    }

    // ---- Header (location · count) -----------------------------------------------------------------------

    private void RenderHeader()
    {
        crumbs.Children.Clear();
        string root = (categoryFilter.SelectedItem as StorageCategory)?.Name ?? "전체";
        if (pending is not null) { crumbs.Children.Add(Crumb("확인 결과", null)); }
        else if (attentionOnly) { crumbs.Children.Add(Crumb("전체", ExitAttention)); Separator(); crumbs.Children.Add(Crumb("원본 확인 필요", null)); }
        else if (currentFolder is null) crumbs.Children.Add(Crumb(root, null));
        else
        {
            // 전체 › folder › … : each registered ancestor folder is a step back.
            var chain = new List<string>();
            for (string? path = currentFolder; path is not null && currentSource.Any(i => i.IsDirectory && StorageSession.Same(i.Path, path)); path = ParentPath(path))
                chain.Insert(0, path);
            if (chain.Count == 0) chain.Add(currentFolder);
            crumbs.Children.Add(Crumb(root, () => Browse(null)));
            for (int i = 0; i < chain.Count; i++)
            {
                string target = chain[i];
                Separator();
                crumbs.Children.Add(Crumb(System.IO.Path.GetFileName(target.TrimEnd('\\')), i == chain.Count - 1 ? null : () => Browse(target)));
            }
        }
        countText.Text = $"{visibleItems.Count.ToString("N0", CultureInfo.InvariantCulture)} / {(columns * rows).ToString("N0", CultureInfo.InvariantCulture)}";
        countText.ToolTip = "보이는 자료 / 칸";

        void Separator()
        {
            var mark = new TextBlock { Text = "›", FontSize = 13, Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            mark.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
            crumbs.Children.Add(mark);
        }
    }

    private FrameworkElement Crumb(string text, Action? go)
    {
        if (go is null) return new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = text };
        var button = new Button { Content = text, Height = 24, FontSize = 13, Padding = new Thickness(4, 0, 4, 0), ToolTip = text + "(으)로" };
        button.SetResourceReference(StyleProperty, "Ui.Button.Quiet");
        button.Click += (_, _) => { if (!IsBusy) go(); };
        return button;
    }

    // ---- Inventory grid ----------------------------------------------------------------------------------

    // Columns from the width, rows to fill the height (empty cells included); more items add rows and scroll.
    private void LayoutGrid()
    {
        double width = Math.Max(0, gridScroll.ActualWidth - 2 * BoardInset), height = Math.Max(0, gridScroll.ActualHeight - 2 * BoardInset);
        int FitColumns(double w) => Math.Max(1, (int)Math.Floor((w + Gap) / Pitch));
        int fillRows = Math.Max(1, (int)Math.Floor((height + Gap) / Pitch));
        columns = FitColumns(width);
        int itemRows = (visibleItems.Count + columns - 1) / columns;
        if (itemRows > fillRows) { columns = FitColumns(width - SystemParameters.VerticalScrollBarWidth); itemRows = (visibleItems.Count + columns - 1) / columns; }
        rows = Math.Max(fillRows, itemRows);
        cells.Width = columns * Pitch - Gap;
        cells.Height = rows * Pitch - Gap;
        countText.Text = $"{visibleItems.Count.ToString("N0", CultureInfo.InvariantCulture)} / {(columns * rows).ToString("N0", CultureInfo.InvariantCulture)}";
    }

    // Only the rows in view (plus one) are built; scrolling builds the next ones.
    private void RenderCells()
    {
        cellViews.Clear();
        for (int i = cells.Children.Count - 1; i >= 0; i--) if (cells.Children[i] != marquee) cells.Children.RemoveAt(i);
        double top = Math.Max(0, gridScroll.VerticalOffset - BoardInset);
        int first = Math.Max(0, (int)Math.Floor(top / Pitch) - 1);
        int last = Math.Min(rows - 1, (int)Math.Ceiling((top + Math.Max(gridScroll.ViewportHeight, gridScroll.ActualHeight)) / Pitch) + 1);
        for (int row = first; row <= last; row++)
            for (int column = 0; column < columns; column++)
            {
                int index = row * columns + column;
                var view = index < visibleItems.Count ? ItemCell(index, visibleItems[index]) : EmptyCell();
                Canvas.SetLeft(view, column * Pitch); Canvas.SetTop(view, row * Pitch);
                cells.Children.Insert(cells.Children.Count - 1, view);
            }
    }

    private static Border EmptyCell()
    {
        var cell = new Border { Width = Cell, Height = Cell, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Background = CellFill, IsHitTestVisible = false };
        cell.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
        return cell;
    }

    private FrameworkElement ItemCell(int index, StorageItem item)
    {
        var chrome = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
        var hover = new Border { CornerRadius = new CornerRadius(6), Opacity = 0, IsHitTestVisible = false };
        hover.SetResourceReference(Border.BackgroundProperty, "Theme.hover");
        var icon = new LucideIcon { Kind = IconOf(item), Size = 24, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.accent-text");
        var grid = new Grid { Width = Cell, Height = Cell, Background = Brushes.Transparent, Children = { chrome, hover, icon } };
        if (item.IsDirectory && childCounts.TryGetValue(item.Path, out int children) && children > 0)
            grid.Children.Add(new TextBlock { Text = children > 99 ? "99+" : children.ToString(CultureInfo.InvariantCulture), FontSize = 11, FontFamily = AppTheme.PixelMonoFont, Tag = "ThemeTitle",
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 4, 2), IsHitTestVisible = false });
        if (!item.Accessible)
        {
            var warning = new LucideIcon { Kind = "triangle-exclamation-point", Size = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 3, 0), IsHitTestVisible = false };
            warning.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.warning");
            grid.Children.Add(warning);
        }
        grid.ToolTip = CellTip(item);
        ToolTipService.SetInitialShowDelay(grid, 250);
        ToolTipService.SetPlacement(grid, PlacementMode.Bottom);
        AutomationProperties.SetName(grid, item.Name + (item.Accessible ? "" : " · 원본 확인 필요"));
        void Hover(bool on)
        {
            if (AppTheme.ReducedMotion) { hover.BeginAnimation(OpacityProperty, null); hover.Opacity = on ? 1 : 0; }
            else hover.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, MotionTokens.Hover));
        }
        grid.MouseEnter += (_, _) => Hover(true);
        grid.MouseLeave += (_, _) => Hover(false);
        cellViews[index] = (chrome, item);
        PaintCell(chrome, item);
        return grid;
    }

    private void PaintCell(Border chrome, StorageItem item)
    {
        if (selectedPaths.Contains(item.Path)) { chrome.SetResourceReference(Border.BackgroundProperty, "Theme.selected"); chrome.SetResourceReference(Border.BorderBrushProperty, "Theme.accent"); }
        else { chrome.Background = CellFill; chrome.SetResourceReference(Border.BorderBrushProperty, "Theme.rule"); }
    }

    private void PaintCells() { foreach (var (chrome, item) in cellViews.Values) PaintCell(chrome, item); }

    // Tooltip (design): opaque surface, B2 border, radius 6; name in Galmuri11 12, 'kind · size' in Galmuri Mono 11.
    private static readonly ControlTemplate TipTemplate = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="ToolTip"><ContentPresenter/></ControlTemplate>
        """);
    private object CellTip(StorageItem item)
    {
        var tip = new ToolTip { Template = TipTemplate, HasDropShadow = false, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0) };
        var name = new TextBlock { Text = item.Name, FontFamily = AppTheme.PixelFont, FontSize = 12, Tag = "ThemeTitle", MaxWidth = 320, TextTrimming = TextTrimming.CharacterEllipsis };
        name.SetResourceReference(TextBlock.ForegroundProperty, "Theme.ink");
        var meta = new TextBlock { Text = Facts(item, includeDate: false) + (item.Accessible ? "" : " · 원본 확인 필요"), FontFamily = AppTheme.PixelMonoFont, FontSize = 11, Tag = "ThemeTitle", Margin = new Thickness(0, 3, 0, 0) };
        meta.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        var box = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(9, 6, 9, 6), Child = new StackPanel { Children = { name, meta } } };
        box.SetResourceReference(Border.BackgroundProperty, "Theme.solid");
        tip.Opened += (_, _) => box.BorderBrush = SystemParameters.HighContrast ? AppTheme.Brush("edge")
            : new LinearGradientBrush(AppTheme.Brush("accent").Color, AppTheme.Brush("accent-2").Color, new Point(0, 0), new Point(1, 1));
        tip.Content = box;
        return tip;
    }

    private void RenderEmpty()
    {
        bool none = visibleItems.Count == 0 && session.LoadError is null;
        gridEmpty.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
        if (!none) return;
        bool plain = !attentionOnly && currentFolder is null && Format == "구조";
        gridEmpty.Icon = attentionOnly ? "check" : "archive";
        gridEmpty.Title = attentionOnly ? "원본 확인 필요 자료 없음" : plain ? "이 분류에 자료 없음" : "조건에 맞는 자료 없음";
        gridEmpty.Text = attentionOnly ? null : "파일·폴더를 여기로 끌어다 놓으면 등록";
    }

    private int HitIndex(Point p)
    {
        if (p.X < 0 || p.Y < 0) return -1;
        int column = (int)Math.Floor(p.X / Pitch), row = (int)Math.Floor(p.Y / Pitch);
        if (column >= columns || p.X - column * Pitch > Cell || p.Y - row * Pitch > Cell) return -1;
        int index = row * columns + column;
        return index < visibleItems.Count ? index : -1;
    }

    private void BoardMouseDown(object sender, MouseButtonEventArgs e)
    {
        board.Focus();
        int index = HitIndex(e.GetPosition(cells));
        if (index >= 0)
        {
            e.Handled = true;
            var item = visibleItems[index];
            if (e.ClickCount == 2) { SetSelection([item.Path], item.Path); anchorPath = item.Path; _ = OpenItemAsync(item); return; }
            ClickSelect(index, Keyboard.Modifiers);
            return;
        }
        // Empty place: rectangle selection (the former page's drag), Ctrl keeps the current selection.
        if (!CanMutate || IsBusy) return;
        e.Handled = true;
        var start = Clamp(e.GetPosition(cells));
        marqueeDrag = (start, (Keyboard.Modifiers & ModifierKeys.Control) != 0 ? selectedPaths.ToArray() : [], false);
        board.CaptureMouse();
    }

    private void ClickSelect(int index, ModifierKeys modifiers)
    {
        var item = visibleItems[index];
        if ((modifiers & ModifierKeys.Shift) != 0 && anchorPath is not null)
        {
            int anchor = IndexOf(anchorPath);
            if (anchor < 0) anchor = index;
            var range = visibleItems.Skip(Math.Min(anchor, index)).Take(Math.Abs(anchor - index) + 1).Select(i => i.Path);
            SetSelection((modifiers & ModifierKeys.Control) != 0 ? selectedPaths.Concat(range).ToArray() : range.ToArray(), item.Path);
            return;
        }
        if ((modifiers & ModifierKeys.Control) != 0)
        {
            var next = selectedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!next.Remove(item.Path)) next.Add(item.Path);
            anchorPath = item.Path;
            SetSelection(next, next.Contains(item.Path) ? item.Path : primaryPath);
            return;
        }
        anchorPath = item.Path;
        SetSelection([item.Path], item.Path);
    }

    private Point Clamp(Point p) => new(Math.Clamp(p.X, 0, cells.Width), Math.Clamp(p.Y, 0, cells.Height));

    private void BoardMouseMove(object sender, MouseEventArgs e)
    {
        if (marqueeDrag is not { } drag || !board.IsMouseCaptured) return;
        // Near the top or bottom edge the grid scrolls while dragging.
        double y = e.GetPosition(gridScroll).Y;
        if (y < 24) gridScroll.ScrollToVerticalOffset(gridScroll.VerticalOffset - 12);
        else if (y > gridScroll.ActualHeight - 24) gridScroll.ScrollToVerticalOffset(gridScroll.VerticalOffset + 12);
        var end = Clamp(e.GetPosition(cells));
        bool moved = drag.Moved || Math.Abs(end.X - drag.Start.X) > 4 || Math.Abs(end.Y - drag.Start.Y) > 4;
        marqueeDrag = drag with { Moved = moved };
        if (!moved) return;
        var area = new Rect(drag.Start, end);
        Canvas.SetLeft(marquee, area.Left); Canvas.SetTop(marquee, area.Top);
        marquee.Width = area.Width; marquee.Height = area.Height; marquee.Visibility = Visibility.Visible;
        selectedPaths.Clear(); selectedPaths.UnionWith(drag.Base);
        int rowStart = Math.Max(0, (int)Math.Floor(area.Top / Pitch)), rowEnd = (int)Math.Floor(area.Bottom / Pitch);
        int colStart = Math.Max(0, (int)Math.Floor(area.Left / Pitch)), colEnd = Math.Min(columns - 1, (int)Math.Floor(area.Right / Pitch));
        for (int row = rowStart; row <= rowEnd; row++)
            for (int column = colStart; column <= colEnd; column++)
            {
                var cellRect = new Rect(column * Pitch, row * Pitch, Cell, Cell);
                int index = row * columns + column;
                if (index < visibleItems.Count && cellRect.IntersectsWith(area)) selectedPaths.Add(visibleItems[index].Path);
            }
        PaintCells();
    }

    private void BoardMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (marqueeDrag is null) return;
        e.Handled = true;
        EndMarquee(commit: true);
    }

    private void EndMarquee(bool commit)
    {
        if (marqueeDrag is not { } drag) return;
        marqueeDrag = null;
        marquee.Visibility = Visibility.Collapsed;
        if (board.IsMouseCaptured) board.ReleaseMouseCapture();
        if (commit && drag.Moved) SetSelection(selectedPaths.ToArray(), selectedPaths.FirstOrDefault());
        else if (commit) SetSelection(drag.Base, primaryPath);      // a plain click on an empty place clears (or keeps with Ctrl)
        else { selectedPaths.Clear(); selectedPaths.UnionWith(drag.Base); PaintCells(); }
    }

    private void BoardRightClick(object sender, MouseButtonEventArgs e)
    {
        int index = HitIndex(e.GetPosition(cells));
        if (index < 0) return;
        e.Handled = true;
        board.Focus();
        var item = visibleItems[index];
        if (!selectedPaths.Contains(item.Path)) { anchorPath = item.Path; SetSelection([item.Path], item.Path); }
        else { primaryPath = item.Path; SelectionChanged(); }
        var menu = ItemMenu();
        menu.PlacementTarget = board; menu.Placement = PlacementMode.MousePoint; menu.IsOpen = true;
    }

    private void BoardKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool control = (Keyboard.Modifiers & ModifierKeys.Control) != 0, shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0, alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        if (control && key == Key.A)
        {
            e.Handled = true;
            if (CanMutate) SetSelection(visibleItems.Select(i => i.Path).ToArray(), primaryPath);
            return;
        }
        if (key == Key.Back || (alt && key == Key.Left)) { e.Handled = true; if (!IsBusy && currentFolder is not null) BrowseParent(); return; }
        if (key == Key.Delete) { e.Handled = true; AskRemoval(); return; }
        if (key == Key.Enter) { e.Handled = true; if (SelectedItem is { } item) _ = OpenItemAsync(item); return; }
        if (key == Key.Apps || (shift && key == Key.F10))
        {
            e.Handled = true;
            if (SelectedItem is null) return;
            var menu = ItemMenu(); menu.PlacementTarget = board; menu.Placement = PlacementMode.Center; menu.IsOpen = true;
            return;
        }
        int step = key switch { Key.Left => -1, Key.Right => 1, Key.Up => -columns, Key.Down => columns, Key.Home => int.MinValue, Key.End => int.MaxValue, _ => 0 };
        if (step == 0 || visibleItems.Count == 0) return;
        e.Handled = true;
        int current = IndexOf(primaryPath ?? anchorPath ?? "");
        int next = step == int.MinValue ? 0 : step == int.MaxValue ? visibleItems.Count - 1 : current < 0 ? 0 : Math.Clamp(current + step, 0, visibleItems.Count - 1);
        var target = visibleItems[next];
        if (shift && anchorPath is not null)
        {
            int anchor = Math.Max(0, IndexOf(anchorPath));
            SetSelection(visibleItems.Skip(Math.Min(anchor, next)).Take(Math.Abs(anchor - next) + 1).Select(i => i.Path).ToArray(), target.Path);
        }
        else { anchorPath = target.Path; SetSelection([target.Path], target.Path); }
        ScrollToItem(target.Path);
    }

    private int IndexOf(string path)
    {
        for (int i = 0; i < visibleItems.Count; i++) if (StorageSession.Same(visibleItems[i].Path, path)) return i;
        return -1;
    }

    private void ScrollToItem(string path)
    {
        int index = IndexOf(path);
        if (index < 0 || columns < 1) return;
        double top = BoardInset + index / columns * Pitch, bottom = top + Cell;
        if (top - BoardInset < gridScroll.VerticalOffset) gridScroll.ScrollToVerticalOffset(top - BoardInset);
        else if (bottom + BoardInset > gridScroll.VerticalOffset + gridScroll.ViewportHeight) gridScroll.ScrollToVerticalOffset(bottom + BoardInset - gridScroll.ViewportHeight);
    }

    /// <summary>Esc on the 파일 tab: rectangle → selection → '원본 확인 필요' view; false when nothing was left to undo.</summary>
    private bool FilesEscape()
    {
        if (marqueeDrag is not null) { EndMarquee(commit: false); return true; }
        if (selectedPaths.Count > 0) { SetSelection([], null); return true; }
        if (attentionOnly) { ExitAttention(); return true; }
        return false;
    }

    // Double click / Enter: a folder opens inside, a file opens with its app (the former 'open' command).
    private async Task OpenItemAsync(StorageItem item)
    {
        if (IsBusy || !item.Accessible || pending is not null) return;
        if (item.IsDirectory) { Browse(item.Path); return; }
        if (!StorageOpener.CanOpenDocument(item.Path)) { Notice("이 형식은 폴더 위치에서 열기"); return; }
        await OpenSelectedAsync(false);
    }

    // ---- Menus -------------------------------------------------------------------------------------------

    private static LucideIcon MenuIcon(string kind) => new() { Kind = kind, Size = 16 };

    // Right-click on a cell (the former '파일 메뉴'): 폴더 내부 탐색 / 원본 열기 · 원본 폴더 위치 열기 · 분류에 추가 ▸ · 창고 등록 해제.
    private ContextMenu ItemMenu()
    {
        var menu = new ContextMenu();
        var item = SelectedItem;
        bool single = selectedPaths.Count == 1 && item is not null;
        if (single && item!.IsDirectory)
        {
            var inside = new MenuItem { Header = "폴더 내부 탐색", Icon = MenuIcon("folder"), IsEnabled = !IsBusy && item.Accessible && pending is null };
            inside.Click += (_, _) => Browse(item.Path);
            menu.Items.Add(inside);
        }
        else
        {
            var openItem = new MenuItem { Header = "원본 열기", Icon = MenuIcon("external-link"), IsEnabled = single && open.IsEnabled };
            openItem.Click += async (_, _) => await OpenSelectedAsync(false);
            menu.Items.Add(openItem);
        }
        var locate = new MenuItem { Header = "원본 폴더 위치 열기", Icon = MenuIcon("folder-open"), IsEnabled = single && reveal.IsEnabled };
        locate.Click += async (_, _) => await OpenSelectedAsync(true);
        menu.Items.Add(locate);
        menu.Items.Add(new Separator());
        var registeredTargets = SelectedRegistered();
        var assign = new MenuItem { Header = "분류에 추가", Icon = MenuIcon("tag"), IsEnabled = CanMutate && registeredTargets.Length > 0 };
        foreach (var choice in AssignChoices(registeredTargets)) assign.Items.Add(choice);
        menu.Items.Add(assign);
        var remove = new MenuItem { Header = "창고 등록 해제", Icon = MenuIcon("trash"), IsEnabled = CanMutate && SelectedRegistered().Length > 0 };
        remove.Click += (_, _) => { if (single) _ = UnregisterOneAsync(item!); else AskRemoval(); };
        menu.Items.Add(remove);
        return menu;
    }

    private StorageItem[] SelectedRegistered()
    {
        if (pending is not null) return [];
        var registered = session.Items.ToDictionary(i => i.Path, StringComparer.OrdinalIgnoreCase);
        return selectedPaths.Select(p => registered.TryGetValue(p, out var i) ? i : null).OfType<StorageItem>().ToArray();
    }

    // '분류에 추가' choices: the user categories (the item's own ones left out in its panel).
    private IEnumerable<MenuItem> AssignChoices(StorageItem[] targets, IReadOnlyCollection<string>? existing = null)
    {
        var categories = session.Categories.Where(c => existing is null || !existing.Contains(c.Id)).ToArray();
        if (categories.Length == 0) { yield return new MenuItem { Header = session.Categories.Count == 0 ? "분류 없음 · 왼쪽에서 추가" : "더 넣을 분류 없음", IsEnabled = false }; yield break; }
        foreach (var category in categories)
        {
            var choice = new MenuItem { Header = category.Name };
            choice.Click += async (_, _) => await ChangeAsync(async () => { foreach (var target in targets) await session.AssignAsync(target, category.Id); },
                targets.Length == 1 ? $"{category.Name} 분류에 추가됨" : $"{targets.Length}개 {category.Name} 분류에 추가됨");
            yield return choice;
        }
    }

    private ContextMenu AssignContextMenu(StorageItem[] targets, IReadOnlyCollection<string>? existing = null)
    {
        var menu = new ContextMenu();
        foreach (var choice in AssignChoices(targets, existing)) menu.Items.Add(choice);
        return menu;
    }

    private bool Confirm(string message, string title, bool danger = false) =>
        ProductDialog.Show(this, message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No, danger) == MessageBoxResult.Yes;

    // The former 'unregister' with its confirmation (folders release their own members only).
    private async Task UnregisterOneAsync(StorageItem item)
    {
        if (!CanMutate) return;
        string message = item.IsDirectory
            ? "이 폴더를 통한 하위 자료 창고 등록 해제\n따로 등록한 하위 자료는 유지 · 다시 등록하기 전까지 원본 확인으로 돌아오지 않음 · 원본은 그대로"
            : "모든 분류와 폴더에서 이 자료의 창고 등록 해제\n다시 등록하기 전까지 원본 확인으로 돌아오지 않음 · 원본은 그대로";
        if (!Confirm(message, "창고 등록 해제", danger: true)) return;
        var target = session.Items.FirstOrDefault(i => StorageSession.Same(i.Path, item.Path));
        if (target is null) { Notice("이미 등록 해제된 자료"); return; }
        await ChangeAsync(() => session.UnregisterAsync(target), "창고 등록 해제됨 · 원본 그대로");
    }

    // Delete key / '선택 N개 등록 해제': the former preview (names, folders' members) and confirmation.
    private void AskRemoval()
    {
        if (!CanMutate || !PreviewRemoval()) return;
        var registered = session.Items.ToDictionary(i => i.Path, StringComparer.OrdinalIgnoreCase);
        var names = removalPreview.Select(p => registered.TryGetValue(p, out var i) ? i.Name + (i.IsDirectory ? " · 폴더" : "") : System.IO.Path.GetFileName(p)).ToArray();
        string list = string.Join("\n", names.Take(12)) + (names.Length > 12 ? $"\n외 {names.Length - 12}개" : "");
        string message = $"선택 {names.Length}개 창고 등록 해제\n원본은 그대로 · 폴더는 그 폴더를 통한 하위 등록도 해제 · 따로 등록한 하위 자료는 유지\n\n{list}";
        if (!Confirm(message, $"선택 {names.Length}개 등록 해제", danger: true)) { removalPreview = []; removalScope = null; return; }
        _ = ConfirmRemovalAsync();
    }

    // ---- Detail (280px) ----------------------------------------------------------------------------------

    private void RenderDetail()
    {
        var item = SelectedItem;
        string key = string.Join("|", pending?.GetHashCode(), relinkPreview?.GetHashCode(), IsBusy, CanMutate, selectedPaths.Count,
            string.Join(",", selectedPaths.Order(StringComparer.OrdinalIgnoreCase)), primaryPath, item?.Accessible, item is null ? "" : session.CategoryNames(item.Path),
            string.Join(",", session.Categories.Select(c => c.Name)), open.IsEnabled, reveal.IsEnabled, accept.IsEnabled, discard.IsEnabled);
        if (key == renderedDetailKey) return;
        renderedDetailKey = key;
        FrameworkElement? content = pending is not null ? ResultCard(pending)
            : selectedPaths.Count > 1 ? ManyDetail()
            : item is not null ? ItemDetail(item) : null;
        frame.ShowDetail(content, 280);
    }

    private static DockPanel Panel() => new() { Margin = new Thickness(16, 14, 16, 14), LastChildFill = false };

    private static TextBlock Line(string text, double size = 12, bool muted = true, bool mono = false)
    {
        var line = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        if (mono) { line.FontFamily = AppTheme.PixelMonoFont; line.Tag = "ThemeTitle"; }
        if (muted) line.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        DockPanel.SetDock(line, Dock.Top);
        return line;
    }

    private static Button SmallButton(string text, string style, string? icon, bool enabled, Action click)
    {
        var button = new Button { Content = text, Height = 28, FontSize = 12, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 0), IsEnabled = enabled };
        button.SetResourceReference(StyleProperty, style);
        if (icon is not null) UiPart.SetIcon(button, icon);
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => click();
        return button;
    }

    private static WrapPanel Buttons(params Button[] buttons)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        foreach (var button in buttons) row.Children.Add(button);
        DockPanel.SetDock(row, Dock.Top);
        return row;
    }

    private FrameworkElement ItemDetail(StorageItem item)
    {
        var panel = Panel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var icon = new LucideIcon { Kind = IconOf(item), Size = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.accent-text");
        DockPanel.SetDock(icon, Dock.Left); head.Children.Add(icon);
        head.Children.Add(new TextBlock { Text = item.Name, FontSize = 15, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = item.Name, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(head, Dock.Top); panel.Children.Add(head);
        var facts = Line(Facts(item, includeDate: true), mono: true);
        facts.Margin = new Thickness(0, 0, 0, 8);
        panel.Children.Add(facts);
        if (!item.Accessible && pending is null)
        {
            // 주의 원본 없음 · [새 위치 연결] — the former relink flow, in the panel.
            var missing = new StatusLine { Kind = StatusKind.Warning, Text = "원본 없음", ActionText = relink.IsEnabled ? "새 위치 연결" : null, ToolTip = item.Reason, Margin = new Thickness(0, 0, 0, 8) };
            missing.ActionClick += (_, e) => { e.Handled = true; PickRelink(); };
            DockPanel.SetDock(missing, Dock.Top); panel.Children.Add(missing);
            if (relinkPreview is not null && StorageSession.Same(relinkPreview.Original.Path, item.Path))
            {
                var card = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 12) };
                card.SetResourceReference(Border.BorderBrushProperty, "Theme.edge");
                var inner = new StackPanel();
                inner.Children.Add(new TextBlock { Text = "새 위치 확인", FontSize = 13, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 6) });
                inner.Children.Add(Plain("새 경로 · " + relinkPreview.Target));
                inner.Children.Add(Plain("유지할 분류 · " + relinkPreview.Categories));
                inner.Children.Add(Plain($"겹친 등록 {relinkPreview.Conflicts}개" + (relinkPreview.Conflicts > 0 ? " · 대상 분류 " + relinkPreview.TargetCategories : "")));
                var actions = Buttons(SmallButton("이 연결 적용", "Ui.Button.Primary", "check", applyRelink.IsEnabled, () => _ = ApplyRelinkAsync()),
                    SmallButton("연결 취소", "Ui.Button.Quiet", null, cancelRelink.IsEnabled, CancelRelink));
                actions.Margin = new Thickness(0, 8, 0, 0);
                inner.Children.Add(actions);
                card.Child = inner; card.ToolTip = relinkPreview.Summary;
                DockPanel.SetDock(card, Dock.Top); panel.Children.Add(card);
            }
        }
        panel.Children.Add(Line(item.Path));
        if (pending is null) panel.Children.Add(CategoryChips(item));
        if (item.IsDirectory)
            panel.Children.Add(Buttons(SmallButton("폴더 열기", "Ui.Button.Primary", "folder", !IsBusy && item.Accessible, () => Browse(item.Path)),
                SmallButton("폴더 위치", "Ui.Button", "folder-open", reveal.IsEnabled, () => _ = OpenSelectedAsync(true))));
        else
            panel.Children.Add(Buttons(SmallButton("원본 열기", "Ui.Button.Primary", "external-link", open.IsEnabled, () => _ = OpenSelectedAsync(false)),
                SmallButton("폴더 위치", "Ui.Button", "folder-open", reveal.IsEnabled, () => _ = OpenSelectedAsync(true))));

        if (pending is null)
        {
            var bottom = new StackPanel();
            var release = SmallButton("창고 등록 해제", "Ui.Button.Danger", null, CanMutate, () => _ = UnregisterOneAsync(item));
            release.HorizontalAlignment = HorizontalAlignment.Left; release.Margin = new Thickness(0);
            bottom.Children.Add(release);
            var note = new TextBlock { Text = "원본 파일은 지우지 않음", FontSize = 11, Margin = new Thickness(0, 4, 0, 0) };
            note.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
            bottom.Children.Add(note);
            DockPanel.SetDock(bottom, Dock.Bottom); panel.Children.Insert(0, bottom);
        }
        return panel;

        static TextBlock Plain(string text) => new() { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 2) };
    }

    // '분류' chips: × removes this item from that category (with the former confirmation); dashed '+ 분류' adds one.
    private FrameworkElement CategoryChips(StorageItem item)
    {
        var block = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        var label = new TextBlock { Text = "분류", FontSize = 12, FontWeight = FontWeights.Medium, Margin = new Thickness(0, 0, 0, 4) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        block.Children.Add(label);
        var chips = new WrapPanel();
        var linked = session.Categories.Where(c => session.Query(c.Id).Any(i => StorageSession.Same(i.Path, item.Path))).ToArray();
        foreach (var category in linked)
        {
            var chip = new Border { Height = 24, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(8, 0, 2, 0), Margin = new Thickness(0, 0, 4, 4) };
            chip.SetResourceReference(Border.BorderBrushProperty, "Theme.edge");
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new TextBlock { Text = category.Name, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            var remove = new Button { Width = 20, Height = 20, Padding = new Thickness(0), Margin = new Thickness(2, 0, 0, 0), ToolTip = "이 분류에서 빼기", IsEnabled = CanMutate,
                Content = new LucideIcon { Kind = "x", Size = 12 } };
            remove.SetResourceReference(StyleProperty, "Ui.Button.Icon");
            AutomationProperties.SetName(remove, category.Name + " 분류에서 빼기");
            remove.Click += async (_, _) =>
            {
                if (!Confirm("이 분류에서 이 자료와 하위 범위 빼기\n다른 분류·창고 등록·원본은 그대로", "분류에서 빼기")) return;
                var target = session.Items.FirstOrDefault(i => StorageSession.Same(i.Path, item.Path));
                if (target is not null) await ChangeAsync(() => session.RemoveCategoryAsync(target, category.Id), $"{category.Name} 분류에서 뺌");
            };
            row.Children.Add(remove);
            chip.Child = row;
            chips.Children.Add(chip);
        }
        var add = new Button { Height = 24, Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 4), IsEnabled = CanMutate, Cursor = Cursors.Hand };
        add.Template = DashedChipTemplate;
        AutomationProperties.SetName(add, "분류에 추가");
        var target = SelectedRegistered().Where(i => StorageSession.Same(i.Path, item.Path)).ToArray();
        add.Click += (_, _) => OpenMenu(add, AssignContextMenu(target, linked.Select(c => c.Id).ToArray()));
        chips.Children.Add(add);
        block.Children.Add(chips);
        DockPanel.SetDock(block, Dock.Top);
        return block;
    }

    private static readonly ControlTemplate DashedChipTemplate = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:a="clr-namespace:DesktopAgent.Appearance;assembly=DesktopAgent" TargetType="Button">
          <Grid Background="Transparent">
            <Rectangle x:Name="outline" RadiusX="6" RadiusY="6" StrokeThickness="1" StrokeDashArray="4 3" Stroke="{DynamicResource Theme.edge}"/>
            <StackPanel Orientation="Horizontal" Margin="8,0,8,0" VerticalAlignment="Center">
              <a:LucideIcon Kind="plus" Size="12" Foreground="{DynamicResource Theme.muted}" VerticalAlignment="Center" Margin="0,0,4,0"/>
              <TextBlock Text="분류" FontSize="12" Foreground="{DynamicResource Theme.muted}" VerticalAlignment="Center"/>
            </StackPanel>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="outline" Property="Fill" Value="{DynamicResource Theme.hover}"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value=".45"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    private FrameworkElement ManyDetail()
    {
        var panel = Panel();
        var chosen = visibleItems.Where(i => selectedPaths.Contains(i.Path)).ToArray();
        var head = Line($"{chosen.Length}개 선택됨", 15, muted: false);
        head.FontWeight = FontWeights.Bold; head.Margin = new Thickness(0, 0, 0, 8);
        panel.Children.Add(head);
        panel.Children.Add(Line(string.Join(" · ", chosen.GroupBy(DisplayKind).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}")), mono: true));
        var targets = SelectedRegistered();
        Button assign = null!;
        assign = SmallButton("분류에 추가", "Ui.Button", "tag", CanMutate && targets.Length > 0, () => OpenMenu(assign, AssignContextMenu(targets)));
        panel.Children.Add(Buttons(assign));
        var release = SmallButton($"선택 {chosen.Length}개 등록 해제", "Ui.Button.Danger", null, CanMutate, AskRemoval);
        release.HorizontalAlignment = HorizontalAlignment.Left;
        var bottom = new StackPanel { Children = { release } };
        var note = new TextBlock { Text = "원본 파일은 지우지 않음", FontSize = 11, Margin = new Thickness(0, 4, 0, 0) };
        note.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        bottom.Children.Add(note);
        DockPanel.SetDock(bottom, Dock.Bottom); panel.Children.Insert(0, bottom);
        return panel;
    }

    // The former '등록 결과' popup: a cancelled, limited or failed check stays here until retried or closed.
    private FrameworkElement ResultCard(ScanResult result)
    {
        var panel = Panel();
        var head = Line("등록 결과", 15, muted: false);
        head.FontWeight = FontWeights.Bold; head.Margin = new Thickness(0, 0, 0, 8);
        panel.Children.Add(head);
        int excluded = result.Items.Count(i => !i.Accessible);
        panel.Children.Add(Line(result.Cancelled ? "조회 취소됨 · 확인한 일부만" : result.Limited ? "조회 한도 10,000개 · 일부만"
            : $"등록 가능 {result.Items.Count - excluded} · 제외 {excluded}", mono: true));
        if (scope.Text.Length > 0) panel.Children.Add(Line(scope.Text));
        foreach (var item in result.Items.Where(i => !i.Accessible).Take(5))
        {
            var line = Line(item.Name + " — " + item.Reason, muted: false);
            line.Margin = new Thickness(0, 0, 0, 4);
            panel.Children.Add(line);
        }
        if (excluded > 5) panel.Children.Add(Line($"외 {excluded - 5}개"));
        panel.Children.Add(Buttons(
            SmallButton("등록 재시도", "Ui.Button.Primary", "check", accept.IsEnabled, () => _ = AcceptPendingAsync()),
            SmallButton("결과 닫기", "Ui.Button", null, discard.IsEnabled, DiscardPending)));
        return panel;
    }

    // ---- Kinds -------------------------------------------------------------------------------------------

    private static string IconOf(StorageItem item)
    {
        if (item.IsDirectory) return "folder";
        string extension = System.IO.Path.GetExtension(item.Path);
        return ImageExtensions.Contains(extension) ? "image" : AudioExtensions.Contains(extension) ? "file-headphone"
            : DocumentExtensions.Contains(extension) ? "file-text" : "file";
    }

    private static string DisplayKind(StorageItem item)
    {
        if (item.IsDirectory) return "폴더";
        string extension = System.IO.Path.GetExtension(item.Path).ToLowerInvariant();
        return extension switch
        {
            ".pdf" => "PDF", ".doc" or ".docx" => "Word", ".txt" or ".md" => "텍스트", ".hwp" or ".hwpx" => "한글",
            ".ppt" or ".pptx" => "슬라이드", ".xls" or ".xlsx" or ".csv" => "표", "" => "파일",
            _ when ImageExtensions.Contains(extension) => "이미지", _ when AudioExtensions.Contains(extension) => "음성",
            _ when VideoExtensions.Contains(extension) => "영상", _ => extension[1..].ToUpperInvariant()
        };
    }

    private string Facts(StorageItem item, bool includeDate)
    {
        var parts = new List<string> { DisplayKind(item) };
        if (item.IsDirectory && childCounts.TryGetValue(item.Path, out int children)) parts.Add($"하위 {children}개");
        if (!item.IsDirectory && item.Size is long size) parts.Add(Size(size));
        if (includeDate && item.ModifiedUtc is DateTime modified) parts.Add("수정 " + modified.ToLocalTime().ToString("MM.dd", CultureInfo.InvariantCulture));
        return string.Join(" · ", parts);
    }

    private static string Size(long bytes) => bytes < 1024 ? $"{bytes}B"
        : bytes < 1024 * 1024 ? $"{Math.Max(1, Math.Round(bytes / 1024d)):0}KB"
        : bytes < 1024L * 1024 * 1024 ? $"{bytes / 1024d / 1024d:0.#}MB" : $"{bytes / 1024d / 1024d / 1024d:0.#}GB";

    private static bool IsInside(DependencyObject? node, DependencyObject? target)
    {
        for (; node is not null && target is not null; node = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node == target) return true;
        return false;
    }
}
