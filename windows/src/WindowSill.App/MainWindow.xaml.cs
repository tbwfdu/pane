using System.ComponentModel;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WindowSill.App.ViewModels;
using WinRT.Interop;

namespace WindowSill.App;

/// <summary>One window, one session: the connect screen until a Mac is connected, then its stream.</summary>
public sealed partial class MainWindow : Window
{
    public MainViewModel ViewModel { get; }
    public nint Hwnd { get; }

    public MainWindow()
    {
        InitializeComponent();
        Hwnd = WindowNative.GetWindowHandle(this);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "WindowSill.ico"));
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        // 1440 × 920 effective pixels, centred, within 90% of the display's work area.
        Services.WindowSizing.Fit(AppWindow, Hwnd, 1440, 920);

        ViewModel = new MainViewModel(DispatcherQueue, App.Identity, App.Browser);
        ConnectScreen.ViewModel = ViewModel;
        StreamScreen.Host = this;
        ViewModel.PropertyChanged += OnViewModelChanged;
        Closed += async (_, _) =>
        {
            StreamScreen.Detach();
            await ViewModel.DisposeAsync();
        };
    }

    void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.Session)) return;
        var session = ViewModel.Session;
        StreamScreen.Session = session;
        ConnectScreen.Visibility = session is null ? Visibility.Visible : Visibility.Collapsed;
        StreamScreen.Visibility = session is null ? Visibility.Collapsed : Visibility.Visible;
        SubtitleText.Text = session is null ? "" : session.MacName;
        if (session is not null)
            session.PropertyChanged += (_, pe) => { if (pe.PropertyName == nameof(SessionViewModel.MacName)) SubtitleText.Text = session.MacName; };
        if (session is null && AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
            AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
    }

    void OnNewWindow(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        App.Current.NewWindow();
    }

    void OnToggleFullScreen(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        ToggleFullScreen();
    }

    public void ToggleFullScreen()
    {
        var full = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
        AppWindow.SetPresenter(full ? AppWindowPresenterKind.Overlapped : AppWindowPresenterKind.FullScreen);
        AppTitleBar.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
    }

    public bool IsFullScreen => AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;

    /// <summary>View › Float on Top (the Mac client's Picture in Picture counterpart).</summary>
    public bool FloatOnTop
    {
        get => AppWindow.Presenter is OverlappedPresenter { IsAlwaysOnTop: true };
        set { if (AppWindow.Presenter is OverlappedPresenter p) p.IsAlwaysOnTop = value; }
    }

    /// <summary>A sill:// link from another app: shown, and paired only on the person's confirmation.</summary>
    public async void OfferLink(string link)
    {
        var parsed = Core.Pairing.PairLink.Parse(link).Link;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = "Pair with this Mac?",
            Content = parsed is null
                ? "This link isn’t a working Sill pairing link."
                : $"Another app opened a Sill pairing link for “{parsed.Name}”. Pair this PC with it only if you started this on your own Mac.",
            PrimaryButtonText = parsed is null ? null : "Pair",
            CloseButtonText = parsed is null ? "OK" : "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (Root.XamlRoot is null) await Task.Delay(300);   // the window's first layout
        dialog.XamlRoot = Root.XamlRoot;
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await ViewModel.OpenLinkAsync(link);
    }
}
