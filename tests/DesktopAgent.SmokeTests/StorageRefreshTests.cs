using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent;
using DesktopAgent.Features.FileOrganization;

internal static class StorageRefreshTests
{
    public static int RestartCheck(string db)
    {
        var session = Load(db).GetAwaiter().GetResult();
        var result = session.RefreshAsync(new StorageScanner(), CancellationToken.None).GetAwaiter().GetResult();
        return !result.Cancelled && session.Items.Count > 0 && session.LastRefreshUtc is not null ? 0 : 2;
    }
    public static async Task RunAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "DesktopAgent-T09-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "originals")).FullName;
            string a = Directory.CreateDirectory(Path.Combine(source, "A")).FullName;
            string sub = Directory.CreateDirectory(Path.Combine(a, "하위")).FullName;
            string target = Directory.CreateDirectory(Path.Combine(source, "선택대상")).FullName;
            string pdf = Path.Combine(a, "강의.PDF"), word = Path.Combine(sub, "과제.docx"), excluded = Path.Combine(sub, "제외.pdf");
            File.WriteAllText(pdf, "lecture"); File.WriteAllText(word, "assignment"); File.WriteAllText(excluded, "excluded");
            string db = Path.Combine(root, "app", "storage.json");
            var scanner = new StorageScanner(); var session = await Load(db);
            await session.CreateCategoryAsync("공부"); await session.CreateCategoryAsync("업무");
            string study = session.Categories[0].Id, work = session.Categories[1].Id;
            var initial = await scanner.ScanAsync(new[] { a }, CancellationToken.None);
            await session.RegisterAsync(initial, new[] { a }, study); await session.RegisterAsync(initial, new[] { sub }, work);
            await session.RemoveCategoryAsync(session.Items.Single(i => i.Path == word), study);
            await session.UnregisterAsync(session.Items.Single(i => i.Path == excluded));
            string added = Path.Combine(sub, "추가.txt"); File.WriteAllText(added, "new"); File.AppendAllText(pdf, " modified");
            await Unchanged(source, async () => await session.RefreshAsync(scanner, CancellationToken.None));
            Check(session.Items.Single(i => i.Path == pdf).Size == new FileInfo(pdf).Length && session.Items.Any(i => i.Path == added), "refresh detects added descendant and changed metadata");
            Check(session.Query(work, "전체 파일").Any(i => i.Path == added) && !session.Query(study, "Word").Any(), "new children inherit category while per-item category exclusions persist");
            Check(!session.Items.Any(i => i.Path == excluded), "refresh does not resurrect unregistered descendant");
            var deterministic = session.Items.ToArray();
            await session.RefreshAsync(scanner, CancellationToken.None);
            Check(deterministic.SequenceEqual(session.Items), "unchanged repeated refresh yields deterministic deduplicated items");
            // Only this fixture code mutates originals, modelling external changes.
            string moved = Path.Combine(target, "이동-강의.PDF"); File.Move(pdf, moved); File.Delete(added);
            await Unchanged(source, async () => await session.RefreshAsync(scanner, CancellationToken.None));
            Check(session.Items.Single(i => i.Path == pdf) is { Accessible: false, IsDirectory: false } && !session.Items.Single(i => i.Path == added).Accessible, "moved and deleted originals retain old paths and confirmation-needed status");
            session = await Load(db);
            Check(session.LastRefreshUtc is not null && !session.Items.Single(i => i.Path == pdf).Accessible, "restart restores refresh time and unresolved paths");
            var original = session.Items.Single(i => i.Path == pdf);
            var before = File.ReadAllBytes(db);
            var plan = await session.PreviewRelinkAsync(original, moved, scanner, CancellationToken.None);
            Check(before.SequenceEqual(File.ReadAllBytes(db)) && plan.Summary.Contains(pdf) && plan.Summary.Contains(moved), "relink preview exposes both paths without mutating data");
            using (var cancelled = new CancellationTokenSource())
            { cancelled.Cancel(); await Failure(() => session.ConfirmRelinkAsync(plan, scanner, cancelled.Token)); }
            Check(before.SequenceEqual(File.ReadAllBytes(db)), "cancelled relink preserves durable links");
            await Unchanged(source, () => session.ConfirmRelinkAsync(plan, scanner, CancellationToken.None));
            Check(session.Query(study, "PDF").Single().Path == moved && !session.Items.Any(i => i.Path == pdf), "explicit selected file connection preserves effective classification");
            File.WriteAllText(pdf, "old path returned");
            await session.RefreshAsync(scanner, CancellationToken.None);
            Check(!session.Items.Any(i => i.Path == pdf), "old path cannot silently return after explicit reconnection");
            // Folder moves carry descendant direct registrations and exclusion scopes by relative path.
            string newA = Path.Combine(source, "새폴더"); Directory.Move(a, newA);
            await session.RefreshAsync(scanner, CancellationToken.None);
            Check(session.Items.Single(i => i.Path == a) is { IsDirectory: true, Accessible: false } && session.Items.Single(i => i.Path == word).Reason.Contains("미조회"), "missing parent keeps folder identity and does not infer child deletion");
            var folderPlan = await session.PreviewRelinkAsync(session.Items.Single(i => i.Path == a), newA, scanner, CancellationToken.None);
            await Unchanged(source, () => session.ConfirmRelinkAsync(folderPlan, scanner, CancellationToken.None));
            string newWord = Path.Combine(newA, "하위", "과제.docx"), newExcluded = Path.Combine(newA, "하위", "제외.pdf");
            Check(session.Query(work, "Word").Single().Path == newWord && !session.Query(study, "Word").Any(), "folder reconnection preserves separate descendant registration and category exclusions");
            await session.RefreshAsync(scanner, CancellationToken.None); session = await Load(db);
            Check(!session.Items.Any(i => i.Path == newExcluded) && session.Items.Any(i => i.Path == newWord), "mapped global exclusions survive folder relink, refresh and restart");
            await session.RegisterAsync(await scanner.ScanAsync(new[] { newExcluded }, CancellationToken.None), new[] { newExcluded });
            Check(session.Items.Any(i => i.Path == newExcluded), "explicit registration restores excluded material after reconnection");
            // Connect a missing item to an already registered target: reject unless merge is reviewed.
            File.Delete(moved); await session.RefreshAsync(scanner, CancellationToken.None);
            string other = Path.Combine(target, "existing.pdf"); File.WriteAllText(other, "existing target");
            await session.RegisterAsync(await scanner.ScanAsync(new[] { other }, CancellationToken.None), new[] { other }, work);
            var conflict = await session.PreviewRelinkAsync(session.Items.Single(i => i.Path == moved), other, scanner, CancellationToken.None);
            Check(conflict.Conflicts > 0 && conflict.Summary.Contains("업무") && conflict.Summary.Contains("공부"), "duplicate destination preview exposes source and destination category relationships");
            before = File.ReadAllBytes(db); await Failure(() => session.ConfirmRelinkAsync(conflict, scanner, CancellationToken.None));
            Check(before.SequenceEqual(File.ReadAllBytes(db)), "unapproved overlap cannot overwrite existing links");
            await Unchanged(source, () => session.ConfirmRelinkAsync(conflict, scanner, CancellationToken.None, true));
            Check(session.Query(study, "PDF").Any(i => i.Path == other) && session.Query(work, "PDF").Any(i => i.Path == other) && session.Items.Count(i => i.Path == other) == 1, "confirmed overlap preserves both classifications and a single visible item");
            await Boundaries(source, db, newA, newWord);
            await WindowChecks(source, db, newWord);
            await ObserverEquivalence(root, source, db);
            await InheritedExclusionRelink(source);
        }
        finally
        {
            string full = Path.GetFullPath(root);
            if (!full.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("DesktopAgent-T09-")) throw new InvalidOperationException("unsafe fixture cleanup");
            Directory.Delete(full, true);
        }
    }
    private static async Task Boundaries(string source, string db, string folder, string child)
    {
        var s = await Load(db); var scanner = new StorageScanner(); var old = s.Items.Single(i => i.Path == child);
        await Unchanged(source, async () => await s.RefreshAsync(new StorageScanner(new DeniedReader(folder)), CancellationToken.None));
        Check(s.Items.Single(i => i.Path == child) is { Accessible: false } denied && denied.Reason.Contains("미조회") && denied.Size == old.Size && denied.ModifiedUtc == old.ModifiedUtc, "denied ancestor preserves last child metadata with unqueried reason");
        await s.RefreshAsync(scanner, CancellationToken.None);
        Check(s.Items.Single(i => i.Path == child).Accessible, "restored access is recovered by explicit refresh");
        await s.RefreshAsync(new StorageScanner(new PartialReader(folder)), CancellationToken.None);
        Check(s.Items.Any(i => !i.Accessible && i.Reason.Contains("미조회")), "partial enumeration does not erase unobserved child information");
        await s.RefreshAsync(scanner, CancellationToken.None);
        await s.RefreshAsync(scanner, CancellationToken.None, 1);
        Check(s.Items.Count > 1 && s.Items.Any(i => i.Reason.Contains("조회 한도")), "scan limit preserves unqueried prior entries");
        await s.RefreshAsync(scanner, CancellationToken.None);
        byte[] good = File.ReadAllBytes(db);
        using var gate = new ManualResetEventSlim(); using var cts = new CancellationTokenSource();
        var refreshing = s.RefreshAsync(new StorageScanner(new SlowReader(folder, gate)), cts.Token);
        await Task.Delay(30); cts.Cancel(); gate.Set(); var cancelled = await refreshing;
        Check(cancelled.Cancelled && good.SequenceEqual(File.ReadAllBytes(db)), "mid-refresh cancellation leaves all committed data and timestamps unchanged");
        var failing = new StorageSession(new StorageRepository(db, () => throw new IOException("fixture commit failure"))); await failing.LoadAsync();
        await Failure(async () => await failing.RefreshAsync(scanner, CancellationToken.None));
        Check(good.SequenceEqual(File.ReadAllBytes(db)) && s.Items.SequenceEqual(failing.Items), "refresh save failure retains last memory and durable snapshot");
        string oldPath = Path.Combine(source, "old-for-stale.pdf"), newPath = Path.Combine(source, "new-for-stale.pdf");
        File.WriteAllText(oldPath, "old"); File.WriteAllText(newPath, "new");
        await s.RegisterAsync(await scanner.ScanAsync(new[] { oldPath }, CancellationToken.None), new[] { oldPath }); File.Delete(oldPath); await s.RefreshAsync(scanner, CancellationToken.None);
        var plan = await s.PreviewRelinkAsync(s.Items.Single(i => i.Path == oldPath), newPath, scanner, CancellationToken.None);
        File.AppendAllText(newPath, " changed after preview"); good = File.ReadAllBytes(db);
        await Failure(() => s.ConfirmRelinkAsync(plan, scanner, CancellationToken.None));
        Check(good.SequenceEqual(File.ReadAllBytes(db)), "changed destination invalidates relink preview before commit");
        plan = await s.PreviewRelinkAsync(s.Items.Single(i => i.Path == oldPath), newPath, scanner, CancellationToken.None);
        await s.CreateCategoryAsync("미리보기 이후 변경"); good = File.ReadAllBytes(db);
        await Failure(() => s.ConfirmRelinkAsync(plan, scanner, CancellationToken.None));
        Check(good.SequenceEqual(File.ReadAllBytes(db)), "stale registration revision cannot apply old connection preview");
        await Failure(() => s.PreviewRelinkAsync(s.Items.Single(i => i.Path == oldPath), source, scanner, CancellationToken.None));
        plan = await s.PreviewRelinkAsync(s.Items.Single(i => i.Path == oldPath), newPath, scanner, CancellationToken.None);
        var failedLink = new StorageSession(new StorageRepository(db, () => throw new IOException("relink fixture commit failure"))); await failedLink.LoadAsync();
        var failedPlan = await failedLink.PreviewRelinkAsync(failedLink.Items.Single(i => i.Path == oldPath), newPath, scanner, CancellationToken.None);
        await Failure(() => failedLink.ConfirmRelinkAsync(failedPlan, scanner, CancellationToken.None));
        Check(good.SequenceEqual(File.ReadAllBytes(db)) && failedLink.Items.Any(i => i.Path == oldPath), "relink save failure preserves original connection");
        await Unchanged(source, () => s.ConfirmRelinkAsync(plan, scanner, CancellationToken.None));
    }
    private static async Task WindowChecks(string source, string db, string word)
    {
        var s = await Load(db); var controller = new StorageController(s); var window = controller.Show(); await window.OpenRefresh;
        try
        {
            window.Hide(); string fresh = Path.Combine(Path.GetDirectoryName(word)!, "열때.txt"); File.WriteAllText(fresh, "new while hidden");
            await Task.Delay(50); Check(!s.Items.Any(i => i.Path == fresh), "closed warehouse has no watcher or background refresh");
            var same = controller.Show(); await same.OpenRefresh;
            Check(ReferenceEquals(window, same) && window.VisibleItems.Any(i => i.Path == fresh) && window.StatusText.Contains("조회 시점"), "opening existing warehouse refreshes new child and displays check time");
            File.Delete(fresh);
            ((Button)window.FindName("RefreshSources")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Until(() => !window.IsBusy);
            window.SelectItem(fresh);
            Check(window.VisibleItems.Single(i => i.Path == fresh).Reason.Length > 0 && ((Button)window.FindName("RelinkSource")).IsEnabled && !((Button)window.FindName("OpenOriginal")).IsEnabled, "real WPF missing item shows reason and offers explicit new-location action");
            Capture(window, "missing");
            string chosen = Path.Combine(source, "사용자선택.txt"); File.WriteAllText(chosen, "explicitly chosen");
            byte[] prior = File.ReadAllBytes(db);
            await window.PreviewRelinkAsync(s.Items.Single(i => i.Path == fresh), chosen);
            Check(window.PendingRelink?.Target == chosen && ((Button)window.FindName("ApplyRelink")).IsEnabled, "WPF explicit-path preview requires apply action");
            Capture(window, "relink");
            var slots = (ListBox)window.FindName("InventorySlots");
            var slot = (ListBoxItem)slots.ItemContainerGenerator.ContainerFromIndex(0);
            Check(slot.TransformToAncestor(window).TransformBounds(new Rect(0,0,slot.ActualWidth,slot.ActualHeight)).Width >= 60, "relink preview scroll layout keeps readable inventory cells");
            ((Button)window.FindName("CancelRelink")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(window.PendingRelink is null && prior.SequenceEqual(File.ReadAllBytes(db)), "WPF connection cancel preserves durable state");
            await window.PreviewRelinkAsync(s.Items.Single(i => i.Path == fresh), chosen);
            ((Button)window.FindName("ApplyRelink")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Until(() => !window.IsBusy);
            Check(window.PendingRelink is null && s.Items.Any(i => i.Path == chosen) && window.StatusText.Contains("연결 저장 완료"), "WPF apply completes only after selected connection is saved");
            await Unchanged(source, async () => await window.RefreshSourcesAsync());
            var restart = await Load(db); Check(restart.Items.Any(i => i.Path == chosen) && !restart.Items.Any(i => i.Path == fresh), "reconnected data and old-path exclusion survive restart");
            string restartDb = Path.Combine(Path.GetDirectoryName(db)!, "restart-check.json"); File.Copy(db, restartDb);
            await Unchanged(source, async () =>
            {
                var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
                start.ArgumentList.Add("--storage-refresh-check"); start.ArgumentList.Add(restartDb);
                using var process = Process.Start(start)!; await process.WaitForExitAsync();
                Check(process.ExitCode == 0, "fresh process loads stored registrations and runs offline refresh");
            });
            Check((await Load(restartDb)).Items.Any(i => i.Path == chosen) && !(await Load(restartDb)).Items.Any(i => i.Path == fresh), "separate process restart preserves explicit connection and old-path exclusion");
        }
        finally { controller.Shutdown(); }
    }
    private static async Task ObserverEquivalence(string root, string source, string db)
    {
        StorageItem[]? baseline = null;
        foreach (bool effects in new[] { false, true })
        {
            string copy = Path.Combine(root, effects ? "with-effects.json" : "without-effects.json"); File.Copy(db, copy);
            var s = await Load(copy); var feedback = new StorageFeedback(); CharacterWindow? pet = null;
            if (effects) { pet = new CharacterWindow(); pet.Show(); await pet.AssetLoad; pet.ConnectStorageFeedback(feedback); }
            var window = new StorageWindow(s, feedback: feedback); window.Show();
            try { await Unchanged(source, () => window.RefreshSourcesAsync()); baseline ??= s.Items.ToArray(); Check(baseline.SequenceEqual(s.Items), "T08 observer presence does not change refresh results"); }
            finally { window.AllowClose = true; window.Close(); pet?.Close(); }
        }
    }
    private static async Task InheritedExclusionRelink(string source)
    {
        string origin = Directory.CreateDirectory(Path.Combine(source, "복수제외원본")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(origin, "하위")).FullName;
        string file = Path.Combine(nested, "제외연결.pdf"), target = Path.Combine(source, "제외연결새위치.pdf");
        File.WriteAllText(file, "old"); File.WriteAllText(target, "selected new location");
        var scanner = new StorageScanner(); var session = new StorageSession();
        await session.CreateCategoryAsync("첫 분류"); await session.CreateCategoryAsync("둘째 분류");
        var scan = await scanner.ScanAsync(new[] { origin }, CancellationToken.None);
        foreach (var category in session.Categories) await session.RegisterAsync(scan, new[] { origin }, category.Id);
        await session.RemoveCategoryAsync(session.Items.Single(i => i.Path == nested), session.Categories[0].Id);
        await session.RemoveCategoryAsync(session.Items.Single(i => i.Path == file), session.Categories[1].Id);
        File.Delete(file); await session.RefreshAsync(scanner, CancellationToken.None);
        var preview = await session.PreviewRelinkAsync(session.Items.Single(i => i.Path == file), target, scanner, CancellationToken.None);
        await Unchanged(source, () => session.ConfirmRelinkAsync(preview, scanner, CancellationToken.None));
        Check(session.Query("", "PDF").Any(i => i.Path == target) && session.Categories.All(c => !session.Query(c.Id).Any(i => i.Path == target)), "relink unions inherited and item-specific exclusions instead of reviving a removed category");
    }
    private sealed class DeniedReader(string folder) : IStorageReader
    { public FileAttributes Attributes(string path) => string.Equals(path, folder, StringComparison.OrdinalIgnoreCase) ? throw new UnauthorizedAccessException("fixture denied") : File.GetAttributes(path); public IEnumerable<string> Children(string path) => Directory.EnumerateFileSystemEntries(path); }
    private sealed class PartialReader(string folder) : IStorageReader
    {
        public FileAttributes Attributes(string path) => File.GetAttributes(path);
        public IEnumerable<string> Children(string path) { foreach(var child in Directory.EnumerateFileSystemEntries(path)) { yield return child; if (path == folder) throw new IOException("fixture enumeration failed"); } }
    }
    private sealed class SlowReader(string folder, ManualResetEventSlim gate) : IStorageReader
    { public FileAttributes Attributes(string path) { if (path == folder) gate.Wait(TimeSpan.FromSeconds(5)); return File.GetAttributes(path); } public IEnumerable<string> Children(string path) => Directory.EnumerateFileSystemEntries(path); }
    private static async Task<StorageSession> Load(string db) { var s = new StorageSession(new StorageRepository(db)); await s.LoadAsync(); if(s.LoadError is not null) throw new Exception(s.LoadError); return s; }
    private static async Task Failure(Func<Task> action) { try { await action(); } catch (Exception e) when (e is IOException or InvalidOperationException or OperationCanceledException) { return; } throw new Exception("expected guarded failure"); }
    private static async Task Until(Func<bool> condition) { for(int i=0; i<500 && !condition(); i++) await Task.Delay(10); Check(condition(), "WPF async operation completed"); }
    private static string[] Snapshot(string root) => Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Prepend(root).Select(p => Path.GetRelativePath(root,p)+":"+File.GetCreationTimeUtc(p).Ticks+":"+File.GetLastWriteTimeUtc(p).Ticks+(Directory.Exists(p)?"/":":"+Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))))).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
    private static async Task Unchanged(string source, Func<Task> action) { var before=Snapshot(source); await action(); Check(before.SequenceEqual(Snapshot(source)), "T09 app operation changed zero original paths/content/timestamps/sidecars"); }
    private static void Capture(Window w,string suffix) { string? prefix=Environment.GetEnvironmentVariable("DESKTOP_AGENT_T09_PREVIEW"); if(string.IsNullOrEmpty(prefix))return; w.UpdateLayout(); var image=new RenderTargetBitmap((int)w.ActualWidth,(int)w.ActualHeight,96,96,PixelFormats.Pbgra32);image.Render(w);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var stream=File.Create(prefix+"-"+suffix+".png");encoder.Save(stream); }
    private static void Check(bool value,string message) { if(!value)throw new InvalidOperationException(message);Console.WriteLine("PASS: "+message); }
}
