using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent;
using DesktopAgent.Character;

internal static class MotionTests
{
    public static async Task RunAsync()
    {
        var assets = await CharacterAssets.LoadAsync(Path.Combine(AppContext.BaseDirectory, "Assets", "Character"));
        var motion = new CharacterMotion(assets);
        var walk = assets.Animations["walk"];
        Check(walk.Length == 6 && walk.All(f => f.Image.IsFrozen), "all walk frames loaded and frozen");
        Check(ReferenceEquals(motion.Frame("walk", 74), walk[0].Image) &&
            ReferenceEquals(motion.Frame("walk", 75), walk[1].Image), "frame duration boundary");
        Check(ReferenceEquals(motion.Frame("walk", 450, true), walk[0].Image), "walk loops exactly");
        Check(ReferenceEquals(motion.Frame("drag", 999999), assets.Animations["drag"][^1].Image), "held drag clamps to final frame");
        Check(ReferenceEquals(motion.Frame("unknown", 500), assets.Idle), "missing optional motion uses idle");
        Check(ReferenceEquals(motion.Frame("walk", double.NaN), walk[0].Image), "invalid playback time is safe");
        var idleOnly = new CharacterMotion(new CharacterAssetResult(assets.Manifest, assets.Idle, "test"));
        Check(!idleOnly.Has("walk") && ReferenceEquals(idleOnly.Frame("walk", 200), assets.Idle), "legacy idle pack remains usable");
        foreach (var frame in assets.Animations.Values.SelectMany(frames => frames))
        {
            var bytes = new byte[96 * 96 * 4];
            frame.Image.CopyPixels(bytes, 96 * 4, 0);
            for (int i = 0; i < 96; i++)
                CheckSilent(bytes[i*4+3] == 0 && bytes[(95*96+i)*4+3] == 0 &&
                    bytes[(i*96)*4+3] == 0 && bytes[(i*96+95)*4+3] == 0, "motion touches canvas edge");
        }
        Check(true, "all bundled frames preserve transparent canvas edges");

        var window = new CharacterWindow(() => 0.25);
        window.Show();
        try
        {
            await window.AssetLoad;
            window.ReturnToPrimaryScreen();
            var sprite = (Image)window.FindName("Sprite");
            var renders = new System.Collections.Generic.List<BitmapSource>();
            void Refresh() => typeof(CharacterWindow).GetMethod("UpdatePose", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            void Capture()
            {
                window.UpdateLayout();
                var bitmap = new RenderTargetBitmap(96,96,96,96,PixelFormats.Pbgra32);
                bitmap.Render(window); renders.Add(bitmap);
            }
            Capture();
            // Controlled states exercise the real WPF dispatcher and image binding, not OS mouse injection.
            for (int i=0;i<21;i++) window.Behavior.Tick(0.1);
            Refresh(); Capture();
            var first = sprite.Source;
            await Task.Delay(120);
            Check(!ReferenceEquals(first, sprite.Source) && window.IsMotionTimerRunning, "real dispatcher advances walking sprite");
            Capture();
            window.Behavior.Press(); window.Behavior.Drag(); Refresh(); Capture();
            Check(window.IsMotionTimerRunning, "drag begins animation immediately");
            await Task.Delay(1600);
            Check(window.Behavior.State == BehaviorState.Dragging && !window.IsMotionTimerRunning, "held drag stops playback without releasing interaction");
            Capture();
            window.Behavior.Release(); Refresh(); Capture();
            await Task.Delay(170); Capture();
            window.Behavior.Press(); window.Behavior.Drag(); Refresh();
            Check(window.Behavior.State == BehaviorState.Dragging, "regrab interrupts landing");
            window.Hide();
            Check(!window.IsMotionTimerRunning && !window.IsBehaviorTimerRunning && window.Behavior.State == BehaviorState.Idle, "hide cancels motion and both timers");
            window.Show();
            window.SetMode(CompanionMode.WatchTogether);
            window.Behavior.Press(); window.Behavior.Drag(); Refresh();
            Check(window.IsMotionTimerRunning && !window.IsBehaviorTimerRunning, "manual mode permits user drag but not roaming");
            window.Behavior.Release(); Refresh();
            await Task.Delay(1550);
            Check(window.Behavior.State == BehaviorState.Idle && !window.IsMotionTimerRunning, "landing finishes in suspended manual mode");
            window.Behavior.Press(); window.Behavior.Drag(); Refresh();
            window.SetMenuOpen(true);
            Check(!window.IsMotionTimerRunning && window.Behavior.State == BehaviorState.Idle, "menu opening cancels animation");
            window.SetMenuOpen(false);
            window.ToggleMode(DesktopAgent.Character.CompanionMode.Focus);
            Check(!window.IsBehaviorTimerRunning && !window.IsMotionTimerRunning, "focus suspends automatic roaming and motion");
            window.Behavior.Press(); window.Behavior.Drag(); Refresh();
            Check(window.IsMotionTimerRunning && !window.IsBehaviorTimerRunning, "focus still permits explicitly initiated drag animation");
            var output = Environment.GetEnvironmentVariable("DESKTOP_AGENT_MOTION_PREVIEW");
            if (!string.IsNullOrEmpty(output))
            {
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                {
                    dc.DrawRectangle(Brushes.LightSlateGray,null,new System.Windows.Rect(0,0,renders.Count*192,192));
                    for(int i=0;i<renders.Count;i++) dc.DrawImage(renders[i],new System.Windows.Rect(i*192,0,192,192));
                }
                RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
                var sheet = new RenderTargetBitmap(renders.Count*192,192,96,96,PixelFormats.Pbgra32); sheet.Render(visual);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(sheet));
                using var stream = File.Create(output); encoder.Save(stream);
            }
        }
        finally { window.Close(); }
    }
    private static void CheckSilent(bool ok, string message) { if(!ok)throw new InvalidOperationException(message); }
    private static void Check(bool ok, string message) { CheckSilent(ok,message); Console.WriteLine("PASS: "+message); }
}
