using System;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent.Character;
using DesktopAgent.Common.Navigation;
using DesktopAgent.Platform;
using Forms = System.Windows.Forms;

namespace DesktopAgent;

public partial class RadialMenuWindow : Window
{
    private readonly CharacterWindow character;
    private readonly Action linear;
    private readonly Action settings;
    private readonly System.Drawing.Point anchor;
    private bool closing;
    private bool restoreCharacter;
    private readonly FeatureMenuPanel featurePanel;
    private Button firstCategory = null!;

    public RadialMenuWindow(CharacterWindow character, Action linear, Action settings,
        System.Drawing.Point anchor)
    {
        this.character = character;
        this.linear = linear;
        this.settings = settings;
        this.anchor = anchor;
        InitializeComponent();

        featurePanel = new FeatureMenuPanel(this, ShowRoot) { Margin = new Thickness(100, 8, 100, 8), Visibility = Visibility.Collapsed };
        featurePanel.RegisterBack();
        MenuRoot.Children.Add(featurePanel);
        var positions = new[] { (151, 16), (278, 98), (278, 274), (151, 358), (24, 274), (24, 98) };
        for (int i = 0; i < FeatureCatalog.Groups.Count; i++)
        {
            var group = FeatureCatalog.Groups[i];
            var button = UiSkin.Button(group.Label, 112, 44);
            button.Name = "Category_" + group.Id;
            button.FontFamily = new FontFamily("Malgun Gothic");
            button.FontSize = 12;
            Canvas.SetLeft(button, positions[i].Item1 - 7);
            Canvas.SetTop(button, positions[i].Item2);
            button.Click += (_, _) => {
                if (group.DirectEntry is { } direct) { Close(); direct.Open!(); return; }
                RootMenu.Visibility = Visibility.Collapsed;
                featurePanel.Visibility = Visibility.Visible;
                featurePanel.ShowGroup(group, Close);
            };
            RootMenu.Children.Add(button);
            RegisterName(button.Name, button);
            if (i == 0) firstCategory = button;
        }
        var duckPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Character", "duck-idle.png");
        if (File.Exists(duckPath)) Duck.Source = new BitmapImage(new Uri(duckPath));
        StyleButton(CharacterMenu, "캐릭터");
        StyleButton(Quiet, character.DoNotDisturb ? "✓ 방해 금지" : "방해 금지",
            character.DoNotDisturb);
        StyleButton(HideCharacter, "숨기기");
        StyleButton(Settings, "⚙ 설정");
        StyleButton(Linear, "☷ 세로 메뉴");
        Settings.Content = UiSkin.IconLabel("icon-settings-mask.png", "설정");
        Linear.Content = UiSkin.IconLabel("icon-to-list-mask.png", "세로 메뉴");
        SourceInitialized += (_, _) => NativeWindow.PlaceMenu(new WindowInteropHelper(this).Handle,
            anchor.X, anchor.Y, Forms.Screen.FromPoint(anchor).WorkingArea);
        ContentRendered += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            var bounds = NativeWindow.Bounds(handle);
            var work = Forms.Screen.FromPoint(anchor).WorkingArea;
            if (bounds.Width > work.Width || bounds.Height > work.Height)
            { Close(); linear(); return; }
            NativeWindow.PlaceMenu(handle, anchor.X - bounds.Width / 2, anchor.Y - bounds.Height / 2, work);
            Activate();
            firstCategory.Focus();
        };
        Deactivated += (_, _) => { if (!closing) Close(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Closed += (_, _) =>
        {
            if (restoreCharacter && character.IsLoaded) character.Show();
            character.SetMenuOpen(false);
        };
    }

    private static void StyleButton(Button button, string label, bool selected = false)
    {
        var source = UiSkin.Button(label, (int)button.Width, (int)button.Height, selected);
        button.Content = source.Content;
        button.Background = source.Background;
        button.Foreground = source.Foreground;
        button.BorderThickness = new Thickness(0);
        button.FontFamily = source.FontFamily;
        button.FontWeight = source.FontWeight;
        button.FontSize = source.FontSize;
        button.Cursor = Cursors.Hand;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        closing = true;
        base.OnClosing(e);
        if (e.Cancel) closing = false;
    }

    public void Open()
    {
        restoreCharacter = character.IsVisible;
        character.SetMenuOpen(true);
        if (restoreCharacter) character.Hide();
        Show();
    }
    private void ShowRoot()
    {
        featurePanel.Visibility = Visibility.Collapsed;
        RootMenu.Visibility = Visibility.Visible;
        firstCategory.Focus();
    }
    private void CharacterClick(object sender, RoutedEventArgs e)
    {
        RootMenu.Visibility = Visibility.Collapsed;
        featurePanel.Visibility = Visibility.Visible;
        featurePanel.ShowCharacter(character, Close);
    }
    private void QuietClick(object sender, RoutedEventArgs e) { character.ToggleDoNotDisturb(); Close(); }
    private void HideClick(object sender, RoutedEventArgs e) { restoreCharacter = false; character.Hide(); Close(); }
    private void LinearClick(object sender, RoutedEventArgs e) { Close(); linear(); }
    private void SettingsClick(object sender, RoutedEventArgs e) { Close(); settings(); }
}
