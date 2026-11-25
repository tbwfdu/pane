using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using WindowSill.App.Services;
using WindowSill.Core.Identity;
using WindowSill.Core.Pairing;
using WindowSill.Core.Session;

namespace WindowSill.App.ViewModels;

/// <summary>One tile on the connect screen: a Mac Bonjour lists, a saved Mac, or both.</summary>
public sealed partial class MacTileViewModel : ObservableObject
{
    public required string Key { get; init; }
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Caption { get; set; } = "";
    [ObservableProperty] public partial bool IsSaved { get; set; }
    [ObservableProperty] public partial bool IsNearby { get; set; }
    public DiscoveredMac? Row { get; set; }
    public SavedMac? Saved { get; set; }

    /// <summary>Segoe Fluent Icons: a laptop for a nearby Mac, a globe for one reached from afar.</summary>
    public string Glyph => IsNearby ? "" : "";
    partial void OnIsNearbyChanged(bool value) => OnPropertyChanged(nameof(Glyph));
}

/// <summary>
/// One window's connect screen and its session (each window is its own session, as on the Mac).
/// Every Core event arrives off the UI thread and is marshalled here.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    readonly DispatcherQueue ui;
    readonly BonjourBrowser browser;
    public Connector Connector { get; }

    public ObservableCollection<MacTileViewModel> Tiles { get; } = [];

    [ObservableProperty] public partial string Status { get; set; } = "Looking for Macs running Sill…";
    [ObservableProperty] public partial SessionViewModel? Session { get; set; }
    [ObservableProperty] public partial bool IsStreaming { get; set; }

    // Pairing
    [ObservableProperty] public partial bool IsPairingBusy { get; set; }
    [ObservableProperty] public partial bool IsCodeShown { get; set; }
    [ObservableProperty] public partial string PairingTitle { get; set; } = "";
    [ObservableProperty] public partial string? PairingError { get; set; }
    [ObservableProperty] public partial string AskCode { get; set; } = "";

    // Add a Mac
    [ObservableProperty] public partial string AddAddress { get; set; } = "";
    [ObservableProperty] public partial string AddCode { get; set; } = "";
    [ObservableProperty] public partial bool HasNoTiles { get; set; } = true;
    [ObservableProperty] public partial bool HevcMissing { get; set; }

    public MainViewModel(DispatcherQueue ui, DeviceIdentity identity, BonjourBrowser browser)
    {
        this.ui = ui;
        this.browser = browser;
        Connector = new Connector(identity, new SavedMacStore(AppPaths.SavedMacs), Environment.MachineName, "Windows PC")
        {
            Rows = () => browser.Rows,
            AllowPlainHosts = AppSettings.Current.AllowDevelopmentHosts,
        };
        Connector.StatusChanged += text => ui.TryEnqueue(() => Status = text);
        Connector.PairingChanged += state => ui.TryEnqueue(() => ShowPairing(state));
        Connector.SavedMacsChanged += () => ui.TryEnqueue(RebuildTiles);
        Connector.SessionStarted += s => ui.TryEnqueue(() => Begin(s));
        Connector.SessionEnded += (s, _, _) => ui.TryEnqueue(() => End(s));
        browser.Changed += () => ui.TryEnqueue(RebuildTiles);
        AppSettings.Changed += () => Connector.AllowPlainHosts = AppSettings.Current.AllowDevelopmentHosts;
        RebuildTiles();
        _ = CheckDecoderAsync();
    }

    async Task CheckDecoderAsync() => HevcMissing = !await VideoPipeline.HasHevcDecoderAsync();

    /// <summary>Nearby rows first, each merged with its saved Mac; then saved Macs not nearby.</summary>
    void RebuildTiles()
    {
        var saved = Connector.SavedMacs;
        var rows = browser.Rows;
        var next = new List<MacTileViewModel>();
        var seen = new HashSet<string>();
        foreach (var row in rows)
        {
            var mac = DiscoveryPolicy.SavedFor(row, saved);
            if (mac is not null && !seen.Add(mac.MacId)) continue;   // one tile per Mac
            next.Add(new MacTileViewModel
            {
                Key = mac?.MacId ?? row.Id, Name = mac?.Name ?? row.ServiceName, Caption = DiscoveryPolicy.Caption(row.Door, mac),
                IsSaved = mac is not null, IsNearby = true, Row = row, Saved = mac,
            });
        }
        foreach (var mac in saved.Where(m => !seen.Contains(m.MacId)))
        {
            next.Add(new MacTileViewModel
            {
                Key = mac.MacId, Name = mac.Name, IsSaved = true, IsNearby = false, Saved = mac,
                Caption = mac.Revoked ? "Not paired" : mac.Addresses.Count + mac.TypedAddresses.Count > 0 ? "Paired · from afar" : "Paired · not nearby",
            });
        }
        // Update in place, so a tile under the pointer is not rebuilt while it is clicked.
        for (int i = Tiles.Count - 1; i >= 0; i--)
            if (!next.Any(n => n.Key == Tiles[i].Key)) Tiles.RemoveAt(i);
        for (int i = 0; i < next.Count; i++)
        {
            var existing = Tiles.FirstOrDefault(t => t.Key == next[i].Key);
            if (existing is null) { Tiles.Insert(Math.Min(i, Tiles.Count), next[i]); continue; }
            existing.Name = next[i].Name; existing.Caption = next[i].Caption; existing.IsSaved = next[i].IsSaved;
            existing.IsNearby = next[i].IsNearby; existing.Row = next[i].Row; existing.Saved = next[i].Saved;
            var at = Tiles.IndexOf(existing);
            if (at != i && i < Tiles.Count) Tiles.Move(at, i);
        }
        HasNoTiles = Tiles.Count == 0;
        if (HasNoTiles && !IsStreaming) Status = "Looking for Macs running Sill… Open Sill on your Mac, or add one by its address.";
        else if (!HasNoTiles && Status.StartsWith("Looking for Macs", StringComparison.Ordinal)) Status = "Click a Mac to see its windows.";
    }

    void ShowPairing(PairingState state)
    {
        IsPairingBusy = state is PairingState.Working;
        switch (state)
        {
            case PairingState.Working w: PairingTitle = w.Text; PairingError = null; break;
            case PairingState.CodeShown c:
                IsCodeShown = true;
                PairingTitle = $"Type the code {c.MacName} shows";
                break;
            case PairingState.Failed f: PairingError = f.Text; break;
            case PairingState.Paired p: IsCodeShown = false; PairingError = null; AskCode = ""; AddCode = ""; Status = $"Paired with {p.MacName}."; break;
            case PairingState.Idle: IsCodeShown = false; PairingError = null; break;
        }
    }

    void Begin(StreamSession s)
    {
        Session?.Dispose();
        Session = new SessionViewModel(ui, s);
        IsStreaming = true;
        // Subscribed: now the Mac's first messages have somewhere to go.
        s.StartReading();
    }

    void End(StreamSession s)
    {
        if (Session?.Model != s) return;
        Session.Dispose();
        Session = null;
        IsStreaming = false;
        RebuildTiles();
    }

    // MARK: Commands

    [RelayCommand]
    async Task ConnectAsync(MacTileViewModel? tile)
    {
        if (tile is null) return;
        PairingError = null;
        if (tile.Row is { } row) await Connector.ClickRowAsync(row);
        else if (tile.Saved is { } mac) await Connector.ConnectSavedAsync(mac);
    }

    [RelayCommand]
    Task SubmitAskCodeAsync() => Connector.SubmitAskCodeAsync(AskCode);

    [RelayCommand]
    Task CancelPairingAsync() => Connector.CancelAskAsync();

    [RelayCommand]
    Task PairTypedAsync() => Connector.PairTypedAsync(AddAddress, AddCode);

    [RelayCommand]
    async Task PasteLinkAsync()
    {
        var text = await ClipboardService.ReadTextAsync();
        if (text is null || !text.TrimStart().StartsWith("sill:", StringComparison.OrdinalIgnoreCase))
        {
            PairingError = "The clipboard has no Sill pairing link. In Sill on the Mac, choose Pair iPhone or iPad…, then Copy Link.";
            return;
        }
        await Connector.PairLinkAsync(text);
    }

    /// <summary>A sill:// link this app was opened with (always behind the person's own confirmation).</summary>
    public Task OpenLinkAsync(string link) => Connector.PairLinkAsync(link);

    [RelayCommand]
    void Refresh() => browser.Restart();

    [RelayCommand]
    void Forget(MacTileViewModel? tile)
    {
        if (tile?.Saved is { } mac) Connector.Forget(mac.MacId);
    }

    [RelayCommand]
    Task DisconnectAsync() => Connector.DisconnectAsync();

    public async ValueTask DisposeAsync()
    {
        Session?.Dispose();
        await Connector.DisconnectAsync();
    }

    public static string FormatCode(string code) => PairingCode.Grouped(new string(code.Where(char.IsAsciiDigit).ToArray()));
}
