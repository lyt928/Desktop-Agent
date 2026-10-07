using System;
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
using DesktopAgent.Features.FileOrganization;

internal static class StoragePersistenceTests
{
    public static int CrashWriter(string path)
    {
        var repo = new StorageRepository(path, () => Environment.Exit(73));
        var data = repo.Load(); data.Categories.Clear(); repo.Save(data); return 74;
    }
    public static async Task RunAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "DesktopAgent-T07-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "originals")).FullName;
            string a = Directory.CreateDirectory(Path.Combine(source, "A")).FullName;
            string sub = Directory.CreateDirectory(Path.Combine(a, "하위")).FullName;
            string b = Directory.CreateDirectory(Path.Combine(source, "B")).FullName;
            string pdf = Path.Combine(a, "강의.PDF"), word = Path.Combine(sub, "과제.DoCx");
            foreach (string path in new[] { pdf, word, Path.Combine(b, "강의.PDF"), Path.Combine(a, "사진.JpG"), Path.Combine(a, "일반.xyz"), Path.Combine(sub, "구형.DOC") }) File.WriteAllText(path, "isolated content");
            var before = Snapshot(source);
            string db = Path.Combine(root, "app-data", "storage.json");
            var scanner = new StorageScanner();
            var scan = await scanner.ScanAsync(new[] { a, b }, CancellationToken.None);
            var s = await Load(db);
            await s.CreateCategoryAsync("공부"); await s.CreateCategoryAsync("업무");
            string study = s.Categories[0].Id, work = s.Categories[1].Id;
            await s.RegisterAsync(scan, new[] { a }, study);
            await s.RegisterAsync(scan, new[] { b });
            await s.RegisterAsync(scan, new[] { pdf.ToUpperInvariant() }, work);
            Check(s.Query(null, "PDF").Count == 2 && s.Query(null, "전체 파일").Count == 6, "overlapping path/case deduplication; distinct same-name and same-content originals preserved");
            Check(s.Query(study, "Word").Count == 2 && s.Query(study, "PDF").Single().Path == pdf && s.Query(study, "이미지").Count == 1 && s.Query(study, "기타").Count == 1, "recursive category plus PDF/Word/image/other filters ignore extension case");
            Check(s.Query("", "전체 파일").Count == 1, "uncategorized includes only material with no effective classification");
            s = await Load(db);
            Check(s.Categories.Count == 2 && s.Query(work, "PDF").Count == 1 && s.Query(study, "Word").Count == 2, "fresh repository restores categories, multiple registration relationships and children");
            var pdfItem = s.Items.Single(i => i.Path == pdf);
            await s.RemoveCategoryAsync(pdfItem, study);
            s = await Load(db);
            Check(s.Query(study, "PDF").Count == 0 && s.Query(work, "PDF").Count == 1, "remove from one category preserves other category and warehouse registration");
            await s.AssignAsync(pdfItem, study);
            Check(s.Query(study, "PDF").Count == 1, "explicit category reassignment clears its prior exclusion");
            await s.UnregisterAsync(pdfItem);
            s = await Load(db);
            await s.RegisterAsync(scan, new[] { a });
            Check(!s.Items.Any(i => StorageSessionPathSame(i.Path, pdf)), "global file exclusion persists after restart and ancestor registration");
            await s.RegisterAsync(scan, new[] { pdf }, work);
            Check(s.Query(work, "PDF").Count == 1, "explicit file registration restores an excluded item");
            await s.RegisterAsync(scan, new[] { word }, work);
            await s.UnregisterAsync(s.Items.Single(i => i.Path == a));
            s = await Load(db);
            Check(s.Items.Any(i => i.Path == word) && s.Items.Any(i => i.Path == pdf) && !s.Items.Any(i => i.Path.EndsWith("사진.JpG")), "folder removal preserves separately registered descendants only");
            await s.RegisterAsync(await scanner.ScanAsync(new[] { source }, CancellationToken.None), new[] { source });
            Check(!s.Items.Any(i => i.Path.EndsWith("사진.JpG")), "ancestor discovery cannot resurrect removed folder scope");
            await s.RenameCategoryAsync(work, "직장");
            s = await Load(db);
            Check(s.Categories.Single(c => c.Id == work).Name == "직장", "category rename persists with stable relationships");
            await ExpectFailure(() => s.CreateCategoryAsync("직장"));
            await s.DeleteCategoryAsync(work);
            Check(s.Items.Any(i => i.Path == word) && s.Query("", "Word").Any(i => i.Path == word), "category deletion preserves registration and becomes uncategorized");
            byte[] good = File.ReadAllBytes(db);
            bool success = false, failure = false;
            var failing = new StorageSession(new StorageRepository(db, () => throw new IOException("injected before atomic replacement")));
            await failing.LoadAsync(); failing.SaveCompleted += (ok, _) => { success |= ok; failure |= !ok; };
            await ExpectFailure(() => failing.CreateCategoryAsync("실패"));
            Check(failure && !success && good.SequenceEqual(File.ReadAllBytes(db)) && failing.Categories.All(c => c.Name != "실패"), "failed commit emits failure only and preserves both memory and durable bytes");
            using (var fileLock = new FileStream(db, FileMode.Open, FileAccess.Read, FileShare.Read))
                await ExpectFailure(() => s.CreateCategoryAsync("잠금"));
            Check(good.SequenceEqual(File.ReadAllBytes(db)), "real Windows destination lock preserves last committed data");
            var child = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            child.ArgumentList.Add("--storage-crash"); child.ArgumentList.Add(db);
            using (var process = Process.Start(child)!) { await process.WaitForExitAsync(); Check(process.ExitCode == 73, "writer process terminated after flush and before atomic replacement"); }
            Check(Directory.GetFiles(Path.GetDirectoryName(db)!, "*.pending-*").Length == 1 && good.SequenceEqual(File.ReadAllBytes(db)), "abrupt writer exit leaves committed document untouched");
            s = await Load(db); await s.CreateCategoryAsync("재시작 후 저장");
            Check(s.Categories.Any(c => c.Name == "재시작 후 저장"), "restart ignores incomplete staging file and commits normally");
            var stale = await Load(db); await s.CreateCategoryAsync("동시 실행");
            await ExpectFailure(() => stale.CreateCategoryAsync("오래된 창"));
            Check((await Load(db)).Categories.Any(c => c.Name == "동시 실행"), "stale app instance cannot overwrite another instance");
            await WindowChecks(db, a);
            string unsafeDb = Path.Combine(a, "metadata", "storage.json");
            var unsafeStore = await Load(unsafeDb);
            await ExpectFailure(() => unsafeStore.RegisterAsync(scan, new[] { a }));
            Check(!Directory.Exists(Path.GetDirectoryName(unsafeDb)), "storage destination inside an original scope is rejected before creating metadata");
            string corrupt = Path.Combine(root, "app-data", "corrupt.json"); File.WriteAllText(corrupt, "{broken");
            var broken = await Load(corrupt, false); await ExpectFailure(() => broken.CreateCategoryAsync("덮어쓰기 금지"));
            Check(broken.LoadError is not null && File.ReadAllText(corrupt) == "{broken", "corrupt load locks writes and preserves diagnostic evidence");
            Check(before.SequenceEqual(Snapshot(source)), "T07 original paths, names, hashes, directory/file timestamps and surrounding entries unchanged: zero sidecars");
        }
        finally
        {
            string full = Path.GetFullPath(root);
            if (!full.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("DesktopAgent-T07-")) throw new InvalidOperationException("unsafe cleanup");
            Directory.Delete(full, true);
        }
    }
    private static async Task WindowChecks(string db, string a)
    {
        var s = await Load(db); var window = new StorageWindow(s); window.Show();
        try
        {
            var name = (TextBox)window.FindName("CategoryName"); name.Text = "화면 분류";
            ((Button)window.FindName("CreateCategory")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(window);
            Check(window.StatusText.Contains("저장 완료") && (await Load(db)).Categories.Any(c => c.Name == "화면 분류"), "real WPF create action shows success only after durable commit");
            string uiCategory = s.Categories.Single(c => c.Name == "화면 분류").Id;
            var assignment = (ComboBox)window.FindName("AssignmentCategory");
            assignment.SelectedItem = assignment.Items.Cast<StorageCategory>().Single(c => c.Id == uiCategory);
            string document = s.Query(null, "Word").First().Path;
            window.SelectItem(document);
            ((Button)window.FindName("AssignCategory")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Wait(window);
            var category = (ComboBox)window.FindName("CategoryFilter");
            category.SelectedItem = category.Items.Cast<StorageCategory>().Single(c => c.Id == uiCategory);
            Check(window.VisibleItems.Any(i => i.Path == document), "WPF category assignment and category filter are connected");
            window.SelectItem(document);
            ((Button)window.FindName("RemoveCategory")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Wait(window);
            Check(!window.VisibleItems.Any(i => i.Path == document) && s.Items.Any(i => i.Path == document), "WPF remove-from-category preserves warehouse item");
            name.Text = "화면 이름 변경";
            ((Button)window.FindName("RenameCategory")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Wait(window);
            Check((await Load(db)).Categories.Single(c => c.Id == uiCategory).Name == "화면 이름 변경", "WPF rename action persists category identity");
            category.SelectedIndex = 0;
            var formats = (ComboBox)window.FindName("FormatFilter"); formats.SelectedItem = "Word";
            Check(window.VisibleItems.All(i => !i.IsDirectory) && window.VisibleItems.Count > 0 && window.SlotCount == 16, "WPF filter retains 4x4 inventory and recursive results");
            formats.SelectedItem = "구조";
            window.UpdateLayout();
            string? output = Environment.GetEnvironmentVariable("DESKTOP_AGENT_T07_PREVIEW");
            if (!string.IsNullOrEmpty(output)) Render(window, output);
            window.Width = 620; window.Height = 620; window.UpdateLayout();
            var slots = (ListBox)window.FindName("InventorySlots");
            var cell = (ListBoxItem)slots.ItemContainerGenerator.ContainerFromIndex(0);
            var onScreen = cell.TransformToAncestor(window).TransformBounds(new Rect(0, 0, cell.ActualWidth, cell.ActualHeight));
            Check(onScreen.Width >= 60 && Math.Abs(onScreen.Width - onScreen.Height) < 1, "minimum-size WPF scroll layout preserves readable square slots");
            if (!string.IsNullOrEmpty(output)) Render(window, Path.ChangeExtension(output, ".minimum.png"));
        }
        finally { window.AllowClose = true; window.Close(); }
        bool fail = true;
        var failing = new StorageSession(new StorageRepository(db, () => { if (fail) throw new IOException("UI save failure fixture"); }));
        await failing.LoadAsync();
        var failed = new StorageWindow(failing); failed.Show();
        try
        {
            await failed.PreviewAsync(new[] { a }); await failed.AcceptPendingAsync();
            Check(failed.StatusText.Contains("저장 실패") && failed.Pending is not null && ((Button)failed.FindName("AcceptScan")).IsEnabled, "WPF failed save retains retryable preview and never displays success");
            fail = false; await failed.AcceptPendingAsync();
            Check(failed.Pending is null && failed.StatusText.Contains("저장 완료") && (await Load(db)).Items.Any(i => i.Path == a), "WPF retry persists preview and then reports success");
        }
        finally { failed.AllowClose = true; failed.Close(); }
    }
    private static void Render(Window w, string path)
    {
        var bitmap = new RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, PixelFormats.Pbgra32); bitmap.Render(w);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var stream = File.Create(path); encoder.Save(stream);
    }
    private static async Task Wait(StorageWindow w) { for (int i = 0; w.IsBusy && i < 200; i++) await Task.Delay(10); Check(!w.IsBusy, "WPF save completes asynchronously"); }
    private static bool StorageSessionPathSame(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static async Task<StorageSession> Load(string path, bool valid = true)
    { var s = new StorageSession(new StorageRepository(path)); await s.LoadAsync(); if (valid && s.LoadError is not null) throw new Exception(s.LoadError); return s; }
    private static async Task ExpectFailure(Func<Task> action)
    { try { await action(); } catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { return; } throw new Exception("expected save/validation failure"); }
    private static string[] Snapshot(string root) => Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Prepend(root)
        .Select(p => Path.GetRelativePath(root, p) + ":" + File.GetLastWriteTimeUtc(p).Ticks + ":" + File.GetCreationTimeUtc(p).Ticks + (Directory.Exists(p) ? "/" : ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))))
        .OrderBy(x => x, StringComparer.Ordinal).ToArray();
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); Console.WriteLine("PASS: " + message); }
}
