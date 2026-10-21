using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent.Features.Recording;
using NAudio.Wave;

internal static class RecordingWorkspaceTests
{
    private sealed class Input : IRecordingInput
    {
        public WaveFormat Format => new(16000,16,1);
        public event Action<byte[],int>? Data;
        public event Action<Exception?>? Stopped;
        public void Start() { }
        public void Feed() => Data?.Invoke(new byte[32000],32000);
        public void Stop() => Stopped?.Invoke(null);
        public void Dispose() { }
    }
    private static T Field<T>(RecordingWindow window,string name)=>RecordingTests.Field<T>(window,name);
    private static void Click(RecordingWindow window,string name)=>Field<Button>(window,name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Check(bool pass,string text)
    { if(!pass)throw new InvalidOperationException("Recording workspace: "+text);Console.WriteLine("PASS recording workspace: "+text); }
    private static async Task Settled(RecordingWindow window)
    { for(int n=0;n<200&&(Field<bool>(window,"busy")||Field<bool>(window,"loadingResult"));n++)await Task.Delay(20);Check(!Field<bool>(window,"busy")&&!Field<bool>(window,"loadingResult"),"selection and actions finish");await Task.Delay(60);window.UpdateLayout(); }
    private static void Select(RecordingWindow window,string id)
    {
        var list=Field<ListBox>(window,"recordings");
        list.SelectedItem=list.Items.Cast<object>().Single(r=>((RecordingInfo)r.GetType().GetProperty("Info")!.GetValue(r)!).Id==id);
    }
    private static string SelectedId(RecordingWindow window)
    {var row=Field<ListBox>(window,"recordings").SelectedItem;return ((RecordingInfo)row.GetType().GetProperty("Info")!.GetValue(row)!).Id;}
    private static void Capture(RecordingWindow window,string name)
    {
        window.UpdateLayout();var bitmap=new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth),(int)Math.Ceiling(window.ActualHeight),96,96,PixelFormats.Pbgra32);bitmap.Render(window);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output=File.Create(Path.Combine(AppContext.BaseDirectory,name));png.Save(output);
    }
    public static async Task RunAsync()
    {
        string root=Path.Combine(Path.GetTempPath(),"DesktopAgent-RecordingWorkspace-"+Guid.NewGuid().ToString("N"));
        var store=new RecordingStore(root);var empty=store.CreateFixture();var saved=store.CreateFixture();
        var segments=Enumerable.Range(0,8).Select(i=>new TranscriptSegment(saved.Id+":"+i,i*.5,(i+1)*.5,
            new[]{"이번 회의에서는 다음 주 출시를 앞두고 준비 상황을 확인했습니다. 화면 구성과 사용자가 처음 만나는 안내 문구를 함께 검토했습니다.","녹음 파일과 회의 기록은 각 회의에 연결해 보관하고, 중요한 결정은 요약에서 먼저 확인할 수 있게 정리하기로 했습니다.","디자인 시안은 금요일까지 검토하고 남은 수정 사항은 담당자가 확인한 뒤 공유하기로 했습니다.","다음 회의에서는 검토 결과를 확인하고 출시 일정을 최종 확정합니다. 결정되지 않은 부분은 별도로 표시해 두겠습니다."}[i%4])).ToArray();
        var summary=new[]{new SummaryItem("회의 기록은 회의별로 모아 보관합니다. 사용자가 기록을 선택하면 핵심 내용을 먼저 읽고, 필요할 때 전체 전사와 원문 근거를 확인할 수 있게 합니다.",[segments[0].Id,segments[1].Id]),new SummaryItem("디자인 시안은 금요일까지 검토합니다. 담당자는 남은 수정 사항을 확인한 뒤 공유하고, 다음 회의에서 출시 일정을 최종 확정합니다.",[segments[2].Id,segments[3].Id]),new SummaryItem("아직 결정되지 않은 항목은 확정 사항과 구분합니다. 요약에서 언급한 내용은 해당 녹음 구간으로 돌아가 확인할 수 있어야 합니다.",[segments[4].Id,segments[5].Id])};
        var result=new RecordingResult(saved.Id,saved.Sha256!,segments,summary);
        store.SaveProcessing(saved.Id,new(1,saved.Sha256!,"saved-transcript","saved-summary","summarized",DateTimeOffset.UtcNow.AddDays(30),result));
        string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(store.AudioPath(saved.Id))));
        int sends=0;var processor=new RecordingProcessor(store,(_,_)=>{sends++;throw new InvalidOperationException("No sender expected");});
        var input=new Input();var window=new RecordingWindow(store,_=>input,()=>[new("fixture-device","합성 마이크")],confirmChange:_=>true,processor:processor);
        window.ScheduleRequested=_=>Task.CompletedTask;
        try
        {
            window.Show();await window.InitializeAsync();await Settled(window);
            Select(window,saved.Id);await Settled(window);
            Check(sends==0&&Field<RecordingResult>(window,"transcript").Summary.Length==3,"selection automatically reopens durable summary without a request");
            Check(RecordingTests.Nodes<TextBox>(Field<StackPanel>(window,"results")).All(t=>t.IsReadOnly)&&Field<StackPanel>(window,"diagnostics").Visibility==Visibility.Collapsed,"results are selectable reading text and developer actions stay hidden");
            Check(Field<TextBlock>(window,"retention").Text.Contains("결과 보관"),"saved-result retention is visible next to the reading area");
            var disclosure=RecordingTests.Nodes<Expander>(Field<StackPanel>(window,"results")).First();
            var disclosurePeer=new System.Windows.Automation.Peers.ExpanderAutomationPeer(disclosure);
            var disclosurePattern=(System.Windows.Automation.Provider.IExpandCollapseProvider)disclosurePeer.GetPattern(System.Windows.Automation.Peers.PatternInterface.ExpandCollapse);
            disclosurePattern.Expand();window.UpdateLayout();
            Check(disclosure.IsExpanded&&RecordingTests.Nodes<Button>(disclosure).All(b=>b.IsVisible),"accessible disclosure reveals evidence playback and schedule actions");
            Capture(window,"recording-ux-summary.png");
            Click(window,"transcriptTab");await Settled(window);
            Check(RecordingTests.Nodes<TextBox>(Field<StackPanel>(window,"results")).Count()==8&&RecordingTests.Scroller(window).ScrollableHeight>0,"transcript has readable paragraphs and an independent scroll area");
            Capture(window,"recording-ux-transcript.png");
            var actions=RecordingTests.Nodes<TextBox>(Field<StackPanel>(window,"results")).First().ContextMenu.Items.OfType<MenuItem>();
            Check(actions.Any(x=>Equals(x.Header,"이 전사 문장으로 일정 초안")),"transcript context menu retains schedule handoff");
            window.Width=620;window.Height=540;Click(window,"summaryTab");await Settled(window);
            foreach(string name in new[]{"start","process","summaryTab","transcriptTab","play","copy"})
            {
                var button=Field<Button>(window,name);if(!button.IsVisible)continue;
                var bounds=button.TransformToAncestor(window).TransformBounds(new Rect(button.RenderSize));
                Check(bounds.Left>=0&&bounds.Right<=window.ActualWidth&&bounds.Bottom<=window.ActualHeight,"small-window action remains within the window: "+name);
            }
            Capture(window,"recording-ux-small.png");
            Select(window,empty.Id);await Settled(window);await window.PrepareAiAsync(false);await Settled(window);
            Check(sends==0&&Field<Border>(window,"consent").Visibility==Visibility.Visible,"processing opens an inline, unsent consent step");
            Capture(window,"recording-ux-consent.png");
            Select(window,saved.Id);await Settled(window);
            Check(Field<Border>(window,"consent").Visibility==Visibility.Collapsed&&Field<RecordingInfo?>(window,"approvedRecording") is null,"switching recordings invalidates the pending consent");
            Click(window,"refresh");await Settled(window);
            Check(SelectedId(window)==saved.Id&&Field<RecordingResult>(window,"transcript").RecordingId==saved.Id,"refresh preserves the selected meeting and reloads its saved result");
            Field<CheckBox>(window,"trashView").IsChecked=true;await Settled(window);
            window.Width=960;window.Height=742;Click(window,"start");await Settled(window);input.Feed();await Task.Delay(300);
            Check(Field<CheckBox>(window,"trashView").IsChecked==false,"starting a meeting from trash returns to the saved-recording library");
            Check(window.Session.Active&&Field<Button>(window,"start").Visibility==Visibility.Collapsed&&Field<Button>(window,"stop").IsVisible,"recording uses the same primary-action location for stop and save");
            Capture(window,"recording-ux-active.png");
            string discardedId=window.Session.CurrentId!;int beforeDiscard=store.List().Length;
            window.Width=620;window.Height=540;Click(window,"discardRecording");await Settled(window);
            Check(window.Session.Active&&Field<StackPanel>(window,"discardPrompt").IsVisible,"discard preview leaves recording active until explicitly confirmed");
            Capture(window,"recording-discard-confirm.png");
            RecordingTests.Nodes<Button>(window).Single(b=>Equals(b.Content,"계속 녹음")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Settled(window);
            Check(window.Session.Active&&Field<StackPanel>(window,"discardPrompt").Visibility==Visibility.Collapsed,"discard preview can return to the active recording");
            Click(window,"discardRecording");await Settled(window);Click(window,"confirmDiscard");await Settled(window);
            Check(!window.Session.Active&&!Directory.Exists(Path.Combine(root,discardedId))&&store.List().Length==beforeDiscard-1,"confirmed UI discard leaves no saved recording or source file");
            input=new Input();window.Width=960;window.Height=742;Click(window,"start");await Settled(window);input.Feed();
            Click(window,"stop");await Settled(window);
            Check(!window.Session.Active&&SelectedId(window)==window.Session.CurrentId,"stopping selects the newly saved recording automatically");
            Select(window,empty.Id);await Settled(window);
            var list=Field<ListBox>(window,"recordings");
            object target=list.Items.Cast<object>().Single(r=>((RecordingInfo)r.GetType().GetProperty("Info")!.GetValue(r)!).Id==saved.Id);
            list.ScrollIntoView(target);window.UpdateLayout();
            var container=(ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(target);
            var point=container.TransformToAncestor(window).Transform(new Point(container.ActualWidth/2,container.ActualHeight/2));
            await RightClickAsync(window,point);await Settled(window);
            var menu=Field<ContextMenu>(window,"recordingMenu");var delete=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"삭제"));
            Check(menu.IsOpen&&delete.IsVisible&&delete.IsEnabled&&SelectedId(window)==saved.Id,"real Windows right-click opens delete for the row under the pointer");
            CaptureMenu(menu,"recording-delete-menu.png");
            Select(window,empty.Id);await Settled(window);delete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));await Settled(window);
            Check(store.Read(saved.Id).DeletedAt is null&&store.Read(empty.Id).DeletedAt is null,"a stale context menu cannot delete a different selection");menu.IsOpen=false;
            Check(!window.PrepareRecordingContext(list,false),"blank library space never targets the previous selection for deletion");
            window.PrepareRecordingContext(container,false);await Settled(window);menu.PlacementTarget=list;menu.IsOpen=true;await Task.Delay(50);
            delete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));menu.IsOpen=false;await Settled(window);
            Check(store.Read(saved.Id).DeletedAt is not null&&store.Read(empty.Id).DeletedAt is null,"context delete moves only the requested recording to trash");
            Field<CheckBox>(window,"trashView").IsChecked=true;await Settled(window);
            Check(window.PrepareRecordingContext(list,true),"keyboard context menu uses the selected trash record");menu.IsOpen=true;await Task.Delay(50);
            var restore=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"복원"));
            Check(restore.IsVisible&&delete.Visibility==Visibility.Collapsed,"trash context menu exposes restore instead of another delete");
            restore.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));menu.IsOpen=false;await Settled(window);
            Check(store.Read(saved.Id).DeletedAt is null,"context restore returns the original recording to the library");
            Check(sends==0&&hash==Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(store.AudioPath(saved.Id)))),"navigation, recording and previews preserve existing originals without network sends");
        }
        finally {await window.ShutdownAsync();}
        var reopened=new RecordingWindow(new RecordingStore(root),enumerateDevices:()=>[],processor:processor);
        try {reopened.Show();await reopened.InitializeAsync();Select(reopened,saved.Id);await Settled(reopened);Check(Field<RecordingResult>(reopened,"transcript").Summary.Length==3&&sends==0,"a new window automatically displays the saved meeting result");}
        finally {await reopened.ShutdownAsync();}
        string full=Path.GetFullPath(root);
        if(!full.StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(full).StartsWith("DesktopAgent-RecordingWorkspace-"))throw new IOException("Unsafe fixture cleanup");
        Directory.Delete(full,true);
    }

    private static void CaptureMenu(ContextMenu menu,string name)
    {
        menu.UpdateLayout();var bitmap=new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth),(int)Math.Ceiling(menu.ActualHeight),96,96,PixelFormats.Pbgra32);bitmap.Render(menu);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using var output=File.Create(Path.Combine(AppContext.BaseDirectory,name));png.Save(output);
    }
    private static async Task RightClickAsync(Window window,Point point)
    {
        GetCursorPos(out var previous);bool topmost=window.Topmost;IntPtr handle=new System.Windows.Interop.WindowInteropHelper(window).Handle;
        try
        {
            window.Topmost=true;window.Activate();await Task.Delay(150);var screen=window.PointToScreen(point);
            await Task.Run(()=>{
                Move(screen);Thread.Sleep(80);
                if(GetAncestor(WindowFromPoint(new NativePoint{X=(int)screen.X,Y=(int)screen.Y}),2)!=handle)throw new InvalidOperationException("Right-click target is not the isolated recording window");
                Mouse(8);Thread.Sleep(60);Mouse(16);
            });await Task.Delay(150);
        }
        finally {Mouse(16);Move(new Point(previous.X,previous.Y));window.Topmost=topmost;}
    }
    private static void Move(Point point)
    {
        int x=GetSystemMetrics(76),y=GetSystemMetrics(77),width=GetSystemMetrics(78),height=GetSystemMetrics(79);
        var value=new NativeInput{Type=0,Data=new NativeInputUnion{Mouse=new NativeMouse{X=(int)Math.Round((point.X-x)*65535/(width-1)),Y=(int)Math.Round((point.Y-y)*65535/(height-1)),Flags=0x8000|0x4000|1}}};
        if(SendInput(1,[value],Marshal.SizeOf<NativeInput>())!=1)throw new InvalidOperationException("Native mouse move unavailable");
    }
    private static void Mouse(uint flags)
    {var value=new NativeInput{Type=0,Data=new NativeInputUnion{Mouse=new NativeMouse{Flags=flags}}};if(SendInput(1,[value],Marshal.SizeOf<NativeInput>())!=1)throw new InvalidOperationException("Native mouse button unavailable");}
    [StructLayout(LayoutKind.Sequential)]private struct NativePoint{public int X,Y;}
    [StructLayout(LayoutKind.Sequential)]private struct NativeMouse{public int X,Y;public uint Data,Flags,Time;public UIntPtr Extra;}
    [StructLayout(LayoutKind.Explicit)]private struct NativeInputUnion{[FieldOffset(0)]public NativeMouse Mouse;}
    [StructLayout(LayoutKind.Sequential)]private struct NativeInput{public uint Type;public NativeInputUnion Data;}
    [DllImport("user32.dll")]private static extern uint SendInput(uint count,NativeInput[] input,int size);
    [DllImport("user32.dll")]private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")]private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")]private static extern IntPtr WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")]private static extern IntPtr GetAncestor(IntPtr window,uint flags);
}
