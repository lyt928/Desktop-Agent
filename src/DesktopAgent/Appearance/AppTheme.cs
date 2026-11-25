using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace DesktopAgent.Appearance;

/// <param name="Dark">Dark background theme; drives native control color schemes and previews. Never infer it from the id.</param>
public sealed record ThemePalette(string Id, string Name, string[][] Colors, Dictionary<string,string> Tokens, bool Dark=false);

public static class AppTheme
{
    public const string DefaultId = "aurora-cyan";
    public static readonly IReadOnlyList<ThemePalette> Palettes = JsonSerializer.Deserialize<ThemePalette[]>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Assets","Themes.json")),
        new JsonSerializerOptions { PropertyNameCaseInsensitive=true })!;
    private static readonly Dictionary<string,SolidColorBrush> brushes = new();
    private static readonly Dictionary<string,ThemeColor> colors = new();
    private sealed class ThemeColor : System.ComponentModel.INotifyPropertyChanged
    {
        private Color value;
        public Color Value {get=>value;set {this.value=value;PropertyChanged?.Invoke(this,new System.ComponentModel.PropertyChangedEventArgs(nameof(Value)));}}
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    }
    private static readonly SemaphoreSlim saveGate = new(1,1);
    public static ThemePalette Current { get; private set; } = Palettes.Single(p=>p.Id==DefaultId);
    public static event Action? Changed;
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DesktopAgent","appearance.json");
    private static string settingsPath = DefaultPath;
    private static string? savedId;
    public static bool HasSavedSelection=>savedId==Current.Id;
    private static readonly Windows.UI.ViewManagement.UISettings effectSettings=new();
    public static bool GlassAvailable {
        get {
            try {return OperatingSystem.IsWindowsVersionAtLeast(10,0,22621)&&!SystemParameters.HighContrast&&effectSettings.AdvancedEffectsEnabled&&Windows.System.Power.PowerManager.EnergySaverStatus!=Windows.System.Power.EnergySaverStatus.On;}
            catch(System.Runtime.InteropServices.COMException){return false;}
        }
    }
    internal static bool? MotionOverride { get; set; }
    public static bool ReducedMotion => MotionOverride ?? (SystemParameters.HighContrast || !SystemParameters.ClientAreaAnimation);
    private static readonly Uri FontFolder=new("pack://application:,,,/DesktopAgent;component/Assets/Fonts/");
    /// <summary>Body text: Hada Sans, then Pretendard, then the system Korean face.</summary>
    public static FontFamily Font { get; } = new(FontFolder, "./#Hada Sans, ./#Pretendard Variable, Malgun Gothic");
    /// <summary>Galmuri11 for titles and short labels. Use only at 12 or 24 px (12px pixel grid).</summary>
    public static FontFamily PixelFont { get; } = new(FontFolder, "./#Galmuri11, ./#Hada Sans, ./#Pretendard Variable, Malgun Gothic");
    /// <summary>Galmuri Mono 11 for numbers and shortcuts. Use only at 12 or 24 px.</summary>
    public static FontFamily PixelMonoFont { get; } = new(FontFolder, "./#GalmuriMono11, ./#Pretendard Variable, Malgun Gothic");

    public static SolidColorBrush Brush(string role)
    {
        if(!brushes.TryGetValue(role,out var brush)) {
            var color=new ThemeColor {Value=RoleColor(role)};colors[role]=color;
            brushes[role]=brush=new SolidColorBrush();
            System.Windows.Data.BindingOperations.SetBinding(brush,SolidColorBrush.ColorProperty,new System.Windows.Data.Binding(nameof(ThemeColor.Value)){Source=color});
        }
        return brush;
    }
    private static Color RoleColor(string role)
    {
        if(SystemParameters.HighContrast) return role switch {
            "surface" or "surface-start" or "surface-end" or "solid" or "field" or "switch-off" or "hover" or "hover-strong" or "solid-hover" or "field-focus" or "accent-soft" or "accent-2-soft" or "success-soft" or "warning-soft" or "danger-soft" or "sheen" or "shade" or "shade-light" or "preview-field"=>SystemColors.WindowColor,
            "accent" or "accent-2" or "selected" or "accent-hover" or "primary-hover" or "primary-pressed"=>SystemColors.HighlightColor,
            "accent-ink"=>SystemColors.HighlightTextColor,
            // Status colours carry meaning only together with their label (rule 2): plain text colour here.
            "success" or "warning" or "danger"=>SystemColors.WindowTextColor,
            _=>SystemColors.WindowTextColor };
        if(role is "primary-hover" or "primary-pressed")return PrimaryState(role=="primary-pressed");
        if(role=="surface"&&!GlassAvailable)role="solid";
        return Parse(Current.Tokens.GetValueOrDefault("--"+role,Current.Tokens["--ink"]));
    }
    /// <summary>
    /// Primary button hover/pressed fill (parts sheet 2-1): light themes darken the accent by 11%/22%,
    /// dark themes mix it 15%/26% toward --ink. appearance.css uses the same mix with color-mix().
    /// </summary>
    private static Color PrimaryState(bool pressed)
    {
        var accent=Parse(Current.Tokens["--accent"]);
        var toward=Current.Dark?Parse(Current.Tokens["--ink"]):Colors.Black;
        double amount=Current.Dark?(pressed?.26:.15):(pressed?.22:.11);
        byte Mix(byte a,byte b)=>(byte)Math.Round(a+(b-a)*amount);
        return Color.FromRgb(Mix(accent.R,toward.R),Mix(accent.G,toward.G),Mix(accent.B,toward.B));
    }
    /// <summary>Colour roles computed from tokens rather than stored in Themes.json.</summary>
    internal static readonly string[] DerivedRoles={"primary-hover","primary-pressed"};
    public static Color Parse(string value)
    {
        if(value.Contains("rgba(",StringComparison.Ordinal)) {
            value=value[value.IndexOf("rgba(",StringComparison.Ordinal)..];
            var parts=value[5..^1].Split(',');
            return Color.FromArgb((byte)Math.Round(double.Parse(parts[3],System.Globalization.CultureInfo.InvariantCulture)*255),byte.Parse(parts[0]),byte.Parse(parts[1]),byte.Parse(parts[2]));
        }
        return (Color)ColorConverter.ConvertFromString(value);
    }
    public static void Apply(string id)
    {
        Current=Palettes.FirstOrDefault(p=>p.Id==id)??Palettes.Single(p=>p.Id==DefaultId);
        WindowMotion.StopAll();
        foreach(var pair in colors) pair.Value.Value=RoleColor(pair.Key);
        Changed?.Invoke();
    }
    public static async Task LoadAsync(string path)
    {
        settingsPath=path;
        savedId=null;
        string id=DefaultId;
        try {
            if(File.Exists(path)) {
                using var doc=JsonDocument.Parse(await File.ReadAllTextAsync(path));
                if(doc.RootElement.TryGetProperty("themeId",out var item)&&item.ValueKind==JsonValueKind.String) {
                    id=item.GetString()??DefaultId;
                    if(Palettes.Any(p=>p.Id==id))savedId=id;
                }
                // 7-5b: optional 'reducedMotion' (absent = follow Windows).
                MotionOverride=doc.RootElement.TryGetProperty("reducedMotion",out var motion)&&motion.ValueKind is JsonValueKind.True or JsonValueKind.False?motion.GetBoolean():null;
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException) { }
        Apply(id);
    }
    /// <summary>설정 › 움직임 줄이기: saves the choice with the theme and applies it at once.</summary>
    public static async Task SaveMotionAsync(bool reduced)
    {
        bool? before=MotionOverride;MotionOverride=reduced;
        try {await SaveAsync(Current.Id);}
        catch {MotionOverride=before;throw;}
    }
    public static async Task SaveAsync(string id)
    {
        bool? motionChoice=MotionOverride;
        if(!Palettes.Any(p=>p.Id==id))throw new ArgumentException("알 수 없는 테마입니다.",nameof(id));
        await saveGate.WaitAsync();
        string? temporary=null;
        try {
            string path=settingsPath;
            await Task.Run(()=> {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    // Same version-1 file; 'reducedMotion' is written only when the user chose it (7-5b).
                    if(motionChoice is bool reduced)JsonSerializer.Serialize(stream,new {version=1,themeId=id,reducedMotion=reduced});
                    else JsonSerializer.Serialize(stream,new {version=1,themeId=id});
                    stream.Flush(true);
                }
                File.Move(temporary,path,true);temporary=null;
            });
            savedId=id;Apply(id);
        }
        finally {
            if(temporary is not null) { try {File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){} }
            saveGate.Release();
        }
    }
    private static bool crispDefaults;
    /// <summary>
    /// Every window snaps layout to device pixels (so hosted WebView2 composition bitmaps are not
    /// resampled at 125%/150% scaling) and draws WPF text with Display metrics. Must run before the
    /// first Window is created; metadata can only be overridden once per process.
    /// </summary>
    private static void UseCrispRendering()
    {
        if(crispDefaults)return;crispDefaults=true;
        try {
            FrameworkElement.UseLayoutRoundingProperty.OverrideMetadata(typeof(Window),new FrameworkPropertyMetadata(true,FrameworkPropertyMetadataOptions.Inherits|FrameworkPropertyMetadataOptions.AffectsMeasure));
            TextOptions.TextFormattingModeProperty.OverrideMetadata(typeof(Window),new FrameworkPropertyMetadata(TextFormattingMode.Display,FrameworkPropertyMetadataOptions.Inherits|FrameworkPropertyMetadataOptions.AffectsMeasure|FrameworkPropertyMetadataOptions.AffectsRender));
        }
        catch(ArgumentException){}catch(InvalidOperationException){}
    }
    public static void Install(Application application)
    {
        UseCrispRendering();
        foreach(string role in Current.Tokens.Keys.Select(k=>k[2..]).Concat(DerivedRoles)) application.Resources["Theme."+role]=Brush(role);
        application.Resources["Theme.Font"]=Font;application.Resources["Theme.PixelFont"]=PixelFont;application.Resources["Theme.PixelMonoFont"]=PixelMonoFont;
        Icons.Install(application);
        application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source=new Uri("/DesktopAgent;component/Appearance/Controls.xaml",UriKind.Relative) });
        application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source=new Uri("/DesktopAgent;component/Appearance/DetailedControls.xaml",UriKind.Relative) });
        SystemParameters.StaticPropertyChanged+=(_,e)=> {
            if(e.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.ClientAreaAnimation)) application.Dispatcher.InvokeAsync(()=>Apply(Current.Id));
        };
        void EffectsChanged() {if(!application.Dispatcher.HasShutdownStarted)application.Dispatcher.InvokeAsync(()=>Apply(Current.Id));}
        effectSettings.AdvancedEffectsEnabledChanged+=(_,_)=>EffectsChanged();
        Windows.System.Power.PowerManager.EnergySaverStatusChanged+=(_,_)=>EffectsChanged();
        System.Windows.EventManager.RegisterClassHandler(typeof(FrameworkElement),FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,_)=> {
            if(sender is FrameworkElement element && (Window.GetWindow(element) is ProductWindow || Window.GetWindow(element) is Features.Notifications.CharacterNotificationBubbleWindow || Window.GetWindow(element) is CharacterWindow)) ThemeElements.Apply(element);
        }),true);
        System.Windows.EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Calendar),FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,_)=>ThemeElements.ApplyCalendar((System.Windows.Controls.Calendar)sender)),true);
    }
}
