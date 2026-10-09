using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent;
using DesktopAgent.Common.Navigation;

internal static class OrganizerTests
{
    public static async Task RunAsync()
    {
        CheckStickyNoteCards();
        await CheckTodoWindow();
        await CheckIntegrationAndFailures();
    }

    private static async Task CheckIntegrationAndFailures()
    {
        const BindingFlags fields = BindingFlags.Static | BindingFlags.NonPublic;
        var store = typeof(App).Assembly.GetType("DesktopAgent.Features.LocalStore")!;
        var folder = store.GetField("Folder", fields)!;
        var todoType = typeof(App).Assembly.GetType("DesktopAgent.Features.PersonalOrganizerWindow")!;
        var noteType = typeof(App).Assembly.GetType("DesktopAgent.Features.StickyNotes.StickyNoteWindow")!;
        var todoError = todoType.GetField("ReportError", fields)!;
        var noteError = noteType.GetField("ReportError", fields)!;
        var oldFolder = folder.GetValue(null);
        var oldTodoError = todoError.GetValue(null);
        var oldNoteError = noteError.GetValue(null);
        var root = Path.Combine(Path.GetTempPath(), "DesktopAgent-Organizer-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        var errors = 0;
        Action<Window, string> capture = (_, _) => errors++;
        folder.SetValue(null, root);
        todoError.SetValue(null, capture);
        noteError.SetValue(null, capture);
        Window Todo() => Application.Current.Windows.Cast<Window>().Single(x => x.GetType() == todoType);
        Window Note() => Application.Current.Windows.Cast<Window>().Single(x => x.GetType() == noteType);
        void Open(string id) => FeatureCatalog.Groups.SelectMany(x => x.Entries).Single(x => x.Id == id).Open!();
        TextBox Entry(Window w, int index) {
            var rows = (StackPanel)todoType.GetField("rows", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;
            return ((Grid)((Grid)((StackPanel)rows.Children[index]).Children[0]).Children[1]).Children.OfType<TextBox>().Single();
        }
        TextBox Editor(Window w) => (TextBox)noteType.GetField("editor", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;
        void Move(Window w) => noteType.GetMethod("MoveToTodo", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, null);
        var file = Path.Combine(root, "todos.json");
        var blockedTemp = file + ".tmp";
        try
        {
            var character = (CharacterWindow)Application.Current.MainWindow;
            var work = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
            var center = new System.Drawing.Point(work.Left + work.Width / 2, work.Top + work.Height / 2);
            foreach (var id in new[] { "Todos", "StickyNotes" })
            {
                var radial = new RadialMenuWindow(character, () => { }, () => { }, center);
                radial.Open(); await Task.Delay(50);
                ((Button)radial.FindName("Category_Schedule")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ((Button)radial.FindName("Feature_" + id)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var opened = id == "Todos" ? Todo() : Note();
                Check(!radial.IsVisible && opened.IsVisible, "radial dispatches " + id);
                opened.Close();
                var linear = new LinearMenuWindow(character, () => { }, () => { }, center);
                linear.Open(); await Task.Delay(50);
                ((Button)linear.FindName("Category_Schedule")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ((Button)linear.FindName("Feature_" + id)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                opened = id == "Todos" ? Todo() : Note();
                Check(!linear.IsVisible && opened.IsVisible, "linear dispatches " + id);
                opened.Close();
                var tray = typeof(App).GetField("tray", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Application.Current)!;
                var menu = (System.Windows.Forms.ContextMenuStrip)tray.GetType().GetField("menu", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tray)!;
                ((System.Windows.Forms.ToolStripMenuItem)menu.Items["Category_Schedule"]!).DropDownItems["Feature_" + id]!.PerformClick();
                opened = id == "Todos" ? Todo() : Note();
                Check(opened.IsVisible, "tray dispatches " + id);
                opened.Close();
            }
            Open("Todos"); var todo = Todo();
            Entry(todo, 0).Text = "기존 할 일";
            todo.Close(); Open("Todos"); todo = Todo();
            Check(Entry(todo, 0).Text == "기존 할 일", "Todo reloads persisted content after reopening");
            Open("Todos");
            Check(ReferenceEquals(todo, Todo()), "repeated Todo open reuses one editor");
            Open("StickyNotes"); var note = Note();
            Editor(note).Text = "   \n  ";
            var errorsBeforeEmpty = errors;
            var beforeEmpty = File.ReadAllText(file);
            Move(note);
            Check(note.IsVisible && errors == errorsBeforeEmpty + 1 && File.ReadAllText(file) == beforeEmpty,
                "T30 empty transfer keeps note open and Todos unchanged");
            Editor(note).Text = "메모에서 추가";
            Entry(todo, 0).Text = "아직 저장 대기 중인 수정";
            Move(note);
            using (var saved = JsonDocument.Parse(File.ReadAllText(file)))
                Check(!note.IsVisible && saved.RootElement.GetArrayLength() == 2 &&
                    saved.RootElement[0].GetProperty("Title").GetString() == "아직 저장 대기 중인 수정" &&
                    Entry(todo, 1).Text == "메모에서 추가", "note transfer preserves pending edits and updates open Todo");
            var before = File.ReadAllText(file);
            Directory.CreateDirectory(blockedTemp);
            Entry(todo, 0).Text = "실패 후 복구할 편집";
            await Task.Delay(450);
            todoType.GetMethod("ReloadIfChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(todo, null);
            todo.Close();
            Check(errors > 0 && todo.IsVisible && Entry(todo, 0).Text == "실패 후 복구할 편집" && File.ReadAllText(file) == before,
                "save failure preserves editor and disk; close and reload cannot discard dirty edits");
            Open("StickyNotes"); note = Note(); Editor(note).Text = "실패 시 남아 있는 메모";
            Move(note);
            Check(note.IsVisible && Editor(note).Text == "실패 시 남아 있는 메모" && File.ReadAllText(file) == before,
                "failed note transfer keeps note and durable Todos unchanged");
            Directory.Delete(blockedTemp);
            Move(note);
            Check(!note.IsVisible && Entry(todo, 2).Text == "실패 시 남아 있는 메모", "retry stores note exactly once after recovery");
            todo.Close();
            File.WriteAllText(file, "invalid isolated fixture");
            Open("StickyNotes"); note = Note(); Editor(note).Text = "손상 파일 보존"; Move(note);
            Check(note.IsVisible && File.ReadAllText(file) == "invalid isolated fixture", "invalid Todo data is not overwritten by note transfer");
            note.Close();
            Check(!File.Exists(Path.Combine(root, "sticky-notes.json")), "session notes create no persisted note file");
        }
        finally
        {
            if (Directory.Exists(blockedTemp)) Directory.Delete(blockedTemp);
            foreach (var window in Application.Current.Windows.Cast<Window>().Where(x => x.GetType() == todoType || x.GetType() == noteType).ToArray()) window.Close();
            folder.SetValue(null, oldFolder);
            todoError.SetValue(null, oldTodoError);
            noteError.SetValue(null, oldNoteError);
        }
    }
    private static void CheckStickyNoteCards()
    {
        var feature = FeatureCatalog.Groups.SelectMany(x => x.Entries).Single(x => x.Id == "StickyNotes");
        feature.Open!();
        var window = Application.Current.Windows.Cast<Window>().Single(x => x.Title == "스티커 메모");
        var type = window.GetType();
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var editor = (TextBox)type.GetField("editor", flags)!.GetValue(window)!;
        editor.Text = "바로 쓰는 메모";
        var paper = (Border)type.GetField("paper", flags)!.GetValue(window)!;
        var bar = (DockPanel)((DockPanel)paper.Child).Children[0];
        var colors = bar.Children.OfType<StackPanel>().Single();
        ((Button)colors.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(editor.Text == "바로 쓰는 메모" &&
            paper.Background is SolidColorBrush brush && brush.Color == (Color)ColorConverter.ConvertFromString("#CFF1D2"),
            "sticky note edits directly and changes color without saving");
        var pin = bar.Children.OfType<Button>().Single(x => Equals(x.ToolTip, "항상 위에 표시"));
        pin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(window.Topmost, "T30 pin keeps note above other windows");
        pin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!window.Topmost, "T30 unpin restores normal window order");
        var character = (CharacterWindow)Application.Current.MainWindow;
        character.Hide();
        Check(window.IsVisible && editor.Text == "바로 쓰는 메모", "T30 character hide preserves visible note and text");
        character.Show();
        bar.Children.OfType<Button>().Single(x => Equals(x.Content, "+")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var second = Application.Current.Windows.Cast<Window>().Single(x => x.GetType() == type && x != window);
        var secondEditor = (TextBox)type.GetField("editor", flags)!.GetValue(second)!;
        secondEditor.Text = "독립 메모";
        Check(editor.Text == "바로 쓰는 메모", "T30 multiple notes edit independently");
        var secondBar = (DockPanel)((DockPanel)((Border)type.GetField("paper", flags)!.GetValue(second)!).Child).Children[0];
        secondBar.Children.OfType<Button>().Single(x => Equals(x.ToolTip, "내용 지우기")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(secondEditor.Text.Length == 0 && editor.Text == "바로 쓰는 메모", "T30 clear affects only selected note");
        secondBar.Children.OfType<Button>().Single(x => Equals(x.Content, "×")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!second.IsVisible && window.IsVisible, "T30 close discards only selected note");
        var output = Environment.GetEnvironmentVariable("DESKTOP_AGENT_NOTES_PREVIEW");
        if (!string.IsNullOrEmpty(output))
        {
            window.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(output);
            encoder.Save(stream);
        }
        window.Close();
        feature.Open!();
        var reopened = Application.Current.Windows.Cast<Window>().Single(x => x.Title == "스티커 메모");
        var freshEditor = (TextBox)reopened.GetType().GetField("editor", flags)!.GetValue(reopened)!;
        Check(freshEditor.Text.Length == 0, "closed note is discarded from session");
        var store = typeof(App).Assembly.GetType("DesktopAgent.Features.LocalStore")!;
        var folderField = store.GetField("Folder", BindingFlags.Static | BindingFlags.NonPublic)!;
        var oldFolder = folderField.GetValue(null);
        var testFolder = Path.Combine(Path.GetTempPath(), "DesktopAgent-Transfer-Smoke-" + Guid.NewGuid());
        folderField.SetValue(null, testFolder);
        try
        {
            freshEditor.Text = "첫 줄\n두 번째 줄";
            var notePaper = (Border)reopened.GetType().GetField("paper", flags)!.GetValue(reopened)!;
            var footer = ((DockPanel)notePaper.Child).Children.OfType<DockPanel>().Last();
            footer.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var file = Path.Combine(testFolder, "todos.json");
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            Check(!reopened.IsVisible && json.RootElement.GetArrayLength() == 1 &&
                json.RootElement[0].GetProperty("Title").GetString() == "첫 줄\n두 번째 줄",
                "moving note stores complete Todo once and closes note");
        }
        finally { folderField.SetValue(null, oldFolder); if (reopened.IsVisible) reopened.Close(); }
    }

    private static async Task CheckTodoWindow()
    {
        var store = typeof(App).Assembly.GetType("DesktopAgent.Features.LocalStore")!;
        var folderField = store.GetField("Folder", BindingFlags.Static | BindingFlags.NonPublic)!;
        var oldFolder = folderField.GetValue(null);
        var testFolder = Path.Combine(Path.GetTempPath(), "DesktopAgent-Todo-Smoke-" + Guid.NewGuid());
        folderField.SetValue(null, testFolder);
        Window? window = null;
        try
        {
            FeatureCatalog.Groups.SelectMany(x => x.Entries).Single(x => x.Id == "Todos").Open!();
            window = Application.Current.Windows.Cast<Window>().Single(x => x.Title == "오리의 할 일");
            var rows = (StackPanel)window.GetType().GetField("rows", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(window)!;
            TextBox Entry(int index) => ((Grid)((Grid)((StackPanel)rows.Children[index]).Children[0]).Children[1])
                .Children.OfType<TextBox>().Single();
            Entry(0).Text = "첫 번째 할 일";
            Entry(1).Text = "두 번째 할 일";
            var firstLine = (Grid)((StackPanel)rows.Children[0]).Children[0];
            ((Button)firstLine.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(Entry(0).TextDecorations is not null && Entry(0).TextDecorations.Count > 0,
                "checked Todo is struck through in the same window");
            var preview = Environment.GetEnvironmentVariable("DESKTOP_AGENT_TODO_PREVIEW");
            if (!string.IsNullOrEmpty(preview))
            {
                window.UpdateLayout();
                var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight,
                    96, 96, PixelFormats.Pbgra32);
                image.Render(window);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var stream = File.Create(preview);
                encoder.Save(stream);
            }
            await Task.Delay(450);
            var file = Path.Combine(testFolder, "todos.json");
            using (var json = JsonDocument.Parse(File.ReadAllText(file)))
                Check(json.RootElement.GetArrayLength() == 2 &&
                    json.RootElement[0].GetProperty("Completed").GetBoolean(),
                    "inline Todo edits and check state are automatically saved");
            var secondLine = (Grid)((StackPanel)rows.Children[1]).Children[0];
            ((Button)secondLine.Children[3]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(450);
            using (var json = JsonDocument.Parse(File.ReadAllText(file)))
                Check(json.RootElement.GetArrayLength() == 1, "Todo deletes inline without a save button");
        }
        finally { window?.Close(); folderField.SetValue(null, oldFolder); }
    }
    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }

    // Leave a real note open until App.Shutdown; Program verifies closure after Run returns.
    public static Func<bool> PrepareNoteShutdownCheck()
    {
        FeatureCatalog.Groups.SelectMany(x => x.Entries).Single(x => x.Id == "StickyNotes").Open!();
        var note = Application.Current.Windows.Cast<Window>().Single(x => x.Title == "스티커 메모");
        ((TextBox)note.GetType().GetField("editor", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(note)!).Text = "종료 시 폐기할 합성 메모";
        var closed = false;
        note.Closed += (_, _) => closed = true;
        return () => closed && !note.IsVisible;
    }
}
