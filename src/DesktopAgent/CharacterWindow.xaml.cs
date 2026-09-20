using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using DesktopAgent.Character;
using DesktopAgent.Platform;

namespace DesktopAgent;

public partial class CharacterWindow : Window
{
    public Task AssetLoad { get; private set; } = Task.CompletedTask;
    public string AssetStatus { get; private set; } = "임시 도형";
    public bool IsPlaceholder => Sprite.Source is null;

    public CharacterWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
            NativeWindow.Configure(new WindowInteropHelper(this).Handle);
        ContentRendered += (_, _) => ReturnToPrimaryScreen();
        AssetLoad = LoadCharacterAsync();
    }

    private async Task LoadCharacterAsync()
    {
        var result = await CharacterAssets.LoadAsync(Path.Combine(AppContext.BaseDirectory, "Assets", "Character"));
        Width = result.Manifest.BaseWidthDip * result.Manifest.Scale;
        Height = result.Manifest.BaseHeightDip * result.Manifest.Scale;
        Sprite.Source = result.Idle;
        Placeholder.Visibility = result.Idle is null ? Visibility.Visible : Visibility.Collapsed;
        Sprite.Visibility = result.Idle is null ? Visibility.Collapsed : Visibility.Visible;
        AssetStatus = result.Status;
        Title = $"Desktop Agent · {AssetStatus}";
        ReturnToPrimaryScreen();
    }

    public void ReturnToPrimaryScreen()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
            NativeWindow.PlaceOnPrimaryScreen(handle);
    }
}
