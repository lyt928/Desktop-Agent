using System;
using System.Windows;
using System.Windows.Interop;
using DesktopAgent.Platform;

namespace DesktopAgent;

public partial class CharacterWindow : Window
{
    public CharacterWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
            NativeWindow.Configure(new WindowInteropHelper(this).Handle);
        ContentRendered += (_, _) => ReturnToPrimaryScreen();
    }

    public void ReturnToPrimaryScreen()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
            NativeWindow.PlaceOnPrimaryScreen(handle);
    }
}
