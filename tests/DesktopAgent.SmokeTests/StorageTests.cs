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

internal static class StorageTests
{
    public static async Task RunAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "DesktopAgent-T06-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string a = Directory.CreateDirectory(Path.Combine(root, "수업")).FullName;
            string b = Directory.CreateDirectory(Path.Combine(root, "업무")).FullName;
            string sub = Directory.CreateDirectory(Path.Combine(a, "하위")).FullName;
            string pdf = Path.Combine(a, "강의.PDF");
            File.WriteAllText(pdf, "isolated fixture, not a real PDF");
            File.WriteAllText(Path.Combine(b, "강의.PDF"), "different file with same name");
            File.WriteAllText(Path.Combine(sub, "과제.docx"), "isolated word fixture");
            File.WriteAllText(Path.Combine(a, "run.cmd"), "test-only; never execute");
            var before = Snapshot(root);
            var scanner = new StorageScanner();
            var scan = await scanner.ScanAsync(new[] { a, b, pdf, sub }, CancellationToken.None);
            Check(scan.Items.Count == 7 && scan.Items.All(x => x.Accessible), "recursive input deduplicated; same names at different paths preserved");
            var repeat = await scanner.ScanAsync(new[] { sub, pdf, b, a }, CancellationToken.None);
            Check(scan.Items.SequenceEqual(repeat.Items), "deterministic result independent of input order");
            var bad = await scanner.ScanAsync(new[] { "relative", "https://example.test", @"\\server\share", @"\\?\C:\test", pdf + ":stream", Path.Combine(root, "missing") }, CancellationToken.None);
            Check(bad.Items.Count == 6 && bad.Items.All(x => !x.Accessible), "invalid, network, device, ADS, missing paths excluded");
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var cancelled = await scanner.ScanAsync(new[] { a }, cts.Token);
            Check(cancelled.Cancelled && cancelled.Items.Count == 0, "cancelled scan never reports completion");
            var limited = await scanner.ScanAsync(new[] { a }, CancellationToken.None, 2);
            Check(limited.Limited, "bounded enumeration reports incomplete scope");
            var session = new StorageSession();
            session.Add(scan); session.Add(repeat);
            Check(session.Items.Count == 7, "session merge does not duplicate overlapping registrations");
            try { session.Add(limited); throw new Exception("limited scan accepted"); } catch (InvalidOperationException) { }
            Check(session.Items.Count == 7, "incomplete scan cannot mutate session");
            await BoundaryTests(a, pdf);
            ProcessStartInfo? launch = null;
            await StorageOpener.OpenAsync(scan.Items.Single(x => x.Path == pdf), false, x => launch = x);
            Check(launch?.FileName == pdf && launch.UseShellExecute && launch.Verb == "open", "document launch targets exact validated original");
            await StorageOpener.OpenAsync(scan.Items.Single(x => x.Path == pdf), true, x => launch = x);
            Check(launch?.ArgumentList.Single() == a && !launch.UseShellExecute, "location launch targets original parent with structured argument");
            bool executed = false;
            try { await StorageOpener.OpenAsync(scan.Items.Single(x => x.Path.EndsWith("run.cmd")), false, _ => executed = true); }
            catch (InvalidOperationException) { }
            Check(!executed && !StorageOpener.CanOpenDocument("x.exe") && !StorageOpener.CanOpenDocument("x.lnk"), "dropped executables/scripts/shortcuts not executed");
            await WindowTests(root, a, pdf);
            Check(before.SequenceEqual(Snapshot(root)), "all original names, directories and contents unchanged; no sidecars");
            File.Delete(pdf); // Only the test mutates its own fixture to model an externally removed original.
            executed = false;
            try { await StorageOpener.OpenAsync(scan.Items.Single(x => x.Path == pdf), false, _ => executed = true); }
            catch (FileNotFoundException) { }
            Check(!executed, "removed original revalidated before shell launch");
        }
        finally
        {
            string full = Path.GetFullPath(root);
            string temp = Path.GetFullPath(Path.GetTempPath());
            if (!full.StartsWith(temp, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("DesktopAgent-T06-"))
                throw new InvalidOperationException("Unsafe fixture cleanup path");
            Directory.Delete(full, true);
        }
    }
    private static async Task BoundaryTests(string a, string pdf)
    {
        foreach (var attr in new[] { FileAttributes.ReparsePoint, FileAttributes.Offline, (FileAttributes)0x400000 })
        {
            var reader = new ProbeReader(a, attr);
            var result = await new StorageScanner(reader).ScanAsync(new[] { pdf }, CancellationToken.None);
            Check(result.Items.Single().Reason.Length > 0 && reader.ReadChildren == 0, "blocked ancestor never traversed: " + attr);
        }
        var denied = await new StorageScanner(new ProbeReader(a, 0, deny: true)).ScanAsync(new[] { a }, CancellationToken.None);
        Check(denied.Items.Any(x => x.Reason.Contains("접근 권한")), "access denial visible, not empty success");
        var partial = await new StorageScanner(new ProbeReader(a, 0, partial: true)).ScanAsync(new[] { a }, CancellationToken.None);
        Check(partial.Items.Any(x => x.Path == pdf && x.Accessible) && partial.Items.Any(x => x.Reason.Contains("미조회")), "enumeration error retains partial evidence and scope warning");
        using var cts = new CancellationTokenSource();
        var interrupted = await new StorageScanner(new ProbeReader(a, 0, cancel: cts)).ScanAsync(new[] { a }, cts.Token);
        Check(interrupted.Cancelled, "cancellation during enumeration stops scan");
    }
    private static async Task WindowTests(string root, string a, string pdf)
    {
        var session = new StorageSession();
        var window = new StorageWindow(session);
        window.Show();
        try
        {
            await window.PreviewAsync(new[] { root });
            Check(session.Items.Count == 0 && window.Pending is not null, "UI requires scope confirmation before session registration");
            Check(((Button)window.FindName("AcceptScan")).IsEnabled, "complete preview enables registration");
            await window.AcceptPendingAsync();
            window.Browse(a);
            Check(window.VisibleItems.Any(x => x.Path == pdf) && window.VisibleItems.All(x => Path.GetDirectoryName(x.Path) == a), "folder drill-down preserves structure");
            window.SelectItem(pdf);
            Check(((Button)window.FindName("OpenOriginal")).IsEnabled, "document selection enables open original");
            window.SelectItem(Path.Combine(a, "run.cmd"));
            Check(!((Button)window.FindName("OpenOriginal")).IsEnabled && ((Button)window.FindName("RevealOriginal")).IsEnabled, "unsafe format offers location only");
            window.Close();
            Check(!window.IsVisible && session.Items.Count > 0, "close hides without clearing session");
            window.Show(); window.Browse(null); window.UpdateLayout();
            var output = Environment.GetEnvironmentVariable("DESKTOP_AGENT_STORAGE_PREVIEW");
            if (!string.IsNullOrEmpty(output))
            {
                var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(window);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(output); encoder.Save(stream);
            }
            Check(window.ActualWidth >= 620 && window.ActualHeight >= 420, "real WPF storage layout rendered");
            await window.PreviewAsync(new[] { Path.Combine(root, "missing"), "relative" });
            Check(window.VisibleItems.All(x => !x.Accessible) && !((Button)window.FindName("AcceptScan")).IsEnabled,
                "excluded preview exposes reasons and cannot be registered");
            ((Button)window.FindName("DiscardScan")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(window.Pending is null && session.Items.Count > 0, "discard preview preserves previous session");
        }
        finally { window.AllowClose = true; window.Close(); }
        var pages = new StorageSession();
        // UI-only model fixtures: no file is opened or created for pagination.
        pages.Add(new ScanResult(Enumerable.Range(0, 33).Select(i => new StorageItem(Path.Combine(root, $"자료-{i:00}.pdf"), false)).ToArray(), false, false));
        var paged = new StorageWindow(pages);
        paged.Show(); paged.UpdateLayout();
        try
        {
            Check(paged.SlotCount == 16 && paged.VisibleItems.Count == 33, "inventory keeps 4x4 slots and all items across pages");
            ((Button)paged.FindName("NextPage")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(paged.CurrentPage == 1, "next inventory page");
            paged.SelectItem(Path.Combine(root, "자료-32.pdf")); paged.UpdateLayout();
            Check(paged.CurrentPage == 2 && !((Button)paged.FindName("NextPage")).IsEnabled, "selection reaches final page without losing entries");
            var slots = (ListBox)paged.FindName("InventorySlots");
            var first = (ListBoxItem)slots.ItemContainerGenerator.ContainerFromIndex(0);
            var empty = (ListBoxItem)slots.ItemContainerGenerator.ContainerFromIndex(1);
            Check(Math.Abs(first.ActualWidth - first.ActualHeight) < 0.1 && !empty.IsEnabled, "square slots and inert empty cells");
            paged.Width = 620; paged.Height = 620; paged.UpdateLayout();
            Check(Math.Abs(first.ActualWidth - first.ActualHeight) < 0.1, "square inventory survives minimum window size");
            paged.Browse(null);
            Check(paged.CurrentPage == 0, "navigation resets page");
        }
        finally { paged.AllowClose = true; paged.Close(); }
        // Controlled IO waits off the dispatcher; hide is not cancellation, explicit cancel is.
        using var gate = new ManualResetEventSlim();
        var slow = new StorageWindow(new StorageSession(), new StorageScanner(new ProbeReader(a, 0, gate: gate)));
        slow.Show();
        try
        {
            var work = slow.PreviewAsync(new[] { a });
            await Task.Delay(50);
            Check(slow.IsBusy && !work.IsCompleted, "slow filesystem leaves dispatcher responsive");
            slow.Hide();
            Check(slow.IsBusy, "hide does not cancel scan");
            ((Button)slow.FindName("CancelScan")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            gate.Set(); await work;
            Check(slow.Pending?.Cancelled == true && !((Button)slow.FindName("AcceptScan")).IsEnabled, "UI explicit cancellation disables commit");
        }
        finally { gate.Set(); slow.AllowClose = true; slow.Close(); }
    }
    private sealed class ProbeReader(string target, FileAttributes blocked, bool deny = false, bool partial = false,
        CancellationTokenSource? cancel = null, ManualResetEventSlim? gate = null) : IStorageReader
    {
        public int ReadChildren;
        public FileAttributes Attributes(string path)
        {
            if (path.Equals(target, StringComparison.OrdinalIgnoreCase))
            {
                if (deny) throw new UnauthorizedAccessException();
                return FileAttributes.Directory | blocked;
            }
            return File.GetAttributes(path);
        }
        public IEnumerable<string> Children(string path)
        {
            ReadChildren++;
            gate?.Wait(TimeSpan.FromSeconds(5));
            yield return Path.Combine(target, "강의.PDF");
            cancel?.Cancel();
            if (partial) throw new IOException("test enumeration failure");
        }
    }
    private static string[] Snapshot(string root) => Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(root, path) + (Directory.Exists(path) ? "/" : ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))))
        .OrderBy(x => x, StringComparer.Ordinal).ToArray();
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }
}
