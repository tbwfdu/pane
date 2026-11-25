using CommunityToolkit.Mvvm.ComponentModel;
using WindowSill.Core.Session;
using WindowSill.Core.Text;
using WindowSill.Core.Wire;

namespace WindowSill.App.ViewModels;

/// <summary>
/// The Mac's settings as this PC shows and changes them (kinds 16 and 17, HostSettingsLedger's rules
/// in short): each control sends only the field it changed, as an absolute value; the Mac's answer
/// is the truth, so a refused change snaps back; a field the Mac never reported is never shown or
/// sent (an older host).
/// </summary>
public sealed partial class HostSettingsViewModel(StreamSession session) : ObservableObject
{
    bool applying;

    public HostSettingsState? State { get; private set; }
    public static IReadOnlyList<string> QualityTitles { get; } = QualityPreset.All.Select(p => $"{p.Name} — {QualityPreset.Mbps(p.Bitrate)} Mbps").ToList();

    [ObservableProperty] public partial bool IsAvailable { get; set; }
    /// <summary>0: 60 fps, 1: 120 fps (the Segmented control's index).</summary>
    [ObservableProperty] public partial int FrameRateIndex { get; set; }
    /// <summary>0: Retina, 1: Standard.</summary>
    [ObservableProperty] public partial int ResolutionIndex { get; set; }
    [ObservableProperty] public partial int QualityIndex { get; set; } = 2;
    [ObservableProperty] public partial string? CustomQuality { get; set; }
    [ObservableProperty] public partial bool PrioritizeSpeed { get; set; }
    [ObservableProperty] public partial bool VirtualDisplay { get; set; }
    [ObservableProperty] public partial bool VirtualDisplayAvailable { get; set; }
    [ObservableProperty] public partial string? VirtualDisplayNote { get; set; }
    [ObservableProperty] public partial bool HasDirectWireless { get; set; }
    [ObservableProperty] public partial bool DirectWireless { get; set; }
    [ObservableProperty] public partial bool DirectWirelessEnabled { get; set; }
    [ObservableProperty] public partial bool HasSendAudio { get; set; }
    [ObservableProperty] public partial bool SendAudio { get; set; }
    [ObservableProperty] public partial string RunningText { get; set; } = "Nothing streams yet.";
    [ObservableProperty] public partial string? EncoderNote { get; set; }
    [ObservableProperty] public partial string? AwayNote { get; set; }
    [ObservableProperty] public partial string PersistenceNote { get; set; } = "";

    public bool? SessionPaired => State?.SessionPaired;

    public void Apply(HostSettingsState s)
    {
        State = s;
        applying = true;
        try
        {
            IsAvailable = true;
            var st = s.Settings;
            FrameRateIndex = st.MaxFps >= 120 ? 1 : 0;
            ResolutionIndex = st.CaptureScale >= 1.5 ? 0 : 1;
            var preset = Array.FindIndex(QualityPreset.All, p => p.Bitrate == st.Bitrate);
            QualityIndex = preset;
            CustomQuality = preset < 0 ? QualityPreset.Title(st.Bitrate) : null;
            PrioritizeSpeed = st.PrioritizeSpeed;
            VirtualDisplay = st.VirtualDisplay;
            VirtualDisplayAvailable = s.VirtualDisplayAvailable;
            VirtualDisplayNote = s.VirtualDisplayNote;
            HasDirectWireless = st.DirectWireless is not null;
            DirectWireless = st.DirectWireless == true;
            // Only a paired session at home may change it; the Mac refuses it from any other.
            DirectWirelessEnabled = s.SessionPaired != false && s.Away?.ThisConnectionAway != true;
            HasSendAudio = st.SendAudio is not null;
            SendAudio = st.SendAudio == true;
            RunningText = s.Stream is { } r
                ? $"{r.Width} × {r.Height} at {r.Fps} fps, {r.Mbps} Mbps{(r.OnVirtualDisplay ? ", on Sill’s virtual display" : "")}"
                : "Nothing streams yet.";
            EncoderNote = s.SoftwareEncoder ? "The Mac’s hardware encoder is busy, so it streams on its software encoder for now (up to 60 fps at Standard)." : null;
            AwayNote = s.Away is { ThisConnectionAway: true } ? "You’re connected from afar: Quality and Resolution here set the Mac’s away quality." : null;
            PersistenceNote = s.Persistent ? "Changes here are saved on the Mac, for every device." : "Changes here last until Sill on the Mac quits.";
        }
        finally { applying = false; }
    }

    void Send(HostSettingsChange change)
    {
        if (applying || State is null) return;
        _ = session.ChangeSettings(change);
    }

    partial void OnFrameRateIndexChanged(int value) => Send(new HostSettingsChange { MaxFps = value == 1 ? 120 : 60 });
    partial void OnResolutionIndexChanged(int value) => Send(new HostSettingsChange { CaptureScale = value == 0 ? 2 : 1 });
    partial void OnQualityIndexChanged(int value)
    {
        if (value >= 0 && value < QualityPreset.All.Length) Send(new HostSettingsChange { Bitrate = QualityPreset.All[value].Bitrate });
    }
    partial void OnPrioritizeSpeedChanged(bool value) => Send(new HostSettingsChange { PrioritizeSpeed = value });
    partial void OnVirtualDisplayChanged(bool value) => Send(new HostSettingsChange { VirtualDisplay = value });
    partial void OnDirectWirelessChanged(bool value) { if (HasDirectWireless) Send(new HostSettingsChange { DirectWireless = value }); }
    partial void OnSendAudioChanged(bool value) { if (HasSendAudio) Send(new HostSettingsChange { SendAudio = value }); }
}
