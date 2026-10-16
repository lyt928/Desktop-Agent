using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopAgent;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Notifications;
using DesktopAgent.Features.Todos;
using Microsoft.Data.Sqlite;

internal static class TodoScheduleTests
{
    private static List<TodoItem> Copy(TodoSnapshot s) => JsonSerializer.Deserialize<List<TodoItem>>(JsonSerializer.Serialize(s.Items))!;
    public static async Task RunAsync()
    {
        Check(TodoTitleSchedule.TryParse("2026 10월 14일 산학협력 중간고사 대비", out var parsedDate, out var parsedTime)
            && parsedDate == new DateTime(2026, 10, 14) && parsedTime is null, "Todo title recognizes a date without inventing a time");
        Check(TodoTitleSchedule.TryParse("2026년 10월 14일 오후 3시 30분 산학협력 중간고사 대비", out parsedDate, out parsedTime)
            && parsedDate == new DateTime(2026, 10, 14) && parsedTime == "15:30", "Todo title recognizes Korean date and time");
        Check(TodoTitleSchedule.TryParse("2026-10-14 15:30 산학협력 중간고사 대비", out parsedDate, out parsedTime)
            && parsedTime == "15:30", "Todo title recognizes numeric date and time");
        Check(!TodoTitleSchedule.TryParse("2026년 2월 30일 잘못된 날짜", out _, out _), "invalid calendar date is not scheduled");
        Check(!TodoTitleSchedule.TryParse("2026년 10월 14일 25:00 잘못된 시간", out _, out _), "invalid title time is not treated as date-only");
        var fromTitle = new TodoItem { Title = "2026년 10월 14일 오후 3시 산학협력 중간고사 대비" };
        TodoTitleSchedule.ApplyIfUnchanged(fromTitle, string.Empty);
        Check(fromTitle.DueAt is not null && fromTitle.Title.Contains("2026년 10월 14일"), "title schedule preserves the original Todo text");
        string oldTitle = fromTitle.Title;
        fromTitle.Title = "2026년 10월 15일 오후 4시 산학협력 중간고사 대비";
        TodoTitleSchedule.ApplyIfUnchanged(fromTitle, oldTitle);
        Check(TimeZoneInfo.ConvertTime(fromTitle.DueAt!.Value, TimeZoneInfo.Local).DateTime == new DateTime(2026, 10, 15, 16, 0, 0), "editing an automatic title updates its deadline");
        oldTitle = fromTitle.Title;
        fromTitle.Title = "산학협력 중간고사 대비";
        TodoTitleSchedule.ApplyIfUnchanged(fromTitle, oldTitle);
        Check(fromTitle.DueAt is null && fromTitle.DueDate is null, "removing an automatic date clears its deadline");
        var root=Path.Combine(Path.GetTempPath(),"DesktopAgent-T17-Schedule-"+Guid.NewGuid()); Directory.CreateDirectory(root);
        var provider=new LocalProvider(Path.Combine(root,"events.db"));
        var store=new TodoStore(provider,Path.Combine(root,"absent.json"));
        var zone=TimeZoneInfo.FindSystemTimeZoneById("Korea Standard Time");
        var todo=new TodoItem { Title="보고서 제출" };
        TodoSchedule.Apply(todo,new DateTime(2026,10,12),"15:00",false,10,zone);
        Check(todo.DueAt==new DateTimeOffset(2026,10,12,6,0,0,TimeSpan.Zero)&&!todo.ReminderEnabled,"time entry preserves actual instant with reminder off by default");
        var initial=await store.LoadAsync(); var saved=await store.SaveAsync(initial,new(){todo});
        var decisions=new NotificationDecisionService(zone); var before=todo.DueAt!.Value.AddMinutes(-10).AddSeconds(-1);
        Check(decisions.Evaluate(await provider.ListAsync(),todo.DueAt.Value,true).All(x=>!x.ShouldDisplay),"disabled timed Todo creates neither reminder nor briefing content");
        var edit=Copy(saved); TodoSchedule.Apply(edit[0],new DateTime(2026,10,12),"15:00",true,10,zone);
        saved=await store.SaveAsync(saved,edit);
        Check(decisions.Evaluate(await provider.ListAsync(),before).Count==0,"ten-minute reminder does not fire early");
        var due=decisions.Evaluate(await provider.ListAsync(),before.AddSeconds(1));
        Check(due.Count==1&&due[0].Key.ScheduledForUtc==todo.DueAt.Value.AddMinutes(-10),"ten-minute reminder becomes eligible at exact boundary");
        Check(decisions.Evaluate(await provider.ListAsync(),todo.DueAt.Value,true).Any(x=>x.Key.Kind==NotificationKind.MorningBriefing&&x.Details.Contains(todo.Title)),"enabled Todo is included in today's briefing");
        var restart=await new TodoStore(new LocalProvider(provider.DatabasePath),Path.Combine(root,"absent.json")).LoadAsync();
        Check(restart.Items[0].DueAt==todo.DueAt&&restart.Items[0].TimeZoneId==zone.Id&&restart.Items[0].ReminderEnabled,"provider reopen preserves time zone and explicit reminder choice");
        var utcDecisions=new NotificationDecisionService(TimeZoneInfo.Utc);
        Check(utcDecisions.Evaluate(await provider.ListAsync(),before.AddSeconds(1)).Single().Key==due.Single().Key,"different display time zone keeps actual alarm instant and duplicate key");
        var eastern=TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        var unchanged=JsonSerializer.Serialize(edit[0]);
        Reject(()=>TodoSchedule.Apply(edit[0],new DateTime(2026,3,8),"02:30",true,10,eastern),"DST missing local time is rejected");
        Reject(()=>TodoSchedule.Apply(edit[0],new DateTime(2026,11,1),"01:30",true,10,eastern),"DST ambiguous local time is rejected");
        Reject(()=>TodoSchedule.Apply(edit[0],null,"15:00",true,10,zone),"time without date is rejected");
        Reject(()=>TodoSchedule.Apply(edit[0],new DateTime(2026,10,12),"25:00",true,10,zone),"invalid clock input is rejected");
        Check(JsonSerializer.Serialize(edit[0])==unchanged,"invalid schedule leaves previously committed values intact");
        await provider.RecordNotificationsAsync(due.Select(x=>x.Key));
        edit=Copy(saved); edit[0].Completed=true; saved=await store.SaveAsync(saved,edit);
        Check(decisions.Evaluate(await provider.ListAsync(),todo.DueAt.Value).Count==0,"completed Todo is excluded from new reminders");
        edit=Copy(saved); edit[0].Completed=false; edit[0].Archived=true; saved=await store.SaveAsync(saved,edit);
        Check(decisions.Evaluate(await provider.ListAsync(),todo.DueAt.Value).Count==0,"archived Todo is excluded from new reminders");
        edit=Copy(saved); edit[0].Archived=false; edit[0].Deleted=true; saved=await store.SaveAsync(saved,edit);
        Check(decisions.Evaluate(await provider.ListAsync(),todo.DueAt.Value).Count==0,"trashed Todo is excluded from new reminders");
        edit=Copy(saved); edit[0].Deleted=false; saved=await store.SaveAsync(saved,edit);
        Check((await new LocalProvider(provider.DatabasePath).RecordNotificationsAsync(decisions.Evaluate(await provider.ListAsync(),todo.DueAt.Value).Select(x=>x.Key))).Count==0,"restore and restart do not replay an already recorded reservation");
        edit=Copy(saved); TodoSchedule.Apply(edit[0],new DateTime(2026,10,12),"15:00",true,0,zone); saved=await store.SaveAsync(saved,edit);
        Check(decisions.Evaluate(await provider.ListAsync(),todo.DueAt.Value.AddSeconds(-1)).Count==0,"on-time reminder waits until due instant");
        var onTime=decisions.Evaluate(await provider.ListAsync(),todo.DueAt.Value);
        Check((await provider.RecordNotificationsAsync(onTime.Select(x=>x.Key))).Count==1,"changed reminder time creates a new reservation");
        edit=Copy(saved); TodoSchedule.Apply(edit[0],new DateTime(2026,10,12),"15:00",false,0,zone); saved=await store.SaveAsync(saved,edit);
        Check(decisions.Evaluate(await provider.ListAsync(),todo.DueAt.Value).Count==0,"explicit off cancels future reminder candidates");
        var timedQuery=await provider.ListAsync(new WorkItemQuery { Type=WorkItemType.Todo,StartDate=new DateOnly(2026,10,12),EndDateExclusive=new DateOnly(2026,10,13),TimeZoneId=zone.Id });
        Check(timedQuery.Count==1,"calendar contract queries timed Todo in local day without adding calendar UI");
        edit=Copy(saved); TodoSchedule.Apply(edit[0],new DateTime(2026,10,12),null,false,10,zone); saved=await store.SaveAsync(saved,edit);
        Check(saved.Items[0].DueDate==new DateTime(2026,10,12)&&saved.Items[0].DueAt is null&&saved.Items[0].RemindAt is null,"date-only conversion removes time and reminder");
        Check((await provider.ListAsync(new WorkItemQuery { Type=WorkItemType.Todo,StartDate=new DateOnly(2026,10,12),EndDateExclusive=new DateOnly(2026,10,13),TimeZoneId=zone.Id })).Count==1,"calendar contract queries date-only Todo without UTC date drift");
        await CheckActualDelivery();
    }

    private static async Task CheckActualDelivery()
    {
        var app=(App)Application.Current; var character=(CharacterWindow)app.MainWindow;
        var service=(LocalNotificationService)typeof(App).GetField("notifications",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(app)!;
        var root=Path.Combine(Path.GetTempPath(),"DesktopAgent-T17-Delivery-"+Guid.NewGuid());
        var store=new TodoStore(app.WorkItems,Path.Combine(root,"absent.json"));
        var snapshot=await store.LoadAsync(); var values=Copy(snapshot);
        var items=new[]{new TodoItem { Title="놓친 보고서 제출" },new TodoItem { Title="놓친 자료 확인" }};
        var now=DateTimeOffset.UtcNow;
        foreach(var item in items) { item.DueAt=now.AddMinutes(-1); item.RemindAt=now.AddMinutes(-11); item.TimeZoneId=TimeZoneInfo.Utc.Id; item.ReminderEnabled=true; values.Add(item); }
        character.Hide();
        try {
            await store.SaveAsync(snapshot,values); service.RequestImmediateCheck(); await Task.Delay(200);
            using(var db=new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=app.WorkItems.DatabasePath }.ToString())) {
                db.Open(); using var command=db.CreateCommand(); command.CommandText="SELECT count(*) FROM notification_log WHERE item_id=$id"; command.Parameters.AddWithValue("$id",items[0].Id.ToString("D"));
                Check((long)command.ExecuteScalar()! == 0,"actual app does not record a delivered reminder while character hidden");
            }
            character.ToggleDoNotDisturb(); character.SetMode(DesktopAgent.Character.CompanionMode.Focus); character.Show();
            service.RequestImmediateCheck(); await Task.Delay(150);
            Check(!Bubbles().Any(),"actual app defers Todo batch during quiet and focus modes");
            character.ToggleDoNotDisturb(); await Task.Delay(100); Check(!Bubbles().Any(),"clearing quiet alone still defers during focus");
            character.SetMode(DesktopAgent.Character.CompanionMode.Normal);
            for(int i=0;i<80&&!Bubbles().Any();i++) await Task.Delay(25);
            var bubble=Bubbles().Single();
            Check(Text(bubble).Contains(items[0].Title)&&Text(bubble).Contains(items[1].Title),"actual WPF bubble groups missed incomplete Todos after suppression clears");
            FindButtons(bubble).Single(x=>Equals(x.Content,"닫기")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            service.RequestImmediateCheck(); await Task.Delay(200);
            Check(!Bubbles().Any(),"closing bubble and rechecking do not repeat delivered Todo reservations");
        } finally {
            if(character.DoNotDisturb) character.ToggleDoNotDisturb(); character.SetMode(DesktopAgent.Character.CompanionMode.Normal); character.Show();
            foreach(var bubble in Bubbles().ToArray()) bubble.Close();
            foreach(var item in items) await app.WorkItems.DeleteAsync(item.Id);
        }
    }
    private static IEnumerable<Window> Bubbles()=>Application.Current.Windows.Cast<Window>().Where(x=>x.Title=="Desktop Agent · 일정 알림");
    private static string Text(DependencyObject root) {
        var text=root is TextBlock block?block.Text:"";
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++) text+=Text(VisualTreeHelper.GetChild(root,i)); return text;
    }
    private static IEnumerable<Button> FindButtons(DependencyObject root) {
        if(root is Button b) yield return b;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++) foreach(var child in FindButtons(VisualTreeHelper.GetChild(root,i))) yield return child;
    }
    private static void Reject(Action action,string label) { bool rejected=false; try { action(); } catch(ArgumentException) { rejected=true; } Check(rejected,label); }
    private static void Check(bool passed,string label) { if(!passed) throw new Exception(label); Console.WriteLine("PASS: T17 schedule "+label); }
}
