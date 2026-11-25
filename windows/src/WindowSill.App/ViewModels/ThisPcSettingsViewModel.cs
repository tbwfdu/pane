using CommunityToolkit.Mvvm.ComponentModel;
using WindowSill.App.Services;
using WindowSill.Core.Input;

namespace WindowSill.App.ViewModels;

/// <summary>This PC's own switches, saved as they change. Never sent to the Mac.</summary>
public sealed partial class ThisPcSettingsViewModel : ObservableObject
{
    readonly AppSettings s = AppSettings.Current;

    public ThisPcSettingsViewModel()
    {
        LayoutIndex = s.ModifierLayout == ModifierLayout.Mac ? 1 : 0;
        SendWindowsKey = s.SendWindowsKey;
        ShareClipboard = s.ShareClipboard;
        AllowDevelopmentHosts = s.AllowDevelopmentHosts;
        KeepDisplayAwake = s.KeepDisplayAwake;
        ShowStats = s.ShowStats;
    }

    /// <summary>0: Windows (Ctrl is ⌘), 1: Mac (as labelled).</summary>
    [ObservableProperty] public partial int LayoutIndex { get; set; }
    [ObservableProperty] public partial bool SendWindowsKey { get; set; }
    [ObservableProperty] public partial bool ShareClipboard { get; set; }
    [ObservableProperty] public partial bool AllowDevelopmentHosts { get; set; }
    [ObservableProperty] public partial bool KeepDisplayAwake { get; set; }
    [ObservableProperty] public partial bool ShowStats { get; set; }

    public string DeviceId => Core.Pairing.MacId.ShortName(App.Identity.Fingerprint);
    public string Version => $"Window Sill {Core.Session.StreamSession.AppVersion} for Windows";

    partial void OnLayoutIndexChanged(int value) { s.ModifierLayout = value == 1 ? ModifierLayout.Mac : ModifierLayout.Windows; s.Save(); }
    partial void OnSendWindowsKeyChanged(bool value) { s.SendWindowsKey = value; s.Save(); }
    partial void OnShareClipboardChanged(bool value) { s.ShareClipboard = value; s.Save(); }
    partial void OnAllowDevelopmentHostsChanged(bool value) { s.AllowDevelopmentHosts = value; s.Save(); }
    partial void OnKeepDisplayAwakeChanged(bool value) { s.KeepDisplayAwake = value; s.Save(); }
    partial void OnShowStatsChanged(bool value) { s.ShowStats = value; s.Save(); }
}
