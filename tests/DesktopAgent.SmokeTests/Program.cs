using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DesktopAgent;
using Forms = System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        var application = new App();
        application.InitializeComponent();
        int result = 1;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try
            {
                var window = (CharacterWindow)application.MainWindow;
                var handle = new WindowInteropHelper(window).Handle;
                Check(handle != IntPtr.Zero && IsWindowVisible(handle), "native window visible");
                long style = GetWindowLongPtr(handle, -20).ToInt64();
                Check((style & 0x80000) != 0, "layered window");
                Check((style & 0x08000000) != 0, "no-activate style");
                Check((style & 0x80) != 0 && !window.ShowInTaskbar, "tool window; no taskbar entry");
                Check((style & 0x20) == 0, "character input not globally disabled");
                Check(GetForegroundWindow() != handle, "startup did not take foreground");
                Check(window.InputHitTest(new Point(36, 30)) != null, "character has input geometry");
                // Transparent WPF backgrounds can participate in managed hit testing.
                // Native layered-window pass-through instead depends on rendered alpha.
                var bitmap = new RenderTargetBitmap(96, 96, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(window);
                var pixels = new byte[96 * 96 * 4];
                bitmap.CopyPixels(pixels, 96 * 4, 0);
                Check(pixels[(4 * 96 + 4) * 4 + 3] == 0, "padding renders zero alpha");
                Check(pixels[(30 * 96 + 36) * 4 + 3] == 255, "character renders opaque");
                uint dpi = GetDpiForWindow(handle);
                Check(dpi > 0, "window DPI available");
                Console.WriteLine($"DPI={dpi}; WPF scale={VisualTreeHelper.GetDpi(window).DpiScaleX}; monitors={Forms.Screen.AllScreens.Length}");
                foreach (var screen in Forms.Screen.AllScreens)
                    Console.WriteLine($"Screen primary={screen.Primary}; bounds={screen.Bounds}; work={screen.WorkingArea}");
                window.Hide();
                Check(!IsWindowVisible(handle), "hide keeps process alive");
                window.Show();
                window.ReturnToPrimaryScreen();
                Check(IsWindowVisible(handle), "show restores native window");
                result = 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
            }
            finally
            {
                application.Shutdown(result);
            }
        };
        timer.Start();
        application.Run();
        Console.WriteLine(result == 0 ? "PASS: application shutdown returned (tray disposed)." : "FAIL");
        return result;
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        Console.WriteLine($"PASS: {name}");
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr handle);
}
