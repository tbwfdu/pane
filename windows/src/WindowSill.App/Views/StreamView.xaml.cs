using System.ComponentModel;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;
using WindowSill.App.Services;
using WindowSill.App.ViewModels;
using WindowSill.Core.Input;
using WindowSill.Core.Wire;

namespace WindowSill.App.Views;

/// <summary>
/// The stream screen. This PC's mouse, wheel and keyboard become kind 8 input in the streamed
/// frame's fractions (StreamInputView.swift's job): the picture is drawn uniformly, so the frame's
/// rectangle inside the panel is computed from the SPS's size, and a drag that leaves the frame is
/// clamped to its edge. While the picture has focus every key goes to the Mac, except Ctrl+Alt+Shift
/// shortcuts and F11, which stay Window Sill's, and Alt+F4, Alt+Tab, Ctrl+Alt+Del and Win+L, which
/// stay Windows'.
/// </summary>
public sealed partial class StreamView : UserControl
{
    readonly KeyboardTranslator keyboard = new();
    readonly DispatcherTimerWrapper viewportTimer;
    SessionViewModel? session;
    MainWindow? host;
    KeyboardHook? hook;
    bool leftDown, rightDown;
    bool pointerInside, systemCursorHidden, holdingDisplay;
    (double X, double Y)? lastPointer;
    SettingsWindow? settingsWindow;

    public StreamView()
    {
        InitializeComponent();
        viewportTimer = new DispatcherTimerWrapper(TimeSpan.FromMilliseconds(200), SendViewport);

        Surface.PointerMoved += OnPointerMoved;
        Surface.PointerPressed += OnPointerPressed;
        Surface.PointerReleased += OnPointerReleased;
        Surface.PointerCanceled += (_, _) => ReleaseButtons();
        Surface.PointerCaptureLost += (_, _) => ReleaseButtons();
        Surface.PointerWheelChanged += OnWheel;
        Surface.PointerEntered += (_, _) => { pointerInside = true; UpdateSystemCursor(); };
        Surface.PointerExited += (_, _) => { pointerInside = false; UpdateSystemCursor(); CursorImage.Visibility = Visibility.Collapsed; };
        Surface.AddHandler(PreviewKeyDownEvent, new KeyEventHandler(OnKeyDown), true);
        Surface.AddHandler(PreviewKeyUpEvent, new KeyEventHandler(OnKeyUp), true);
        Surface.CharacterReceived += OnCharacter;
        Surface.LostFocus += (_, _) => Send(keyboard.ReleaseAll());
        Surface.GotFocus += (_, _) => keyboard.Layout = AppSettings.Current.ModifierLayout;
    }

    // MARK: Wiring

    public MainWindow? Host
    {
        get => host;
        set
        {
            host = value;
            if (host is null) return;
            hook = new KeyboardHook(host.Hwnd)
            {
                Active = () => session is not null && Surface.FocusState != FocusState.Unfocused && AppSettings.Current.SendWindowsKey,
            };
            hook.Key += (vk, scan, extended, down) => DispatcherQueue.TryEnqueue(() =>
            {
                if (down) Send(keyboard.KeyDown(vk, scan, extended, false).Events);
                else Send(keyboard.KeyUp(vk, scan, extended));
            });
            hook.Install();
            host.Activated += (_, e) =>
            {
                if (e.WindowActivationState == WindowActivationState.Deactivated) Send(keyboard.ReleaseAll());
            };
            host.VisibilityChanged += (_, e) => UpdateDisplayHold(e.Visible);
        }
    }

    public SessionViewModel? Session
    {
        get => session;
        set
        {
            if (session is not null)
            {
                session.PropertyChanged -= OnSessionChanged;
                session.ViewportWanted -= SendViewport;
            }
            session = value;
            Bindings.Update();
            MenuBar.Children.Clear();
            builtMenus = null;
            CursorImage.Visibility = Visibility.Collapsed;
            MacPointerDot.Visibility = Visibility.Collapsed;
            if (session is null)
            {
                Player.SetMediaPlayer(null);
                UpdateDisplayHold(false);
                settingsWindow?.Close();
                return;
            }
            Player.SetMediaPlayer(session.Video.Player);
            session.PropertyChanged += OnSessionChanged;
            session.ViewportWanted += SendViewport;
            session.Video.SizeChanged += SendViewport;
            UpdateDisplayHold(true);
            SendViewport();
            Surface.Focus(FocusState.Programmatic);
        }
    }

    public void Detach()
    {
        hook?.Dispose();
        UpdateDisplayHold(false);
        settingsWindow?.Close();
    }

    void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SessionViewModel.TopMenu): BuildMenuBar(); break;
            case nameof(SessionViewModel.CursorImage): CursorImage.Source = session?.CursorImage; UpdateSystemCursor(); break;
            case nameof(SessionViewModel.MacPointer): PlaceMacPointer(); break;
            case nameof(SessionViewModel.IsConnected): SendViewport(); break;
        }
        keyboard.HostKeyRepeat = session?.HostKeyRepeat;
    }

    void UpdateDisplayHold(bool want)
    {
        want = want && session is not null && AppSettings.Current.KeepDisplayAwake;
        if (want == holdingDisplay) return;
        holdingDisplay = want;
        if (want) DisplaySleep.Hold(); else DisplaySleep.Release();
    }

    // MARK: Geometry

    (double X, double Y, double Width, double Height) FrameRect()
    {
        var (w, h) = session?.Video.VideoSize ?? (0, 0);
        return PointerMath.FittedRect(Surface.ActualWidth, Surface.ActualHeight, w, h);
    }

    void OnStreamAreaSizeChanged(object sender, SizeChangedEventArgs e) => viewportTimer.Restart();

    /// <summary>The panel's size in device points, Aa's scale and this display's rate (kind 9).</summary>
    void SendViewport()
    {
        if (session is null || host is null) return;
        var fps = Native.RefreshRate(host.Hwnd) >= 100 ? 120 : 60;
        if (Viewport.Held(StreamArea.ActualWidth, StreamArea.ActualHeight, session.Scale, fps) is { } v)
            _ = session.Model.SendViewport(v);
    }

    // MARK: Pointer

    void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(Surface).Position;
        PlaceCursor(p.X, p.Y);
        bool dragging = leftDown || rightDown;
        if (PointerMath.Normalize(p.X, p.Y, FrameRect(), clamp: dragging) is { } f)
        {
            lastPointer = f;
            SendInput(new InputEvent.Pointer(PointerAction.Move, f.X, f.Y));
        }
        PlaceMacPointer();
    }

    void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        Surface.Focus(FocusState.Pointer);
        var point = e.GetCurrentPoint(Surface);
        if (PointerMath.Normalize(point.Position.X, point.Position.Y, FrameRect(), clamp: false) is not { } f) return;
        Surface.CapturePointer(e.Pointer);
        var kind = point.Properties.PointerUpdateKind;
        // Touch and pen act as the left button.
        if (kind == PointerUpdateKind.RightButtonPressed) { rightDown = true; SendInput(new InputEvent.Pointer(PointerAction.RightDown, f.X, f.Y)); }
        else if (kind is PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.Other) { leftDown = true; SendInput(new InputEvent.Pointer(PointerAction.LeftDown, f.X, f.Y)); }
        e.Handled = true;
    }

    void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Surface);
        var f = PointerMath.Normalize(point.Position.X, point.Position.Y, FrameRect(), clamp: true) ?? lastPointer ?? (0.5, 0.5);
        var kind = point.Properties.PointerUpdateKind;
        if (kind == PointerUpdateKind.RightButtonReleased && rightDown) { rightDown = false; SendInput(new InputEvent.Pointer(PointerAction.RightUp, f.X, f.Y)); }
        else if (leftDown && kind is PointerUpdateKind.LeftButtonReleased or PointerUpdateKind.Other) { leftDown = false; SendInput(new InputEvent.Pointer(PointerAction.LeftUp, f.X, f.Y)); }
        if (!leftDown && !rightDown) Surface.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    /// <summary>A button held as the pointer went away (capture lost) goes up, or the Mac would keep dragging.</summary>
    void ReleaseButtons()
    {
        var f = lastPointer ?? (0.5, 0.5);
        if (leftDown) { leftDown = false; SendInput(new InputEvent.Pointer(PointerAction.LeftUp, f.X, f.Y)); }
        if (rightDown) { rightDown = false; SendInput(new InputEvent.Pointer(PointerAction.RightUp, f.X, f.Y)); }
    }

    void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Surface);
        var rect = FrameRect();
        if (PointerMath.Normalize(point.Position.X, point.Position.Y, rect, clamp: false) is not { } f) return;
        var (dx, dy) = PointerMath.WheelToScroll(point.Properties.MouseWheelDelta, point.Properties.IsHorizontalMouseWheel, rect.Width, rect.Height);
        SendInput(new InputEvent.Scroll(f.X, f.Y, dx, dy));
        e.Handled = true;
    }

    // MARK: The Mac's cursor, drawn in place of this PC's over the picture

    void PlaceCursor(double x, double y)
    {
        if (session?.Cursor is not { } shape || session.CursorImage is null) { CursorImage.Visibility = Visibility.Collapsed; return; }
        bool inFrame = PointerMath.Normalize(x, y, FrameRect(), clamp: false) is not null;
        CursorImage.Visibility = inFrame ? Visibility.Visible : Visibility.Collapsed;
        CursorImage.Width = shape.Width;
        CursorImage.Height = shape.Height;
        Canvas.SetLeft(CursorImage, x - shape.HotX);
        Canvas.SetTop(CursorImage, y - shape.HotY);
        UpdateSystemCursor(inFrame);
    }

    void UpdateSystemCursor(bool? inFrame = null)
    {
        bool hide = pointerInside && session?.CursorImage is not null && (inFrame ?? CursorImage.Visibility == Visibility.Visible);
        if (hide == systemCursorHidden) return;
        systemCursorHidden = hide;
        Native.ShowCursor(!hide);
    }

    /// <summary>The Mac's pointer while something else moves it (the Mac's own mouse, another device): a dot.</summary>
    void PlaceMacPointer()
    {
        if (session?.MacPointer?.Position is not { } p || pointerInside) { MacPointerDot.Visibility = Visibility.Collapsed; return; }
        var r = FrameRect();
        Canvas.SetLeft(MacPointerDot, r.X + p.X * r.Width - 6);
        Canvas.SetTop(MacPointerDot, r.Y + p.Y * r.Height - 6);
        MacPointerDot.Visibility = Visibility.Visible;
    }

    // MARK: Keyboard

    static bool Held(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    /// <summary>Keys Window Sill keeps: F11, Ctrl+Alt+Shift shortcuts, and Alt+F4 / Alt+Tab, which are Windows'.</summary>
    static bool KeptHere(VirtualKey key)
    {
        if (key == VirtualKey.F11) return true;
        bool ctrl = Held(VirtualKey.Control), alt = Held(VirtualKey.Menu), shift = Held(VirtualKey.Shift);
        if (ctrl && alt && shift && key is not (VirtualKey.Control or VirtualKey.Menu or VirtualKey.Shift)) return true;
        return alt && key is VirtualKey.F4 or VirtualKey.Tab;
    }

    void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (session is null || KeptHere(e.Key)) return;
        var (events, handled) = keyboard.KeyDown((int)e.Key, e.KeyStatus.ScanCode, e.KeyStatus.IsExtendedKey, e.KeyStatus.WasKeyDown);
        Send(events);
        // Handled stops Tab and the arrows moving focus, and Alt opening the window's menu.
        if (handled || events.Count > 0) e.Handled = true;
    }

    void OnKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (session is null) return;
        var events = keyboard.KeyUp((int)e.Key, e.KeyStatus.ScanCode, e.KeyStatus.IsExtendedKey);
        Send(events);
        if (events.Count > 0) e.Handled = true;
    }

    /// <summary>The text path: a Mac from before key repeat, and input methods' results.</summary>
    void OnCharacter(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (session is null || (keyboard.HostKeyRepeat ?? 0) >= 1) return;
        if (keyboard.Text(e.Character.ToString()) is { } text) { SendInput(text); e.Handled = true; }
    }

    void Send(IReadOnlyList<InputEvent> events)
    {
        foreach (var e in events) SendInput(e);
    }

    void SendInput(InputEvent e)
    {
        if (session is { IsConnected: true } s) _ = s.Model.SendInput(e);
    }

    // MARK: The Mac's menus

    string? builtMenus;

    void BuildMenuBar()
    {
        // The Mac sends the top level again with every new version; rebuild only when what shows changed.
        var top = session?.TopMenu;
        var shape = top is null ? null : $"{top.Version}|{top.App}|{top.Stale}|{top.Note}|" +
            string.Join("|", (top.Menus ?? []).Select(m => $"{m.Id}:{m.Title}:{m.Enabled}"));
        if (shape == builtMenus) return;
        builtMenus = shape;
        MenuBar.Children.Clear();
        if (top is null) return;
        if (top.App is { Length: > 0 } app)
            MenuBar.Children.Add(new TextBlock { Text = app, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0) });
        foreach (var item in top.Menus ?? [])
        {
            if (item.Id is not { } id || item.Title is not { Length: > 0 } title) continue;
            var flyout = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
            flyout.Items.Add(new MenuFlyoutItem { Text = "Loading…", IsEnabled = false });
            var version = top.Version;
            flyout.Opening += async (_, _) => await FillAsync(flyout.Items, version, id, title, depth: 0);
            var button = new Button
            {
                Content = title, Flyout = flyout, Style = (Style)Application.Current.Resources["MenuTitleButtonStyle"],
                IsEnabled = item.Enabled != false && top.Stale != true,
            };
            AutomationPropertiesHelper.SetName(button, $"{title} menu");
            MenuBar.Children.Add(button);
        }
        if (top.Note is { Length: > 0 } note)
            MenuBar.Children.Add(new TextBlock { Text = note, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"], VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) });
    }

    /// <summary>One menu's items, fetched when it opens (kind 27); submenus fetched with it, a few levels deep.</summary>
    async Task FillAsync(IList<MenuFlyoutItemBase> into, int? version, string id, string title, int depth)
    {
        if (session is null) return;
        var answer = await session.Model.FetchMenuAsync(version, id, title);
        into.Clear();
        if (answer?.Items is not { } items)
        {
            into.Add(new MenuFlyoutItem { Text = answer?.Note ?? "The menus changed. Open the menu again.", IsEnabled = false });
            return;
        }
        bool stale = answer.Stale == true;
        foreach (var item in items)
        {
            if (item.Separator == true) { into.Add(new MenuFlyoutSeparator()); continue; }
            if (item.Id is not { } itemId || item.Title is not { } itemTitle) continue;
            bool enabled = item.Enabled != false && !stale;
            if (item.Submenu == true)
            {
                var sub = new MenuFlyoutSubItem { Text = itemTitle, IsEnabled = enabled };
                sub.Items.Add(new MenuFlyoutItem { Text = "Loading…", IsEnabled = false });
                into.Add(sub);
                if (depth < 2 && enabled) _ = FillAsync(sub.Items, version, itemId, itemTitle, depth + 1);
                continue;
            }
            MenuFlyoutItem entry = item.Mark is { Length: > 0 } mark
                ? new ToggleMenuFlyoutItem { Text = itemTitle, IsChecked = mark == "✓" }
                : new MenuFlyoutItem { Text = itemTitle };
            entry.IsEnabled = enabled;
            if (item.Key is { Length: > 0 } key) entry.KeyboardAcceleratorTextOverride = key;
            entry.Click += async (_, _) =>
            {
                if (session is null) return;
                var pressed = await session.Model.PressMenuItemAsync(version, itemId, itemTitle);
                if (pressed?.Pressed != true && pressed?.Note is { Length: > 0 } why) session.Notice = why;
                Surface.Focus(FocusState.Programmatic);
            };
            into.Add(entry);
        }
        if (answer.More is int more && more > 0) into.Add(new MenuFlyoutItem { Text = $"{more} more on the Mac", IsEnabled = false });
    }

    // MARK: Sidebar and strip

    void OnWindowClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is WindowItemViewModel w) session?.SelectWindowCommand.Execute(w);
        Surface.Focus(FocusState.Programmatic);
    }

    void OnOpenAppClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is OpenAppViewModel a) session?.ShowAppCommand.Execute(a);
        Surface.Focus(FocusState.Programmatic);
    }

    /// <summary>Right-click on an open app: each of its windows, to show, close, minimize or make full screen.</summary>
    void OnOpenAppMenuOpening(object? sender, object e)
    {
        if (sender is not MenuFlyout menu || (menu.Target as FrameworkElement)?.DataContext is not OpenAppViewModel app) return;
        menu.Items.Clear();
        foreach (var w in app.AppWindows)
        {
            var sub = new MenuFlyoutSubItem { Text = w.Title };
            void Add(string text, string glyph, Action act)
            {
                var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
                item.Click += (_, _) => act();
                sub.Items.Add(item);
            }
            Add("Show", "\uE8A7", () => session?.SelectWindowCommand.Execute(w));
            Add("Close", "\uE711", () => session?.CloseWindowCommand.Execute(w));
            Add("Minimize", "\uE921", () => session?.MinimizeWindowCommand.Execute(w));
            Add("Full Screen on the Mac", "\uE740", () => session?.FullScreenWindowCommand.Execute(w));
            menu.Items.Add(sub);
        }
    }

    void OnAppClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is AppItemViewModel a) session?.LaunchCommand.Execute(a);
    }

    void OnTogglePane(object sender, RoutedEventArgs e) => Split.IsPaneOpen = !Split.IsPaneOpen;
    void OnPaste(object sender, RoutedEventArgs e) { session?.PasteCommand.Execute(null); Surface.Focus(FocusState.Programmatic); }
    void OnGesture(object sender, RoutedEventArgs e) => session?.GestureCommand.Execute((sender as FrameworkElement)?.Tag as string);
    void OnFloatOnTop(object sender, RoutedEventArgs e) { if (host is not null) host.FloatOnTop = FloatOnTopItem.IsChecked; }
    void OnFullScreen(object sender, RoutedEventArgs e) => host?.ToggleFullScreen();
    void OnRequestKeyframe(object sender, RoutedEventArgs e) => _ = session?.Model.RequestKeyframe();

    async void OnDisconnect(object sender, RoutedEventArgs e)
    {
        if (host is not null) await host.ViewModel.DisconnectCommand.ExecuteAsync(null);
    }

    void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        if (session is null) return;
        if (settingsWindow is null)
        {
            settingsWindow = new SettingsWindow(session);
            settingsWindow.Closed += (_, _) => settingsWindow = null;
        }
        settingsWindow.Activate();
    }

    // MARK: x:Bind helpers

    public static string SearchPrompt(string? mac) => string.IsNullOrEmpty(mac) ? "Search apps" : $"Search apps on {mac}";

    public static Windows.UI.Text.FontWeight Weight(bool active) => active ? FontWeights.SemiBold : FontWeights.Normal;

    public static Brush Chip(bool active) => (Brush)Application.Current.Resources[active ? "SubtleFillColorSecondaryBrush" : "SubtleFillColorTransparentBrush"];
}

/// <summary>A restartable one-shot timer on the UI thread (the viewport waits for a resize to settle).</summary>
sealed class DispatcherTimerWrapper
{
    readonly DispatcherTimer timer = new();

    public DispatcherTimerWrapper(TimeSpan interval, Action action)
    {
        timer.Interval = interval;
        timer.Tick += (_, _) => { timer.Stop(); action(); };
    }

    public void Restart() { timer.Stop(); timer.Start(); }
}

static class AutomationPropertiesHelper
{
    public static void SetName(DependencyObject o, string name) => Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(o, name);
}
