using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using DesktopAgent.Character;
using DesktopAgent.Platform;

namespace DesktopAgent;

/// <summary>
/// docs/features/duck-motion.md §12: pointer over the duck → it stops and looks up, and a pill-shaped bar appears under it
/// (chat · pin). Leaving the duck and the bar for 0.6 s hides the bar and the duck goes back to what it was doing.
/// Pinned, it sits where it is; the pin state and place are saved and restored at the next start.
/// </summary>
public partial class CharacterWindow
{
    private readonly DispatcherTimer toolBarLeave = new() { Interval = TimeSpan.FromSeconds(.6) };
    private readonly DispatcherTimer placeSave = new() { Interval = TimeSpan.FromSeconds(1) };
    private System.Threading.Tasks.Task<DuckPlacePreferences> placeLoad = System.Threading.Tasks.Task.FromResult(new DuckPlacePreferences());
    private double feetCenterX = SpriteSheetData.Size / 2.0; // art pixels, from the sheet's idle frame
    public bool IsPinned => Director.Pinned;
    public bool IsToolBarVisible => ToolBarPopup.IsOpen;

    // Manual control keeps its own ManualBar; no bar over the menu, a file being dragged in, the entrance or a drag.
    private bool CanShowToolBar => IsVisible && !menuOpen && !storageDragOver && Mode != CompanionMode.Manual &&
        entranceStarted && Director.Activity is not (DuckActivity.Entering or DuckActivity.Dragging);

    private void SetUpToolBar()
    {
        placeLoad = DuckPlace.LoadAsync();
        MouseEnter += (_, _) => PointerIn();
        MouseLeave += (_, _) => PointerOut();
        ToolBarCard.MouseEnter += (_, _) => PointerIn();
        ToolBarCard.MouseLeave += (_, _) => PointerOut();
        toolBarLeave.Tick += (_, _) =>
        {
            toolBarLeave.Stop();
            if (IsMouseOver || ToolBarCard.IsMouseOver) return;
            HideToolBar();
            Director.SetHover(false);
            Render();
        };
        // Like the notice bubble: the bar can be clicked but never takes activation.
        ToolBarPopup.Opened += (_, _) =>
        {
            if (PresentationSource.FromVisual(ToolBarCard) is HwndSource source) NativeWindow.Configure(source.Handle);
        };
        PinButton.Click += (_, _) => TogglePin();
        // Chat: the place is kept for the coming chat; for now the tooltip says it is not ready, and nothing opens.
        placeSave.Tick += (_, _) => { placeSave.Stop(); SavePlace(); };
        LocationChanged += (_, _) =>
        {
            if (ToolBarPopup.IsOpen) { ToolBarPopup.HorizontalOffset += 1; ToolBarPopup.HorizontalOffset -= 1; }
            if (Director.Pinned) { placeSave.Stop(); placeSave.Start(); } // dragged, moved by hand, returned by the tray
        };
        Closed += (_, _) => { toolBarLeave.Stop(); placeSave.Stop(); ToolBarPopup.IsOpen = false; };
        UpdatePinLook();
    }

    /// <summary>Start: a pinned duck comes back to its saved place (no walk-in) and greets, then sits down.</summary>
    private async System.Threading.Tasks.Task<bool> RestorePinnedAsync(IntPtr handle)
    {
        var place = await placeLoad;
        if (!place.Pinned) return false;
        Director.SetPinned(true, animate: false);
        UpdatePinLook();
        if (handle != IntPtr.Zero && place.X is int x && place.Y is int y) NativeWindow.PlaceAt(handle, x, y);
        return true;
    }

    private void PointerIn()
    {
        toolBarLeave.Stop();
        if (!Director.Hovered) { Director.SetHover(true); Render(); }
        ShowToolBar();
    }

    private void PointerOut() { toolBarLeave.Stop(); toolBarLeave.Start(); }

    private void ShowToolBar()
    {
        if (!CanShowToolBar || ToolBarPopup.IsOpen) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        // Under the duck; above it when the work area has no room below. The duck itself never moves for the bar.
        var bounds = NativeWindow.Bounds(handle);
        var work = Forms.Screen.FromHandle(handle).WorkingArea;
        bool below = bounds.Bottom + (int)Math.Ceiling((ToolBarCard.Height + 4) * VisualTreeHelperDpi()) <= work.Bottom;
        ToolBarPopup.Placement = below ? PlacementMode.Bottom : PlacementMode.Top;
        ToolBarPopup.VerticalOffset = below ? 2 : -2;
        // Below: centred on the feet (mirrored when the duck faces right). Above: centred on the window.
        double center = ActualWidth / 2;
        if (below && sheet is not null)
        {
            double feet = Director.Direction > 0 ? SpriteSheetData.Size - feetCenterX : feetCenterX;
            center = feet / SpriteSheetData.Size * duckSize;
        }
        ToolBarPopup.HorizontalOffset = center - ToolBarCard.Width / 2;
        ToolBarPopup.IsOpen = true;
        UpdateTimerBadgeVisibility(); // the badge sits where the bar is; it steps aside while the bar is up
        // M2 'sub': 6px rise + fade, 160 ms; reduced motion shows it at once.
        if (Appearance.AppTheme.ReducedMotion) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ToolBarCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Appearance.MotionTokens.Sub) { EasingFunction = ease });
        ToolBarShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(Appearance.MotionTokens.SlideSmall, 0, Appearance.MotionTokens.Sub) { EasingFunction = ease });
    }

    private void HideToolBar()
    {
        toolBarLeave.Stop();
        if (!ToolBarPopup.IsOpen) return;
        ToolBarPopup.IsOpen = false;
        ToolBarCard.BeginAnimation(OpacityProperty, null); ToolBarCard.Opacity = 1;
        ToolBarShift.BeginAnimation(TranslateTransform.YProperty, null); ToolBarShift.Y = 0;
        UpdateTimerBadgeVisibility();
    }

    private void TogglePin()
    {
        Director.SetPinned(!Director.Pinned);
        UpdatePinLook();
        SavePlace();
        Render();
    }

    /// <summary>Pin on: the right half gets the soft accent fill and an accent icon.</summary>
    private void UpdatePinLook()
    {
        bool on = Director.Pinned;
        if (on)
        {
            PinButton.SetResourceReference(Control.BackgroundProperty, "Theme.accent-soft");
            PinButton.SetResourceReference(Control.ForegroundProperty, "Theme.accent-text");
        }
        else { PinButton.ClearValue(Control.BackgroundProperty); PinButton.ClearValue(Control.ForegroundProperty); }
        PinButton.ToolTip = on ? "고정 풀기" : "이 자리에 고정";
        AutomationProperties.SetItemStatus(PinButton, on ? "켜짐" : "꺼짐");
    }

    private void SavePlace()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        var bounds = NativeWindow.Bounds(handle);
        _ = DuckPlace.SaveAsync(new DuckPlacePreferences(Director.Pinned, bounds.X, bounds.Y));
    }
}
