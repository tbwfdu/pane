using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace WindowSill.App;

/// <summary>
/// The entry point (DISABLE_XAML_GENERATED_MAIN): one Window Sill per user. A second launch, or a
/// sill:// link, is handed to the running instance (AppInstance redirection), which opens a window
/// or offers the link.
/// </summary>
public static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        if (Redirected()) return 0;
        Application.Start(p =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });
        return 0;
    }

    static bool Redirected()
    {
        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        var main = AppInstance.FindOrRegisterForKey("WindowSill.Main");
        if (main.IsCurrent) return false;
        // On a pool thread: blocking this STA thread on a WinRT async call could deadlock.
        Task.Run(() => main.RedirectActivationToAsync(activation).AsTask()).Wait();
        return true;
    }
}
