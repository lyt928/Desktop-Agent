using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent;
using DesktopAgent.Appearance;
using DesktopAgent.Features;
using DesktopAgent.Features.Calendar;
using DesktopAgent.Features.Timer;

internal static class AppearanceTests
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct NativePoint {public int X,Y;}
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(NativePoint point);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window,uint flags);
    private static int checks;
    internal static int RestartCheck(string path,string expected)
    {
        var app=new Application();int result=1;
        app.Dispatcher.InvokeAsync(async()=> {try {await AppTheme.LoadAsync(path);result=AppTheme.Current.Id==expected?0:1;}finally{app.Shutdown(result);}});
        app.Run();return result;
    }
    private static void Check(bool value,string message) {if(!value)throw new InvalidOperationException("Appearance: "+message);Console.WriteLine("PASS appearance · "+message);checks++;}
    private static IEnumerable<T> Elements<T>(DependencyObject root) where T:DependencyObject {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is T item)yield return item;foreach(var nested in Elements<T>(child))yield return nested;}
    }
    private static async Task Paint(Window window,string path) {
        await window.Dispatcher.InvokeAsync(()=>window.UpdateLayout(),System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var roles=AppTheme.Current.Tokens.Keys.Select(k=>(Brush)AppTheme.Brush(k[2..])).ToArray();
        foreach(var element in Elements<FrameworkElement>(window)) {
            if(element.TemplatedParent is not null||element.Tag as string is "ThemeSwatch" or "ThemeSurface")continue;
            var properties=element switch {
                Control=>new[]{Control.BackgroundProperty,Control.ForegroundProperty,Control.BorderBrushProperty},
                TextBlock=>new[]{TextBlock.ForegroundProperty},Border=>new[]{Border.BackgroundProperty,Border.BorderBrushProperty},
                Panel=>new[]{Panel.BackgroundProperty},_=>Array.Empty<DependencyProperty>()};
            foreach(var property in properties)
                if(element.ReadLocalValue(property) is SolidColorBrush brush&&brush.Color.A>0&&!roles.Any(role=>ReferenceEquals(role,brush)))
                    throw new InvalidOperationException($"Legacy local paint in {window.Title}: {element.GetType().Name}.{property.Name}={brush.Color}");
        }
        Check(true,"current source paint without legacy colors: "+window.Title);
        var content=(FrameworkElement)window.Content;
        var bitmap=new RenderTargetBitmap(Math.Max(1,(int)Math.Ceiling(window.ActualWidth)),Math.Max(1,(int)Math.Ceiling(window.ActualHeight)),96,96,PixelFormats.Pbgra32);
        bitmap.Render(content);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var output=File.Create(path);encoder.Save(output);
    }
    public static async Task RunAsync(CharacterWindow character)
    {
        var root=Path.Combine(Path.GetTempPath(),"DesktopAgent-Appearance-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        string output=Environment.GetEnvironmentVariable("DESKTOP_AGENT_APPEARANCE_PREVIEW")??root;Directory.CreateDirectory(output);
        string path=Path.Combine(root,"appearance.json");
        await AppTheme.LoadAsync(path);
        Check(AppTheme.Current.Id==AppTheme.DefaultId&&!AppTheme.HasSavedSelection,"missing settings defaults safely without claiming a saved choice");
        var settings=new SettingsWindow(character,()=>{});settings.Show();await Task.Delay(100);
        Console.WriteLine($"Appearance environment: Windows {Environment.OSVersion.Version}; work {SystemParameters.WorkArea}; DPI {VisualTreeHelper.GetDpi(settings).DpiScaleX}/{VisualTreeHelper.GetDpi(settings).DpiScaleY}");
        Check(Elements<RadioButton>(settings).Count()==8,"settings exposes eight named native choices");
        Check(AppTheme.Font.GetTypefaces().Any(t=>t.TryGetGlyphTypeface(out var glyph)&&glyph.FontUri.OriginalString.Contains("PretendardVariable",StringComparison.OrdinalIgnoreCase)&&glyph.CharacterToGlyphMap.ContainsKey('한')),"bundled Pretendard resource contains Korean glyphs without system-font fallback");
        var input=new TextBox {Text="입력 보존 · 한글 123"};var sample=new ProductWindow {Title="테마 연결 확인",Width=420,Height=250,Content=input};sample.Show();input.Focus();
        var held=AppTheme.Brush("ink");
        foreach(var palette in AppTheme.Palettes) {
            await AppTheme.SaveAsync(palette.Id);
            Check(AppTheme.Current.Id==palette.Id&&input.Text=="입력 보존 · 한글 123"&&ReferenceEquals(held,AppTheme.Brush("ink")),palette.Id+" updates live roles without replacing input");
            await AppTheme.LoadAsync(path);Check(AppTheme.Current.Id==palette.Id,palette.Id+" reloads from disk");
            Check(Elements<RadioButton>(settings).Count(r=>r.IsChecked==true)==1,"exactly one selected radio after external update");
        }
        var start=new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) {UseShellExecute=false,CreateNoWindow=true};start.ArgumentList.Add("--theme-check");start.ArgumentList.Add(path);start.ArgumentList.Add("midnight-gold");
        using(var process=System.Diagnostics.Process.Start(start)!) {await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));Check(process.ExitCode==0,"a separate application process restores the saved theme");}
        await File.WriteAllTextAsync(path,"{\"themeId\":\"removed-theme\"}");await AppTheme.LoadAsync(path);Check(AppTheme.Current.Id==AppTheme.DefaultId,"unknown theme falls back");
        await File.WriteAllTextAsync(path,"broken {");await AppTheme.LoadAsync(path);Check(AppTheme.Current.Id==AppTheme.DefaultId,"malformed settings falls back");
        string blocker=Path.Combine(root,"blocked");await File.WriteAllTextAsync(blocker,"file");await AppTheme.LoadAsync(Path.Combine(blocker,"appearance.json"));
        bool failed=false;try {await AppTheme.SaveAsync("cranberry");}catch(IOException){failed=true;}
        Check(failed&&AppTheme.Current.Id==AppTheme.DefaultId,"failed write preserves selected and persisted state");
        await AppTheme.LoadAsync(path);await AppTheme.SaveAsync("winter-lavender");
        await Paint(settings,Path.Combine(output,"native-settings.png"));await Paint(sample,Path.Combine(output,"native-input.png"));
        sample.Close();settings.Close();
        var isolatedTodos=new DesktopAgent.Features.Todos.TodoStore(((App)Application.Current).WorkItems,Path.Combine(root,"legacy-todos.json"));
        PersonalOrganizerWindow.CreateStore=()=>isolatedTodos;
        var seed=await isolatedTodos.LoadAsync();
        await isolatedTodos.SaveAsync(seed,new List<DesktopAgent.Features.Todos.TodoItem> {
            new(){Title="발표 자료 마지막으로 확인하기",DueDate=DateTime.Today},
            new(){Title="읽어둔 문서 정리하기"},new(){Title="금요일 회의 메모 남기기"},new(){Title="프로젝트 참고 파일 살펴보기",Completed=true}
        });
        PersonalOrganizerWindow.OpenTodos();var todo=Application.Current.Windows.OfType<PersonalOrganizerWindow>().Single();await todo.Ready;
        await Paint(todo,Path.Combine(output,"native-todo.png"));await todo.PersistAsync();todo.Close();
        var calendar=new CalendarWindow(((App)Application.Current).WorkItems,character);calendar.Show();await Task.Delay(150);await Paint(calendar,Path.Combine(output,"native-calendar.png"));calendar.Close();
        var editor=new CalendarEventEditorWindow(null);editor.Show();await Paint(editor,Path.Combine(output,"native-event-editor.png"));editor.Close();
        var timer=new TimerWindow();timer.Show();await Paint(timer,Path.Combine(output,"native-timer.png"));timer.Close();
        var city=new DesktopAgent.Views.CityInputDialog();city.Show();await Paint(city,Path.Combine(output,"native-city.png"));city.Close();
        var weather=new WeatherWindow("서울",new List<WeatherModel>{new(){Date="10.18 일",Condition="맑음",TempRange="12° / 21°"},new(){Date="10.19 월",Condition="구름 많음",TempRange="11° / 19°"}});weather.Show();await Paint(weather,Path.Combine(output,"native-weather.png"));weather.Close();
        var subtitle=new DesktopAgent.Views.SubtitleWindow();subtitle.Show();await Paint(subtitle,Path.Combine(output,"native-subtitle.png"));subtitle.Close();
        DesktopAgent.Features.StickyNotes.StickyNoteWindow.OpenNew();var note=Application.Current.Windows.OfType<DesktopAgent.Features.StickyNotes.StickyNoteWindow>().Single();await Paint(note,Path.Combine(output,"native-note.png"));note.Close();
        // A real native transition, followed by interruption and the reduced-motion path.
        AppTheme.MotionOverride=false;settings=new SettingsWindow(character,()=>{});settings.Show();
        Check(settings.Opacity==0&&GenieMotion.IsPreparing(settings),"native first show is gated before its live frame can flash");
        await Task.Delay(50);GenieMotion.Stop(settings);
        GenieMotion.From(character.PointToScreen(new Point(character.ActualWidth/2,character.ActualHeight/2)));GenieMotion.Open(settings);
        Check(GenieMotion.ActiveCount>0&&settings.Opacity<.02,"native genie starts from an actual screen anchor");
        var middle=settings.PointToScreen(new Point(settings.ActualWidth/2,settings.ActualHeight/2));
        Check(GetAncestor(WindowFromPoint(new NativePoint {X=(int)middle.X,Y=(int)middle.Y}),2)==new System.Windows.Interop.WindowInteropHelper(settings).Handle,"live native window remains hit-testable during its visual transition");
        var backdrop=typeof(ProductWindow).GetField("backdrop",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(settings);
        var source=(System.Windows.Interop.HwndSource?)backdrop?.GetType().GetField("backdropSource",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(backdrop);
        if(source is not null)Check(!IsWindowVisible(source.Handle),"native backdrop stays hidden while the window unfolds");
        await Task.Delay(160);var transition=Application.Current.Windows.Cast<Window>().FirstOrDefault(w=>w.Title=="Desktop Agent · 창 전환");
        Check(transition is not null,"native mesh transition has a visible overlay");
        if(transition is not null){
            var viewport=Elements<System.Windows.Controls.Viewport3D>(transition).Single();
            var geometry=(System.Windows.Media.Media3D.GeometryModel3D)((System.Windows.Media.Media3D.ModelVisual3D)viewport.Children[0]).Content;
            var texture=(BitmapSource)((ImageBrush)((System.Windows.Media.Media3D.EmissiveMaterial)geometry.Material).Brush).ImageSource;
            var pixel=new byte[4];texture.CopyPixels(new Int32Rect(texture.PixelWidth/2,texture.PixelHeight/2,1,1),pixel,4,0);
            Check(pixel[3]>=250&&transition.Opacity==1,"genie carries a dense surface without an extra opacity fade");
            texture.CopyPixels(new Int32Rect(0,0,1,1),pixel,4,0);Check(pixel[3]==0,"dense genie retains transparent rounded outer corners");
        }
        if(transition is not null)await Paint(transition,Path.Combine(output,"native-genie-mid.png"));
        GenieMotion.Stop(settings);Check(GenieMotion.ActiveCount==0&&settings.Opacity==1,"interruption restores live window and removes overlay");
        if(source is not null)Check(IsWindowVisible(source.Handle),"native backdrop returns with the restored live window");
        double originalLeft=character.Left;character.Left+=70;
        var visibleAnchor=character.PointToScreen(new Point(character.ActualWidth/2,character.ActualHeight/2));
        settings.Close();Check(!settings.IsVisible&&GenieMotion.ActiveCount>0,"accepted close keeps only the reverse visual overlay");
        Check(GenieMotion.LastAnchor is Point closeAnchor&&(closeAnchor-visibleAnchor).Length<1,"closing returns to the character's current visible position rather than the vanished menu icon");
        await Task.Delay(600);Check(GenieMotion.ActiveCount==0,"reverse transition releases its overlay");character.Left=originalLeft;
        var unrenderable=new ProductWindow {Width=160,Height=100,Opacity=.7};unrenderable.Show();
        await Task.Delay(3200);
        Check(!GenieMotion.IsPreparing(unrenderable)&&unrenderable.Opacity==.7,"unrenderable entrance expires safely and restores the requested live opacity");
        unrenderable.Close();
        Check(typeof(App).Assembly.GetType("DesktopAgent.RadialMenuWindow") is null&&typeof(App).Assembly.GetType("DesktopAgent.LinearMenuWindow") is null,"retired menu implementations are absent from the shipped application");
        AppTheme.MotionOverride=true;settings=new SettingsWindow(character,()=>{});settings.Show();GenieMotion.Open(settings);Check(GenieMotion.ActiveCount==0,"reduced motion has no animated overlay");settings.Close();
        Console.WriteLine($"Appearance checks: {checks}; evidence: {output}");
    }
    public static async Task ExtraAsync(CharacterWindow character)
    {
        string root=Path.Combine(Path.GetTempPath(),"DesktopAgent-Appearance-Extra-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        string output=Environment.GetEnvironmentVariable("DESKTOP_AGENT_APPEARANCE_PREVIEW")??root;Directory.CreateDirectory(output);
        await AppTheme.LoadAsync(Path.Combine(root,"appearance.json"));await AppTheme.SaveAsync("winter-lavender");
        var chat=new DesktopAgent.Features.Chat.ChatWindow(()=>DesktopAgent.Features.Chat.ChatSession.CreateAsync(Path.Combine(root,"chat")),workItems:((App)Application.Current).WorkItems);chat.Show();await chat.Ready;chat.Input.Text="내일 오후 3시에 디자인 회의";await Paint(chat,Path.Combine(output,"native-chat.png"));chat.Close();
        var extraction=await new DesktopAgent.Features.ScheduleAutomation.LocalRuleExtractor().ExtractAsync(new DesktopAgent.Features.ScheduleAutomation.EventExtractionRequest("내일 오후 3시에 디자인 회의",DateTimeOffset.Now,"Asia/Seoul",Guid.NewGuid().ToString("N")));
        var review=new DesktopAgent.Features.ScheduleAutomation.ScheduleReviewWindow(new DesktopAgent.Features.ScheduleAutomation.ScheduleRegistration(extraction,((App)Application.Current).WorkItems));review.Show();await Paint(review,Path.Combine(output,"native-schedule-review.png"));review.Close();
        var recording=new DesktopAgent.Features.Recording.RecordingWindow(new DesktopAgent.Features.Recording.RecordingStore(Path.Combine(root,"recordings")),enumerateDevices:()=>Array.Empty<DesktopAgent.Features.Recording.RecordingDevice>());recording.Show();await recording.InitializeAsync();await Paint(recording,Path.Combine(output,"native-recording.png"));recording.Shutdown();
        var storage=new DesktopAgent.Features.FileOrganization.StorageWindow(new DesktopAgent.Features.FileOrganization.StorageSession());storage.Show();await storage.WebReady.WaitAsync(TimeSpan.FromSeconds(25));await Task.Delay(200);
        using(var stream=File.Create(Path.Combine(output,"native-storage.png")))await storage.CaptureAsync(stream);
        foreach(var palette in AppTheme.Palettes) {
            await AppTheme.SaveAsync(palette.Id);await Task.Delay(40);
            Check(await storage.EvaluateScriptAsync("document.documentElement.dataset.theme")==System.Text.Json.JsonSerializer.Serialize(palette.Id),"web storage receives "+palette.Id);
        }
        storage.AllowClose=true;storage.Close();
        await AppTheme.SaveAsync("winter-lavender");
        using var client=new DesktopAgent.Features.News.GNewsClient();
        await using var service=new DesktopAgent.Features.News.NewsService(new DesktopAgent.Features.News.NewsStore(Path.Combine(root,"news.json")),client,()=>Task.FromResult<string?>(null));
        var news=new DesktopAgent.Features.News.NewsWindow(service,Path.Combine(root,"news-profile"));news.Show();await news.Ready.WaitAsync(TimeSpan.FromSeconds(25));await Task.Delay(100);using(var stream=File.Create(Path.Combine(output,"native-news.png")))await news.CaptureAsync(stream);Check(await news.EvaluateScriptAsync("document.documentElement.dataset.theme")=="\"winter-lavender\"","news receives same stored theme");news.Close();
        var menu=new GlassMenuWindow(character,()=>{},()=>{},new System.Drawing.Point(700,500),profile:Path.Combine(root,"menu-profile"));await menu.PrepareAsync();menu.Open();await Task.Delay(450);
        using(var stream=File.Create(Path.Combine(output,"native-menu.png")))await menu.CaptureAsync(stream);
        Check(await menu.EvaluateScriptAsync("document.documentElement.dataset.theme")=="\"winter-lavender\"","menu receives same stored theme");menu.Close();
    }
    public static async Task ControlsAsync(CharacterWindow character)
    {
        var root=Path.Combine(Path.GetTempPath(),"DesktopAgent-Appearance-Controls-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        string output=Environment.GetEnvironmentVariable("DESKTOP_AGENT_APPEARANCE_PREVIEW")??root;Directory.CreateDirectory(output);
        await AppTheme.LoadAsync(Path.Combine(root,"appearance.json"));await AppTheme.SaveAsync("winter-lavender");
        var picker=new ThemedDatePicker {SelectedDate=DateTime.Today,Margin=new Thickness(12)};
        var combo=new ComboBox {ItemsSource=new[]{"첫 번째","두 번째","세 번째"},SelectedIndex=0,Margin=new Thickness(12)};
        var layout=new StackPanel();layout.Children.Add(picker);layout.Children.Add(combo);
        var probe=new ProductWindow {Title="입력 컨트롤 확인",Width=380,Height=250,Content=layout};probe.Show();await Task.Delay(50);
        picker.IsDropDownOpen=true;await Task.Delay(50);
        var popup=(System.Windows.Controls.Primitives.Popup)picker.Template.FindName("PART_Popup",picker);
        Check(popup.IsOpen&&popup.Child is System.Windows.Controls.Calendar,"themed date picker opens its native calendar");
        var calendar=(System.Windows.Controls.Calendar)popup.Child;calendar.UpdateLayout();
        Check(calendar.Background==AppTheme.Brush("solid")&&calendar.Foreground==AppTheme.Brush("ink"),"calendar popup uses the application material and ink");
        var bitmap=new RenderTargetBitmap(Math.Max(1,(int)Math.Ceiling(calendar.ActualWidth)),Math.Max(1,(int)Math.Ceiling(calendar.ActualHeight)),96,96,PixelFormats.Pbgra32);bitmap.Render(calendar);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var stream=File.Create(Path.Combine(output,"native-date-popup.png")))encoder.Save(stream);
        calendar.SelectedDate=DateTime.Today.AddDays(2);picker.IsDropDownOpen=false;
        Check(picker.SelectedDate==DateTime.Today.AddDays(2),"calendar selection updates the date field");
        var later=new ThemedDatePicker {Margin=new Thickness(12)};layout.Children.Add(later);await Task.Delay(30);later.IsDropDownOpen=true;await Task.Delay(40);
        var laterCalendar=(System.Windows.Controls.Calendar)((System.Windows.Controls.Primitives.Popup)later.Template.FindName("PART_Popup",later)).Child;
        Check(laterCalendar.Background==AppTheme.Brush("solid"),"date fields created after opening retain the common popup theme");later.IsDropDownOpen=false;
        combo.IsDropDownOpen=true;await Task.Delay(30);Check(((System.Windows.Controls.Primitives.Popup)combo.Template.FindName("PART_Popup",combo)).IsOpen,"themed choice list opens");combo.SelectedIndex=1;combo.IsDropDownOpen=false;
        Check(Equals(combo.SelectedItem,"두 번째"),"choice selection survives template replacement");probe.Close();
        var timer=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromMilliseconds(60)};
        timer.Tick+=async(_,_)=> {
            var dialog=Application.Current.Windows.OfType<ProductWindow>().FirstOrDefault(w=>w.Title=="확인 팝업 검사");if(dialog is null)return;timer.Stop();
            Check(Elements<Button>(dialog).Single(b=>Equals(b.Content,"아니요")).IsDefault,"destructive confirmation preserves its safe default");
            await Paint(dialog,Path.Combine(output,"native-confirmation.png"));Elements<Button>(dialog).Single(b=>Equals(b.Content,"아니요")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        timer.Start();var answer=ProductDialog.Show(character,"이 작업을 진행할까요? 취소하면 현재 자료를 유지합니다.","확인 팝업 검사",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No);timer.Stop();Check(answer==MessageBoxResult.No,"confirmation result keeps cancel semantics");
        var settings=new SettingsWindow(character,()=>{}){Width=380,Height=500};settings.Show();await Paint(settings,Path.Combine(output,"native-settings-narrow.png"));Check(settings.ActualWidth==380&&Elements<RadioButton>(settings).Count()==8,"narrow desktop settings keeps all theme choices available");settings.Close();
        AppTheme.MotionOverride=false;
        var actualMenu=await MenuTests.OpenMenuAsync();
        var sourceBox=System.Text.Json.JsonSerializer.Deserialize<double[]>(await actualMenu.EvaluateScriptAsync("(()=>{const b=document.getElementById('settings'),r=(b.querySelector('svg')||b).getBoundingClientRect();b.focus();b.click();return [r.x+r.width/2,r.y+r.height/2]})()"))!;
        var clickedAnchor=actualMenu.PointToScreen(new Point(sourceBox[0],sourceBox[1]));

        var anchorDeadline=DateTime.UtcNow.AddSeconds(4);
        while((GenieMotion.ActiveCount==0||!Application.Current.Windows.OfType<SettingsWindow>().Any(w=>w.IsVisible))&&DateTime.UtcNow<anchorDeadline)await Task.Delay(10);
        var actualSettings=Application.Current.Windows.OfType<SettingsWindow>().Single(w=>w.IsVisible);
        Check(GenieMotion.LastAnchor is Point actualAnchor&&(actualAnchor-clickedAnchor).Length<2, $"actual current menu click supplies the displayed icon's screen position (expected {clickedAnchor}; actual {GenieMotion.LastAnchor})");
        var actualOverlay=Application.Current.Windows.Cast<Window>().Single(w=>w.Title=="Desktop Agent · 창 전환");
        Check(Elements<Image>(actualOverlay).Any(i=>i.Source is BitmapSource),"actual clicked icon remains visible at the genie origin");
        await Paint(actualOverlay,Path.Combine(output,"native-menu-genie-origin.png"));
        GenieMotion.Stop(actualSettings);actualSettings.Close();await Task.Delay(600);
        var storage=new DesktopAgent.Features.FileOrganization.StorageWindow(new DesktopAgent.Features.FileOrganization.StorageSession());storage.Show();await storage.WebReady.WaitAsync(TimeSpan.FromSeconds(25));
        var deadline=DateTime.UtcNow.AddSeconds(3);while(GenieMotion.ActiveCount==0&&DateTime.UtcNow<deadline)await Task.Delay(15);
        Check(GenieMotion.ActiveCount>0,"actual WebView content opens through the native genie");GenieMotion.Stop(storage);
        await AppTheme.SaveAsync("cashmere");Check(GenieMotion.ActiveCount==0,"theme change clears a web transition");
        await Task.Delay(150);storage.AllowClose=true;storage.Close();Check(GenieMotion.ActiveCount>0,"web window closes with a reverse transition in its updated theme");await Task.Delay(600);Check(GenieMotion.ActiveCount==0,"web window close releases transition resources");AppTheme.MotionOverride=true;
    }
}
