using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;
using WindowSill.App.Services;
using WindowSill.Core.Identity;
using WindowSill.Core.Session;

namespace WindowSill.App;

/// <summary>
/// Window Sill for Windows. One process; each window is its own session (Ctrl+Alt+Shift+N for a second
/// Mac, or a second window of one Mac). A sill:// link opened while it runs goes to the running
/// instance, which asks before pairing.
/// </summary>
public partial class App : Application
{
    readonly List<MainWindow> windows = [];
    Microsoft.UI.Dispatching.DispatcherQueue dispatcher = null!;

    public static DeviceIdentity Identity { get; private set; } = null!;
    public static BonjourBrowser Browser { get; } = new();
    public static new App Current => (App)Application.Current;

    public App()
    {
        InitializeComponent();
        StreamSession.AppVersion = typeof(App).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.1.0";
        StreamSession.DeviceName = Environment.MachineName;
        StreamSession.DeviceModel = "Windows PC";
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        LogFile.Start();
        Identity = DeviceIdentity.LoadOrCreate(AppPaths.DeviceKey, new DpapiProtector());
        RegisterLinks();
        Browser.Start();
        dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        var window = NewWindow();
        if (LinkFrom(AppInstance.GetCurrent().GetActivatedEventArgs()) is { } link) window.OfferLink(link);
        AppInstance.GetCurrent().Activated += (_, e) =>
        {
            // Another launch or a link, redirected here (Program.Redirected).
            var l = LinkFrom(e);
            dispatcher.TryEnqueue(() =>
            {
                if (l is null) { NewWindow(); return; }
                var w = windows.FirstOrDefault() ?? NewWindow();
                w.Activate();
                w.OfferLink(l);
            });
        };
    }

    public MainWindow NewWindow()
    {
        var w = new MainWindow();
        windows.Add(w);
        w.Closed += (_, _) =>
        {
            windows.Remove(w);
            if (windows.Count == 0) { Browser.Dispose(); Identity.Dispose(); }
        };
        w.Activate();
        return w;
    }

    static string? LinkFrom(AppActivationArguments args) =>
        args.Kind == ExtendedActivationKind.Protocol && args.Data is IProtocolActivatedEventArgs p
        && p.Uri.Scheme.Equals("sill", StringComparison.OrdinalIgnoreCase) ? p.Uri.OriginalString : null;

    /// <summary>sill:// links (Sill's pairing link) open Window Sill. Unpackaged: registered for this user at launch.</summary>
    static void RegisterLinks()
    {
        try
        {
            var exe = Environment.ProcessPath!;
            ActivationRegistrationManager.RegisterForProtocolActivation("sill", $"{exe},0", "Window Sill", exe);
        }
        catch (Exception) { }   // a link then simply does not open this app; pasting it still works
    }
}
