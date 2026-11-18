using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DesktopAgent.Platform;

internal static class NativeWindow
{
    private const int ExtendedStyle = -20;
    private const long ToolWindow = 0x80;
    private const long NoActivate = 0x08000000;

    public static void SetKeyboardInput(IntPtr handle, bool enabled)
    {
        long style = GetWindowLongPtr(handle, ExtendedStyle).ToInt64();
        style = enabled ? style & ~NoActivate : style | NoActivate;
        Marshal.SetLastPInvokeError(0);
        if (SetWindowLongPtr(handle, ExtendedStyle, new IntPtr(style)) == IntPtr.Zero && Marshal.GetLastPInvokeError() != 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    public static IntPtr Foreground => GetForegroundWindow();
    public static void RestoreForeground(IntPtr previous, IntPtr character)
    {
        if (Foreground == character && previous != IntPtr.Zero && previous != character && IsWindowVisible(previous))
            SetForegroundWindow(previous);
    }

    public static void SetMenuPassive(IntPtr handle, bool passive)
    {
        var style=GetWindowLongPtr(handle,ExtendedStyle).ToInt64() | ToolWindow;
        style=passive ? style | NoActivate | 0x20L : style & ~(NoActivate | 0x20L);
        Marshal.SetLastPInvokeError(0);
        var previous=SetWindowLongPtr(handle,ExtendedStyle,new IntPtr(style));
        if(previous==IntPtr.Zero&&Marshal.GetLastPInvokeError()!=0)throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    public static void Configure(IntPtr handle, bool clickThrough = false)
    {
        var style = GetWindowLongPtr(handle, ExtendedStyle).ToInt64();
        Marshal.SetLastPInvokeError(0);
        var previous = SetWindowLongPtr(handle, ExtendedStyle, new IntPtr(style | ToolWindow | NoActivate | (clickThrough ? 0x20L : 0L)));
        if (previous == IntPtr.Zero && Marshal.GetLastPInvokeError() != 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        // WS_EX_TRANSPARENT is reserved for passive notifications, never the character.
        // WPF AllowsTransparency supplies WS_EX_LAYERED and zero-alpha pixels pass through.
    }

    public static void PlaceOnPrimaryScreen(IntPtr handle)
    {
        var work = Screen.PrimaryScreen!.WorkingArea;
        if (!GetWindowRect(handle, out var rect))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        // Both values are physical screen pixels in the PerMonitorV2 process.
        int x = Math.Max(work.Left, work.Right - (rect.Right - rect.Left) - 24);
        int y = Math.Max(work.Top, work.Bottom - (rect.Bottom - rect.Top) - 24);
        if (!SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    /// <summary>Where <see cref="PlaceOnPrimaryScreen"/> puts the window, and the primary work area (physical pixels).</summary>
    public static (System.Drawing.Point Target, System.Drawing.Rectangle Work) PrimaryPlacement(IntPtr handle)
    {
        var work = Screen.PrimaryScreen!.WorkingArea;
        var bounds = Bounds(handle);
        return (new(Math.Max(work.Left, work.Right - bounds.Width - 24), Math.Max(work.Top, work.Bottom - bounds.Height - 24)), work);
    }

    /// <summary>Moves without keeping the window inside the work area (the start entrance begins off-screen).</summary>
    public static void MoveTo(IntPtr handle, int x, int y)
    {
        if (!SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    /// <summary>Seconds since the last keyboard or mouse input in this session (0 if unknown).</summary>
    public static double InputIdleSeconds()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info)) return 0;
        return unchecked((uint)Environment.TickCount - info.Time) / 1000.0; // both wrap at 49.7 days
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo { public uint Size; public uint Time; }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    public static System.Drawing.Rectangle Bounds(IntPtr handle)
    {
        if (!GetWindowRect(handle, out var rect)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return System.Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
    }

    public static bool MoveWithinWorkArea(IntPtr handle, int x, int y, bool followPointer = false)
    {
        var bounds = Bounds(handle);
        var work = followPointer ? Screen.FromPoint(Cursor.Position).WorkingArea
            : Screen.FromRectangle(bounds).WorkingArea;
        var position = Character.WorkArea.Clamp(x, y, bounds.Width, bounds.Height, work);
        if (bounds.X != position.X || bounds.Y != position.Y)
            if (!SetWindowPos(handle, IntPtr.Zero, position.X, position.Y, 0, 0, 0x0001 | 0x0004 | 0x0010))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        return position.X != x || position.Y != y;
    }

    public static void PlaceMenu(IntPtr handle, int x, int y, System.Drawing.Rectangle work)
    {
        var bounds = Bounds(handle);
        var position = Character.WorkArea.Clamp(x, y, bounds.Width, bounds.Height, work);
        if (!SetWindowPos(handle, IntPtr.Zero, position.X, position.Y, 0, 0, 0x0001 | 0x0004 | 0x0010))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr handle, int index, IntPtr value);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr handle, out Rect rect);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr handle, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
}
