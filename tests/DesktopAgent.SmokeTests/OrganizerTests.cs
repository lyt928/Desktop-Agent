using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Navigation;
using DesktopAgent.Features;
using DesktopAgent.Features.Todos;

internal static class OrganizerTests
{
    private static StackPanel Rows(Window w) => (StackPanel)w.GetType().GetField("rows", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;
    private static Grid Line(Window w, int i) => (Grid)((StackPanel)Rows(w).Children[i]).Children[0];
    private static TextBox Entry(Window w, int i) => ((Grid)Line(w,i).Children[1]).Children.OfType<TextBox>().Single();
    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static System.Collections.Generic.IEnumerable<T> Visuals<T>(DependencyObject root) where T : DependencyObject {
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(root); i++) {
            var child=VisualTreeHelper.GetChild(root,i); if(child is T found) yield return found;
            foreach(var nested in Visuals<T>(child)) yield return nested;
        }
    }
    private static void ClickNamed(Window window, string label) => Click(Visuals<Button>(window).First(x => Equals(x.Content,label)));
    private static async Task<PersonalOrganizerWindow> OpenTodo() {
        PersonalOrganizerWindow.OpenTodos();
        var window=Application.Current.Windows.OfType<PersonalOrganizerWindow>().Single();
        await window.Ready; await window.ReloadAsync(); window.UpdateLayout(); return window;
    }
    private static async Task CloseTodo(PersonalOrganizerWindow window) { await window.PersistAsync(); window.Close(); await Task.Delay(30); }
    private static async Task Preview(Window window, string? path) {
        if (string.IsNullOrEmpty(path)) return;
        // Force a complete retained-mode repaint when capturing another tab of the same HWND.
        foreach (var element in Visuals<UIElement>(window)) element.InvalidateVisual();
        window.InvalidateVisual();
        await window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        window.UpdateLayout(); var image=new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32);
        var drawing=new DrawingVisual();
        using (var context=drawing.RenderOpen()) context.DrawRectangle(new VisualBrush((Visual)window.Content),null,new Rect(0,0,window.ActualWidth,window.ActualHeight));
        image.Render(drawing); var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream=File.Create(path); encoder.Save(stream);
    }
    public static async Task RunAsync()
    {
        CheckStickyNoteCards();
        var root=Path.Combine(Path.GetTempPath(),"DesktopAgent-T17-UI-"+Guid.NewGuid()); Directory.CreateDirectory(root);
        var store=new TodoStore(new LocalProvider(Path.Combine(root,"events.db")),Path.Combine(root,"todos.json"));
        var oldFactory=PersonalOrganizerWindow.CreateStore; var oldError=PersonalOrganizerWindow.ReportError;
        var oldConfirm=PersonalOrganizerWindow.ConfirmReload;
        var noteType=typeof(App).Assembly.GetType("DesktopAgent.Features.StickyNotes.StickyNoteWindow")!;
        var noteError=noteType.GetField("ReportError",BindingFlags.Static|BindingFlags.NonPublic)!;
        var oldNoteError=noteError.GetValue(null); int errors=0;
        PersonalOrganizerWindow.CreateStore=()=>store;
        PersonalOrganizerWindow.ReportError=(_,_)=>errors++;
        noteError.SetValue(null,(Action<Window,string>)((_,_)=>errors++));
        PersonalOrganizerWindow.ConfirmReload=_=>true;
        PersonalOrganizerWindow? todo=null;
        Window Note() { FeatureCatalog.Groups.SelectMany(x=>x.Entries).Single(x=>x.Id=="StickyNotes").Open!(); return Application.Current.Windows.Cast<Window>().Single(x=>x.GetType()==noteType); }
        TextBox Editor(Window w)=>(TextBox)noteType.GetField("editor",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(w)!;
        Task Move(Window w)=>(Task)noteType.GetMethod("MoveToTodo",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(w,null)!;
        try {
            var character=(CharacterWindow)Application.Current.MainWindow;
            var work=System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
            var center=new System.Drawing.Point(work.Left+work.Width/2,work.Top+work.Height/2);
            foreach(var id in new[]{"Todos","StickyNotes"}) {
                var radial=new RadialMenuWindow(character,()=>{},()=>{},center); radial.Open(); await Task.Delay(50);
                Click((Button)radial.FindName("Category_Schedule")); Click((Button)radial.FindName("Feature_"+id));
                var opened=Application.Current.Windows.Cast<Window>().Single(w=>id=="Todos"?w is PersonalOrganizerWindow:w.GetType()==noteType);
                if(opened is PersonalOrganizerWindow t) { await t.Ready; await CloseTodo(t); } else opened.Close();
                Check(!radial.IsVisible&&!opened.IsVisible,"radial dispatches "+id);
                var linear=new LinearMenuWindow(character,()=>{},()=>{},center); linear.Open(); await Task.Delay(50);
                Click((Button)linear.FindName("Category_Schedule")); Click((Button)linear.FindName("Feature_"+id));
                opened=Application.Current.Windows.Cast<Window>().Single(w=>id=="Todos"?w is PersonalOrganizerWindow:w.GetType()==noteType);
                if(opened is PersonalOrganizerWindow t2) { await t2.Ready; await CloseTodo(t2); } else opened.Close();
                Check(!linear.IsVisible&&!opened.IsVisible,"linear dispatches "+id);
                var tray=typeof(App).GetField("tray",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(Application.Current)!;
                var menu=(System.Windows.Forms.ContextMenuStrip)tray.GetType().GetField("menu",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(tray)!;
                ((System.Windows.Forms.ToolStripMenuItem)menu.Items["Category_Schedule"]!).DropDownItems["Feature_"+id]!.PerformClick();
                opened=Application.Current.Windows.Cast<Window>().Single(w=>id=="Todos"?w is PersonalOrganizerWindow:w.GetType()==noteType);
                Check(opened.IsVisible,"tray dispatches "+id);
                if(opened is PersonalOrganizerWindow t3) { await t3.Ready; await CloseTodo(t3); } else opened.Close();
            }
            todo=await OpenTodo(); Entry(todo,0).Text="첫 번째 할 일"; Entry(todo,1).Text="두 번째 할 일";
            Click((Button)Line(todo,0).Children[0]);
            Check(Entry(todo,0).TextDecorations?.Count>0,"checked Todo is struck through in same window");
            Click((Button)Line(todo,0).Children[2]);
            var picker=Visuals<DatePicker>(todo).First(); picker.SelectedDate=new DateTime(2026,10,15);
            await todo.PersistAsync();
            Check((await store.LoadAsync()).Items[0].DueDate==new DateTime(2026,10,15),"T17 UI date-only due persists without time conversion");
            ClickNamed(todo,"기한 지우기"); await todo.PersistAsync();
            Check((await store.LoadAsync()).Items[0].DueDate is null,"T17 UI clears date-only due");
            picker.SelectedDate=new DateTime(2026,10,15);
            var timed=Visuals<CheckBox>(todo).First(x=>Equals(x.Content,"시간 지정")); timed.IsChecked=true;
            var clock=Visuals<TextBox>(todo).First(x=>x.MaxLength==5); clock.Text="15:00";
            var reminder=Visuals<CheckBox>(todo).First(x=>Equals(x.Content,"알림 켜기 (오늘 안내에도 포함)"));
            Check(reminder.IsChecked!=true,"T17 schedule UI keeps reminder off until explicitly selected");
            await todo.ReloadAsync();
            Check(clock.Text=="15:00"&&clock.IsVisible,"T17 schedule unapplied time survives automatic reload");
            var oldUnapplied=PersonalOrganizerWindow.ConfirmUnappliedSchedule;
            PersonalOrganizerWindow.ConfirmUnappliedSchedule=_=>false;
            try { Check(!await PersonalOrganizerWindow.FlushForShutdownAsync()&&todo.IsVisible,"T17 schedule exit can cancel discarding unapplied edits"); }
            finally { PersonalOrganizerWindow.ConfirmUnappliedSchedule=oldUnapplied; }
            reminder.IsChecked=true; ClickNamed(todo,"시간·알림 적용"); await todo.PersistAsync();
            var scheduled=(await store.LoadAsync()).Items[0];
            Check(scheduled.DueAt is not null&&scheduled.ReminderEnabled&&scheduled.RemindAt==scheduled.DueAt.Value.AddMinutes(-10),"T17 schedule UI applies local time and ten-minute reminder");
            clock.Text="99:99"; ClickNamed(todo,"시간·알림 적용"); await todo.PersistAsync();
            Check((await store.LoadAsync()).Items[0].DueAt==scheduled.DueAt,"T17 schedule UI rejects malformed time without changing saved schedule");
            clock.Text="15:00"; Visuals<ComboBox>(todo).First(x=>x.Items.Count==2).SelectedIndex=1;
            ClickNamed(todo,"시간·알림 적용"); await todo.PersistAsync();
            Check((await store.LoadAsync()).Items[0].RemindAt==scheduled.DueAt,"T17 schedule UI selects on-time reminder");
            await Preview(todo,Environment.GetEnvironmentVariable("DESKTOP_AGENT_TODO_PREVIEW") is string schedulePath?schedulePath+".schedule.png":null);
            ClickNamed(todo,"기한 지우기"); await todo.PersistAsync();
            Check((await store.LoadAsync()).Items[0].DueAt is null&&!(await store.LoadAsync()).Items[0].ReminderEnabled,"T17 schedule UI clear removes time and reminder together");
            timed.IsChecked=true; clock.Text="16:00";
            PersonalOrganizerWindow.ConfirmUnappliedSchedule=_=>true;
            try {
                Check(await PersonalOrganizerWindow.FlushForShutdownAsync(),"T17 schedule explicit discard allows exit preparation");
                todo.UpdateLayout();
                Check(Visuals<CheckBox>(todo).First(x=>Equals(x.Content,"시간 지정")).IsChecked!=true&&(await store.LoadAsync()).Items[0].DueAt is null,
                    "T17 schedule discarded draft resets controls without saving it");
            } finally { PersonalOrganizerWindow.ConfirmUnappliedSchedule=oldUnapplied; }
            Click((Button)Line(todo,0).Children[2]);
            await Task.Delay(450); Check((await store.LoadAsync()).Items.Count==2,"T17 edits automatically save in shared SQLite");
            await Preview(todo,Environment.GetEnvironmentVariable("DESKTOP_AGENT_TODO_PREVIEW"));
            await CloseTodo(todo); todo=await OpenTodo();
            Check(Entry(todo,0).Text=="첫 번째 할 일","Todo reloads persisted content after reopening");
            PersonalOrganizerWindow.OpenTodos(); Check(Application.Current.Windows.OfType<PersonalOrganizerWindow>().Count()==1,"repeated Todo open reuses one editor");
            await todo.ReloadAsync();
            ClickNamed(todo,"보관"); await todo.PersistAsync(); ClickNamed(todo,"보관함"); todo.UpdateLayout();
            Check(Entry(todo,0).Text=="첫 번째 할 일","T17 archive separates completed task from active list");
            await Preview(todo,Environment.GetEnvironmentVariable("DESKTOP_AGENT_TODO_PREVIEW") is string p?p+".archive.png":null);
            ClickNamed(todo,"목록으로 이동"); await todo.PersistAsync(); ClickNamed(todo,"목록");
            todo.UpdateLayout();
            Visuals<CheckBox>(todo).First(x=>Equals(x.Content,"시간 지정")).IsChecked=true;
            PersonalOrganizerWindow.ConfirmUnappliedSchedule=_=>true;
            try { Click((Button)Line(todo,0).Children[3]); }
            finally { PersonalOrganizerWindow.ConfirmUnappliedSchedule=oldUnapplied; }
            await todo.PersistAsync();
            Check(Entry(todo,0).Text=="두 번째 할 일","T17 schedule trash after discarding a draft removes the active row");
            ClickNamed(todo,"휴지통"); todo.UpdateLayout();
            Check(Entry(todo,0).Text=="첫 번째 할 일","T17 deletion retains content in trash");
            await Preview(todo,Environment.GetEnvironmentVariable("DESKTOP_AGENT_TODO_PREVIEW") is string q?q+".trash.png":null);
            ClickNamed(todo,"목록으로 복원"); await todo.PersistAsync(); ClickNamed(todo,"목록");
            Check((await store.LoadAsync()).Items.Count==2&&!((await store.LoadAsync()).Items[0].Deleted),"T17 restore keeps original task identity and count");
            var note=Note(); Editor(note).Text="  \n "; await Move(note);
            Check(note.IsVisible&&(await store.LoadAsync()).Items.Count==2,"T30 empty transfer keeps note and store unchanged");
            Editor(note).Text="첫 줄\n두 번째 줄"; Entry(todo,0).Text="아직 저장 대기 중인 수정"; await Move(note);
            Check(!note.IsVisible&&(await store.LoadAsync()).Items.Count==3&&Entry(todo,0).Text=="아직 저장 대기 중인 수정","T17 note transfer flushes pending edits and preserves multiline text");
            var before=(await store.LoadAsync()).Version;
            store.BeforeCommit=()=>throw new IOException("isolated write failure");
            Entry(todo,0).Text="실패 후 복구할 편집";
            Check(!await PersonalOrganizerWindow.FlushForShutdownAsync(),"T17 shutdown preparation rejects unsaved write failure");
            todo.Close(); await Task.Delay(100);
            Check(todo.IsVisible&&Entry(todo,0).Text=="실패 후 복구할 편집"&&errors>0,"T17 failed close preserves editor");
            note=Note(); Editor(note).Text="실패 시 남아 있는 메모"; await Move(note);
            Check(note.IsVisible&&Editor(note).Text=="실패 시 남아 있는 메모"&&(await store.LoadAsync()).Version==before,"failed note transfer preserves note and database");
            store.BeforeCommit=null; await Move(note);
            Check(!note.IsVisible&&(await store.LoadAsync()).Items.Count==4,"retry stores note exactly once after recovery");
            Entry(todo,0).Text="종료 전 마지막 편집";
            Check(await PersonalOrganizerWindow.FlushForShutdownAsync()&&(await store.LoadAsync()).Items[0].Title=="종료 전 마지막 편집","T17 shutdown preparation waits for last edit commit");
            var stale=await store.LoadAsync();
            var external=System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.List<TodoItem>>(System.Text.Json.JsonSerializer.Serialize(stale.Items))!;
            external[0].Title="다른 창에서 저장"; await store.SaveAsync(stale,external);
            Entry(todo,0).Text="덮어쓰면 안 되는 로컬 편집";
            Check(!await todo.PersistAsync()&&Entry(todo,0).Text=="덮어쓰면 안 되는 로컬 편집","T17 UI conflict preserves local edit");
            await todo.ReloadAsync(true);
            Check(Entry(todo,0).Text=="다른 창에서 저장","T17 explicit reload recovers latest committed version");
            var transferId=Guid.NewGuid();
            await PersonalOrganizerWindow.AppendNoteAsync("중복 방지",transferId);
            await PersonalOrganizerWindow.AppendNoteAsync("중복 방지",transferId);
            Check((await store.LoadAsync()).Items.Count(x=>x.Id==transferId)==1,"T17 repeated memo transfer ID commits once");
            await CloseTodo(todo); todo=null;
            Check(!File.Exists(Path.Combine(root,"todos.json")),"T17 new writes do not recreate legacy JSON");
        } finally {
            store.BeforeCommit=null;
            if(todo is not null) await CloseTodo(todo);
            foreach(var note in Application.Current.Windows.Cast<Window>().Where(x=>x.GetType()==noteType).ToArray()) note.Close();
            PersonalOrganizerWindow.CreateStore=oldFactory; PersonalOrganizerWindow.ReportError=oldError;
            PersonalOrganizerWindow.ConfirmReload=oldConfirm; noteError.SetValue(null,oldNoteError);
        }
    }
    private static void Check(bool passed,string message) { if(!passed) throw new InvalidOperationException(message); Console.WriteLine("PASS: "+message); }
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
        var bar = ((DockPanel)paper.Child).Children.OfType<DockPanel>().Single(x => x.Children.OfType<StackPanel>().Any());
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
        var secondBar = ((DockPanel)((Border)type.GetField("paper", flags)!.GetValue(second)!).Child).Children.OfType<DockPanel>().Single(x => x.Children.OfType<StackPanel>().Any());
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
        reopened.Close();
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
