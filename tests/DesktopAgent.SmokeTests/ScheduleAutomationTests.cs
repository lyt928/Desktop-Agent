using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Navigation;
using DesktopAgent.Common.Notifications;
using DesktopAgent.Common.Services;
using DesktopAgent.Features.Chat;
using DesktopAgent.Features.ScheduleAutomation;

internal static class ScheduleAutomationTests
{
    private static void Check(bool value,string label) { if(!value) throw new Exception("Schedule: "+label); Console.WriteLine("PASS Schedule: "+label); }
    private static ScheduleDraft Draft()=>new("합성 회의",null,null,"Asia/Seoul",new[]{"start","end"},AiRequestIds.Create(DateTimeOffset.UtcNow));
    public static async Task RunAsync()
    {
        var root=Path.Combine(Path.GetTempPath(),"DesktopAgent-T24-"+Guid.NewGuid());
        var provider=new LocalProvider(Path.Combine(root,"events.db")); await provider.InitializeAsync();
        var registration=new ScheduleRegistration(Draft(),provider);
        Check((await provider.ListAsync()).Count==0,"draft does not write an event");
        Check(!await registration.SaveAsync("합성","",""),"missing dates blocked");
        Check(!await registration.SaveAsync("합성","2026-10-12 16:00","2026-10-12 15:00"),"reversed dates blocked");
        Check(!await registration.SaveAsync("","2026-10-12 15:00","2026-10-12 16:00"),"blank title blocked");
        Check(!await registration.SaveAsync("합성","2026-02-30 15:00","2026-10-12 16:00"),"invalid date blocked");
        Check(!await new ScheduleRegistration(Draft() with {TimeZone="UTC"},provider).SaveAsync("합성","2026-10-12 15:00","2026-10-12 16:00"),"unsupported timezone not silently converted");
        registration.Cancel(); Check(!await registration.SaveAsync("합성","2026-10-12 15:00","2026-10-12 16:00")&&(await provider.ListAsync()).Count==0,"cancel never writes");
        var fault=new FaultProvider(provider); var draft=Draft(); registration=new ScheduleRegistration(draft,fault);
        fault.FailBefore=true;
        Check(!await registration.SaveAsync("편집한 합성 회의","2026-10-12 15:00","2026-10-12 16:00")&&!registration.Saved&&(await provider.ListAsync()).Count==0,"failed write never reports success");
        fault.FailBefore=false; fault.FailAfter=true;
        Check(!await registration.SaveAsync("무시할 변경","",""),"ambiguous committed write remains unconfirmed");
        Check((await provider.ListAsync()).Count==1,"ambiguous failure actually committed once");
        Check(await registration.SaveAsync("무시할 변경","","")&&registration.Saved&&(await provider.ListAsync()).Count==1,"retry verifies same frozen record without duplication");
        Check(await registration.SaveAsync("합성","","")&&(await provider.ListAsync()).Count==1,"repeated successful registration is idempotent");
        var stored=(await provider.GetAsync(registration.Id))!;
        Check(stored.Title=="편집한 합성 회의"&&stored.Body is null&&stored.Source==WorkItemSource.Chat&&stored.Status==WorkItemStatus.Confirmed,"only approved fields stored, no original input");
        Check(stored.StartAt==new DateTimeOffset(2026,10,12,6,0,0,TimeSpan.Zero)&&stored.RemindAt==stored.StartAt.Value.AddMinutes(-10),"Seoul instant and ten minute reminder");
        var decisions=new NotificationDecisionService(TimeZoneInfo.FindSystemTimeZoneById("Asia/Seoul"));
        Check(decisions.Evaluate(new[]{stored},stored.RemindAt!.Value).Any(x=>x.ShouldDisplay)&&!decisions.Evaluate(new[]{stored},stored.RemindAt.Value.AddSeconds(-1)).Any(),"existing notification contract consumes saved event");
        Check((await new LocalProvider(Path.Combine(root,"events.db")).GetAsync(stored.Id))?.Title==stored.Title,"new connection preserves saved event");
        var collision=new ScheduleRegistration(draft,provider);
        Check(!await collision.SaveAsync("다른 합성","2026-10-12 15:00","2026-10-12 16:00")&&(await provider.GetAsync(stored.Id))?.Title==stored.Title,"ID conflict cannot overwrite an existing event");
        var gate=new FaultProvider(provider){Hold=true}; var concurrent=new ScheduleRegistration(Draft(),gate);
        var first=concurrent.SaveAsync("합성 동시","2026-10-13 15:00","2026-10-13 16:00"); await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(!await concurrent.SaveAsync("합성 동시","2026-10-13 15:00","2026-10-13 16:00"),"concurrent double click blocked"); concurrent.Cancel(); Check(!concurrent.Cancelled,"in-flight commit cannot be misreported as cancelled"); gate.Release.SetResult(); Check(await first,"in-flight commit completes");
        var menu=FeatureCatalog.Groups.SelectMany(g=>g.Entries).Single(x=>x.Id=="ScheduleAutomation"); Check(menu.CanOpen,"schedule mock menu connected"); menu.Open!();
        var chat=Application.Current.Windows.OfType<ChatWindow>().Single(); await chat.Ready;
        chat.Input.Text=FixedMockAiProvider.ExactSchedule; await chat.SendAsync("schedule.draft");
        // Raise the actual confirmation button, exercising the app callback and window ownership.
        Buttons(chat).Single(b=>Equals(b.Content,"초안 확인")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var review=Application.Current.Windows.OfType<ScheduleReviewWindow>().Single();
        review.TitleInput.Text="UI 합성 일정"; review.StartInput.Text="2026-10-14 10:00"; review.EndInput.Text="2026-10-14 10:30";
        review.UpdateLayout(); var preview=Environment.GetEnvironmentVariable("DESKTOP_AGENT_SCHEDULE_PREVIEW");
        if(preview is not null) { var bmp=new RenderTargetBitmap((int)review.ActualWidth,(int)review.ActualHeight,96,96,PixelFormats.Pbgra32); bmp.Render(review); var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bmp)); using var stream=File.Create(preview); png.Save(stream); }
        Check(await ((App)Application.Current).WorkItems.GetAsync(review.Registration.Id) is null,"WPF edit still pending until explicit registration");
        await review.SaveAsync();
        Check(review.Registration.Saved&&(await ((App)Application.Current).WorkItems.GetAsync(review.Registration.Id))?.Title=="UI 합성 일정","WPF approval saves edited event");
        var eventId=review.Registration.Id; review.Close();
        await chat.ClearAsync(); Check(await ((App)Application.Current).WorkItems.GetAsync(eventId) is not null,"deleting chat preserves confirmed calendar event");
        chat.Close(); await ((App)Application.Current).WorkItems.DeleteAsync(eventId);
    }
    private static IEnumerable<Button> Buttons(DependencyObject node) { for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++) { var child=VisualTreeHelper.GetChild(node,i); if(child is Button b) yield return b; foreach(var nested in Buttons(child)) yield return nested; } }
    private sealed class FaultProvider(IWorkItemProvider inner) : IWorkItemProvider
    {
        public bool FailBefore,FailAfter,Hold;
        public TaskCompletionSource Entered { get; }=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; }=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task InitializeAsync(CancellationToken cancellationToken=default)=>inner.InitializeAsync(cancellationToken);
        public Task<IReadOnlyList<WorkItem>> ListAsync(WorkItemQuery? query=null,CancellationToken cancellationToken=default)=>inner.ListAsync(query,cancellationToken);
        public Task<WorkItem?> GetAsync(Guid id,CancellationToken cancellationToken=default)=>inner.GetAsync(id,cancellationToken);
        public Task<bool> UpdateAsync(WorkItem item,CancellationToken cancellationToken=default)=>inner.UpdateAsync(item,cancellationToken);
        public Task<bool> DeleteAsync(Guid id,CancellationToken cancellationToken=default)=>inner.DeleteAsync(id,cancellationToken);
        public async Task CreateAsync(WorkItem item,CancellationToken cancellationToken=default) {
            if(FailBefore) throw new IOException("synthetic before commit");
            if(Hold) { Entered.TrySetResult(); await Release.Task; }
            await inner.CreateAsync(item,cancellationToken);
            if(FailAfter) throw new IOException("synthetic after commit");
        }
    }
}
