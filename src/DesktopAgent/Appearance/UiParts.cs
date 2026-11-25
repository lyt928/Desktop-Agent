using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DesktopAgent.Appearance;

/// <summary>
/// Shared parts (design rule 2-1). Styles live in Controls.xaml; this class holds the attached
/// properties they read.
/// <list type="bullet">
/// <item>Buttons: Style="{StaticResource Ui.Button.Primary}" (also Ui.Button, Ui.Button.Quiet, Ui.Button.Danger,
/// Ui.Button.Icon, Ui.Button.Action) and a:UiPart.Icon="plus" for a Lucide icon before the label.</item>
/// <item>Inputs: a:UiPart.Invalid="True" on a TextBox/ComboBox shows the error border; put the message in a
/// TextBlock with Style Ui.FieldError right below it. Labels above a field use Ui.FieldLabel.</item>
/// </list>
/// </summary>
public static class UiPart
{
    /// <summary>Set by every Ui.* button style. ThemeElements leaves these buttons' padding and border alone.</summary>
    public static readonly DependencyProperty KindProperty=DependencyProperty.RegisterAttached("Kind",typeof(string),typeof(UiPart),new PropertyMetadata(null));
    public static string? GetKind(DependencyObject element)=>(string?)element.GetValue(KindProperty);
    public static void SetKind(DependencyObject element,string? value)=>element.SetValue(KindProperty,value);

    /// <summary>Lucide icon name drawn before a button's label (16px), or alone in Ui.Button.Icon.</summary>
    public static readonly DependencyProperty IconProperty=DependencyProperty.RegisterAttached("Icon",typeof(string),typeof(UiPart),new PropertyMetadata(null));
    public static string? GetIcon(DependencyObject element)=>(string?)element.GetValue(IconProperty);
    public static void SetIcon(DependencyObject element,string? value)=>element.SetValue(IconProperty,value);

    /// <summary>Error state of an input: danger border and a faint danger band around it.</summary>
    public static readonly DependencyProperty InvalidProperty=DependencyProperty.RegisterAttached("Invalid",typeof(bool),typeof(UiPart),new PropertyMetadata(false));
    public static bool GetInvalid(DependencyObject element)=>(bool)element.GetValue(InvalidProperty);
    public static void SetInvalid(DependencyObject element,bool value)=>element.SetValue(InvalidProperty,value);

    /// <summary>Hover tint layered over a button's own background (the default button: field + hover-strong).</summary>
    public static readonly DependencyProperty TintProperty=DependencyProperty.RegisterAttached("Tint",typeof(System.Windows.Media.Brush),typeof(UiPart),new PropertyMetadata(null));
    public static System.Windows.Media.Brush? GetTint(DependencyObject element)=>(System.Windows.Media.Brush?)element.GetValue(TintProperty);
    public static void SetTint(DependencyObject element,System.Windows.Media.Brush? value)=>element.SetValue(TintProperty,value);
}

/// <summary>
/// Empty state (rule 2-1): 20px icon in a 40px accent-soft circle, a one-line title, what the user can do,
/// and one button as Content. Example:
/// &lt;a:EmptyState Icon="message-circle" Title="아직 대화 없음" Text="공지를 붙여넣어 일정 만들기"&gt;&lt;Button Content="공지 붙여넣기"/&gt;&lt;/a:EmptyState&gt;
/// </summary>
public class EmptyState : ContentControl
{
    static EmptyState()=>DefaultStyleKeyProperty.OverrideMetadata(typeof(EmptyState),new FrameworkPropertyMetadata(typeof(EmptyState)));
    public static readonly DependencyProperty IconProperty=DependencyProperty.Register(nameof(Icon),typeof(string),typeof(EmptyState),new PropertyMetadata(null));
    public static readonly DependencyProperty TitleProperty=DependencyProperty.Register(nameof(Title),typeof(string),typeof(EmptyState),new PropertyMetadata(null));
    public static readonly DependencyProperty TextProperty=DependencyProperty.Register(nameof(Text),typeof(string),typeof(EmptyState),new PropertyMetadata(null));
    public string? Icon {get=>(string?)GetValue(IconProperty);set=>SetValue(IconProperty,value);}
    public string? Title {get=>(string?)GetValue(TitleProperty);set=>SetValue(TitleProperty,value);}
    public string? Text {get=>(string?)GetValue(TextProperty);set=>SetValue(TextProperty,value);}
}

public enum StatusKind { Info, Success, Warning, Error }

/// <summary>
/// Status line, plan B of rule 2-1: a Galmuri Mono 12px tag (알림·완료·주의·오류) is the only coloured part,
/// the message is body colour, and an optional text action sits at the right as "[다시 시도]".
/// No fill, box or large icon. Handle the action with <see cref="ActionCommand"/> or <see cref="ActionClick"/>.
/// </summary>
public class StatusLine : Control
{
    static StatusLine()=>DefaultStyleKeyProperty.OverrideMetadata(typeof(StatusLine),new FrameworkPropertyMetadata(typeof(StatusLine)));
    public static readonly DependencyProperty KindProperty=DependencyProperty.Register(nameof(Kind),typeof(StatusKind),typeof(StatusLine),new PropertyMetadata(StatusKind.Info));
    public static readonly DependencyProperty TextProperty=DependencyProperty.Register(nameof(Text),typeof(string),typeof(StatusLine),new PropertyMetadata(null));
    public static readonly DependencyProperty ActionTextProperty=DependencyProperty.Register(nameof(ActionText),typeof(string),typeof(StatusLine),new PropertyMetadata(null));
    public static readonly DependencyProperty ActionCommandProperty=DependencyProperty.Register(nameof(ActionCommand),typeof(ICommand),typeof(StatusLine),new PropertyMetadata(null));
    public static readonly RoutedEvent ActionClickEvent=EventManager.RegisterRoutedEvent(nameof(ActionClick),RoutingStrategy.Bubble,typeof(RoutedEventHandler),typeof(StatusLine));
    public StatusKind Kind {get=>(StatusKind)GetValue(KindProperty);set=>SetValue(KindProperty,value);}
    public string? Text {get=>(string?)GetValue(TextProperty);set=>SetValue(TextProperty,value);}
    /// <summary>Verb only ("다시 시도"); the brackets are added by the template.</summary>
    public string? ActionText {get=>(string?)GetValue(ActionTextProperty);set=>SetValue(ActionTextProperty,value);}
    public ICommand? ActionCommand {get=>(ICommand?)GetValue(ActionCommandProperty);set=>SetValue(ActionCommandProperty,value);}
    public event RoutedEventHandler ActionClick {add=>AddHandler(ActionClickEvent,value);remove=>RemoveHandler(ActionClickEvent,value);}
    private Button? action;
    public override void OnApplyTemplate()
    {
        if(action is not null)action.Click-=OnAction;
        base.OnApplyTemplate();
        action=GetTemplateChild("PART_Action") as Button;
        if(action is not null)action.Click+=OnAction;
    }
    private void OnAction(object sender,RoutedEventArgs e)=>RaiseEvent(new RoutedEventArgs(ActionClickEvent,this));
}
