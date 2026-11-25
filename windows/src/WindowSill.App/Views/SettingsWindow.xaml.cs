using Microsoft.UI.Xaml;
using WindowSill.App.ViewModels;
using WindowSill.Core.Text;

namespace WindowSill.App.Views;

/// <summary>Settings for the session it was opened from: the Mac's settings, then this PC's own.</summary>
public sealed partial class SettingsWindow : Window
{
    public HostSettingsViewModel Host { get; }
    public ThisPcSettingsViewModel Pc { get; } = new();
    public string MacTitle { get; }
    public IReadOnlyList<string> QualityTitles => HostSettingsViewModel.QualityTitles;
    public string QualityDescription => "Bits per second at 60 fps (twice as much at 120). " + QualityPreset.FastLinkNote;

    public SettingsWindow(SessionViewModel session)
    {
        Host = session.Settings;
        MacTitle = session.MacName;
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "WindowSill.ico"));
        Services.WindowSizing.Fit(AppWindow, WinRT.Interop.WindowNative.GetWindowHandle(this), 900, 960);
    }
}
