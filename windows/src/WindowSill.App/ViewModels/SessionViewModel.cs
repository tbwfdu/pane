using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using WindowSill.App.Services;
using WindowSill.Core.Session;
using WindowSill.Core.Text;
using WindowSill.Core.Wire;

namespace WindowSill.App.ViewModels;

/// <summary>A Mac window in the strip and the sidebar.</summary>
public sealed partial class WindowItemViewModel(WindowInfo info) : ObservableObject
{
    [ObservableProperty] public partial WindowInfo Info { get; set; } = info;
    [ObservableProperty] public partial ImageSource? Thumbnail { get; set; }
    [ObservableProperty] public partial ImageSource? Icon { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; }
    public uint Id => Info.Id;
    public string Title => Info.Title.Length > 0 ? Info.Title : Info.AppName;
    public string AppName => Info.AppName;
    partial void OnInfoChanged(WindowInfo value) { OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(AppName)); }
}

/// <summary>
/// A running app in the sidebar's "Open now", grouped from the window list as the iOS drawer groups
/// it: its icon, name and window count; a click shows its first window, or its next one while it shows.
/// </summary>
public sealed partial class OpenAppViewModel(string bundleId) : ObservableObject
{
    public string BundleId { get; } = bundleId;
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial ImageSource? Icon { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; }
    [ObservableProperty] public partial IReadOnlyList<WindowItemViewModel> AppWindows { get; set; } = [];
    [ObservableProperty] public partial string WindowCount { get; set; } = "";
    /// <summary>The first letters of the name, while the Mac has not sent an icon.</summary>
    public string Initials => Name.Length >= 2 ? Name[..2] : Name;
    partial void OnNameChanged(string value) => OnPropertyChanged(nameof(Initials));
}

/// <summary>An installed app on the Mac, for the sidebar's All apps.</summary>
public sealed partial class AppItemViewModel(AppInfo info) : ObservableObject
{
    public AppInfo Info { get; } = info;
    public string Name => Info.Name;
    [ObservableProperty] public partial ImageSource? Icon { get; set; }
}

/// <summary>
/// The stream screen's state for one session: the catalog, the picture, the Mac's cursor and menus,
/// Aa, the clipboard, the lock cover, and the Mac's settings. UI thread; Core events are marshalled.
/// </summary>
public sealed partial class SessionViewModel : ObservableObject, IDisposable
{
    readonly DispatcherQueue ui;
    readonly Dictionary<string, ImageSource> icons = [];
    readonly DispatcherQueueTimer statsTimer;

    public StreamSession Model { get; }
    public VideoPipeline Video { get; }
    public HostSettingsViewModel Settings { get; }

    public ObservableCollection<WindowItemViewModel> Windows { get; } = [];
    public ObservableCollection<AppItemViewModel> Apps { get; } = [];
    /// <summary>"Open now": running apps, in the window list's order (the iOS drawer's first section).</summary>
    public ObservableCollection<OpenAppViewModel> OpenApps { get; } = [];
    /// <summary>"All apps": installed apps that are not running, by name.</summary>
    public ObservableCollection<AppItemViewModel> FilteredApps { get; } = [];
    readonly Dictionary<string, OpenAppViewModel> openApps = [];

    [ObservableProperty] public partial string MacName { get; set; }
    [ObservableProperty] public partial StreamSource Active { get; set; } = StreamSource.NoneSource;
    [ObservableProperty] public partial bool IsDesktopActive { get; set; }
    [ObservableProperty] public partial string DesktopLabel { get; set; } = "Desktop";
    [ObservableProperty] public partial string SearchText { get; set; } = "";
    [ObservableProperty] public partial bool HasOpenApps { get; set; }
    [ObservableProperty] public partial bool HasClosedApps { get; set; }
    [ObservableProperty] public partial bool IsConnected { get; set; }

    // The cover over the picture: connecting, waiting for a picture, a locked Mac.
    [ObservableProperty] public partial bool ShowCover { get; set; } = true;
    [ObservableProperty] public partial string CoverTitle { get; set; } = "Connecting…";
    [ObservableProperty] public partial string? CoverDetail { get; set; }
    [ObservableProperty] public partial string? Notice { get; set; }
    [ObservableProperty] public partial string? DecoderProblem { get; set; }

    // Aa
    [ObservableProperty] public partial double TextScalePosition { get; set; } = TextScale.Off;
    [ObservableProperty] public partial bool TextScaleEnabled { get; set; }
    [ObservableProperty] public partial bool TextScaleOffersOff { get; set; } = true;
    [ObservableProperty] public partial string TextScaleTitle { get; set; } = "Off";

    // The Mac's cursor and pointer
    [ObservableProperty] public partial ImageSource? CursorImage { get; set; }
    [ObservableProperty] public partial CursorShape? Cursor { get; set; }
    [ObservableProperty] public partial MacPointer? MacPointer { get; set; }

    // Menus
    [ObservableProperty] public partial MacMenu? TopMenu { get; set; }
    [ObservableProperty] public partial bool CanPaste { get; set; }
    [ObservableProperty] public partial string? StatsText { get; set; }

    public int? HostKeyRepeat => Model.LastList?.KeyRepeat;

    /// <summary>The viewport changed (Aa, or the panel's size): the view sends it.</summary>
    public event Action? ViewportWanted;

    public SessionViewModel(DispatcherQueue ui, StreamSession session)
    {
        this.ui = ui;
        Model = session;
        MacName = session.Name;
        Video = new VideoPipeline(ui);
        Settings = new HostSettingsViewModel(session);
        Video.KeyframeNeeded += () => _ = Model.RequestKeyframe();
        Video.FirstFrame += () => { if (Model.LastList is not { } l || !LockedMac.Covers(LockedMac.WhyOf(l), LockedMac.View(l))) ShowCover = false; };
        Video.Failed += why => DecoderProblem = $"This PC couldn’t decode the Mac’s picture ({why}). Window Sill needs an HEVC decoder: install HEVC Video Extensions from the Microsoft Store.";

        var key = session.MacId ?? session.Name;
        if (AppSettings.Current.TextScale.TryGetValue(key, out var scale)) TextScalePosition = scale;
        TextScaleTitle = TextScale.Title(TextScalePosition);

        session.Connected += () => ui.TryEnqueue(() => { IsConnected = true; CoverTitle = "Waiting for the picture…"; });
        session.WindowListReceived += l => ui.TryEnqueue(() => OnList(l));
        session.SettingsReceived += s => ui.TryEnqueue(() => { Settings.Apply(s); UpdateTextScaleAvailability(); OnLink(s.Link); });
        session.ParameterSetsReceived += ps => Video.OnParameterSets(ps);
        session.FrameReceived += (d, k, t) => Video.OnFrame(d, k, t);
        session.ThumbnailReceived += (id, jpeg) => ui.TryEnqueue(async () =>
        {
            if (Windows.FirstOrDefault(w => w.Id == id) is { } w && await Images.FromBytesAsync(jpeg, 320) is { } img) w.Thumbnail = img;
        });
        session.IconReceived += (bundle, png) => ui.TryEnqueue(async () =>
        {
            if (await Images.FromBytesAsync(png, 64) is not { } img) return;
            icons[bundle] = img;
            foreach (var w in Windows.Where(w => w.Info.BundleId == bundle)) w.Icon = img;
            foreach (var a in Apps.Where(a => a.Info.BundleId == bundle)) a.Icon = img;
            if (openApps.TryGetValue(bundle, out var open)) open.Icon = img;
        });
        session.AppsReceived += apps => ui.TryEnqueue(() =>
        {
            // The same app keeps its item (and its icon); only new and removed apps change the list.
            var existing = Apps.ToDictionary(a => a.Info.BundleId);
            var wanted = apps.DistinctBy(a => a.BundleId).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(a => existing.TryGetValue(a.BundleId, out var item) && item.Info == a ? item
                             : new AppItemViewModel(a) { Icon = icons.GetValueOrDefault(a.BundleId) })
                .ToList();
            Apps.SyncTo(wanted);
            Filter();
        });
        session.CursorShapeReceived += shape => ui.TryEnqueue(async () =>
        {
            CursorImage = await Images.FromBytesAsync(shape.Png);
            Cursor = shape;
        });
        session.MacPointerReceived += p => ui.TryEnqueue(() => MacPointer = p);
        session.TopMenuReceived += m => ui.TryEnqueue(() => TopMenu = m);
        session.ClipboardTextReceived += text => ui.TryEnqueue(() => ClipboardService.WriteText(text));
        session.ShareClipboard = AppSettings.Current.ShareClipboard;
        AppSettings.Changed += OnAppSettingsChanged;

        statsTimer = ui.CreateTimer();
        statsTimer.Interval = TimeSpan.FromSeconds(1);
        statsTimer.Tick += (_, _) =>
        {
            var (fps, age, rtt) = Model.LatestStats;
            StatsText = AppSettings.Current.ShowStats ? $"{fps} fps · {(age < 0 ? "–" : age + " ms")} frame age · {(rtt < 0 ? "–" : rtt + " ms")} round trip" : null;
        };
        statsTimer.Start();
    }

    void OnAppSettingsChanged() => ui.TryEnqueue(() => Model.ShareClipboard = AppSettings.Current.ShareClipboard);

    void OnList(WindowList list)
    {
        MacName = list.MacName.Length > 0 ? list.MacName : MacName;
        Active = list.Active;
        IsDesktopActive = list.Active is StreamSource.Desktop;
        DesktopLabel = DesktopButton.For(list.DesktopDisplays, list.DesktopDisplay, IsDesktopActive).Label;
        CanPaste = (list.Clipboard ?? 0) >= 1;

        // Windows in the Mac's stable order, updated in place.
        var live = list.Windows.Select(w => w.Id).ToHashSet();
        for (int i = Windows.Count - 1; i >= 0; i--) if (!live.Contains(Windows[i].Id)) Windows.RemoveAt(i);
        for (int i = 0; i < list.Windows.Count; i++)
        {
            var info = list.Windows[i];
            var item = Windows.FirstOrDefault(w => w.Id == info.Id);
            if (item is null) Windows.Insert(Math.Min(i, Windows.Count), item = new WindowItemViewModel(info) { Icon = icons.GetValueOrDefault(info.BundleId) });
            else item.Info = info;
            item.IsActive = list.Active is StreamSource.Window w && w.Id == info.Id;
        }
        Filter();
        UpdateTextScaleAvailability();

        // A locked Mac: the cover says why (LockedMac).
        var why = LockedMac.WhyOf(list);
        var view = LockedMac.View(list);
        if (LockedMac.Covers(why, view))
        {
            Video.Blank();
            ShowCover = true;
            CoverTitle = LockedMac.Title(MacName, why!.Value);
            CoverDetail = LockedMac.Detail(why.Value, Settings.SessionPaired);
        }
        else if (why == LockedMac.Why.ScreenLocked)
        {
            Notice = LockedMac.Line(MacName, why.Value);
        }
        else
        {
            Notice = view ? LockedMac.ViewLine : null;
            if (ShowCover && CoverTitle != "Connecting…" && CoverTitle != "Waiting for the picture…") { CoverTitle = "Waiting for the picture…"; CoverDetail = null; }
        }
    }

    void OnLink(LinkReport? link)
    {
        if (link is { IsBehind: true })
            Notice = $"The link to {MacName} can’t keep up with {QualityPreset.Title(link.Bitrate)}. Try a lower quality in Settings.";
        else if (Notice?.StartsWith("The link to", StringComparison.Ordinal) == true)
            Notice = null;
    }

    void UpdateTextScaleAvailability()
    {
        TextScaleEnabled = TextScale.Selectable(Active);
        TextScaleOffersOff = TextScale.OffersOff(Settings.State?.Settings.VirtualDisplay, Active, Settings.State?.Stream?.OnVirtualDisplay);
    }

    partial void OnSearchTextChanged(string value) => Filter();

    void Filter()
    {
        var q = SearchText.Trim();
        bool Match(string s) => q.Length == 0 || s.Contains(q, StringComparison.CurrentCultureIgnoreCase);
        // Running apps grouped from the window list, kept in its order; each keeps its item across lists.
        var groups = Windows.GroupBy(w => w.Info.BundleId).ToList();
        var activeBundle = Active is StreamSource.Window aw ? Windows.FirstOrDefault(w => w.Id == aw.Id)?.Info.BundleId : null;
        foreach (var gone in openApps.Keys.Except(groups.Select(g => g.Key)).ToList()) openApps.Remove(gone);
        var wantedOpen = new List<OpenAppViewModel>();
        foreach (var g in groups)
        {
            if (!openApps.TryGetValue(g.Key, out var app))
                openApps[g.Key] = app = new OpenAppViewModel(g.Key) { Icon = icons.GetValueOrDefault(g.Key) };
            var windows = g.ToList();
            app.Name = windows[0].AppName;
            if (!app.AppWindows.SequenceEqual(windows)) app.AppWindows = windows;
            app.WindowCount = windows.Count == 1 ? "1 window" : $"{windows.Count} windows";
            app.IsActive = g.Key == activeBundle;
            if (Match(app.Name)) wantedOpen.Add(app);
        }
        OpenApps.SyncTo(wantedOpen);
        HasOpenApps = OpenApps.Count > 0;
        var running = groups.Select(g => g.Key).ToHashSet();
        FilteredApps.SyncTo(Apps.Where(a => !running.Contains(a.Info.BundleId) && Match(a.Name)).ToList());
        HasClosedApps = FilteredApps.Count > 0;
    }

    partial void OnTextScalePositionChanged(double value)
    {
        var detents = TextScale.Detents(TextScaleOffersOff);
        var snapped = detents.MinBy(d => Math.Abs(d - value));
        if (snapped != value) { TextScalePosition = snapped; return; }
        TextScaleTitle = TextScale.Title(snapped);
        var key = Model.MacId ?? Model.Name;
        if (TextScale.ScaleAt(snapped) is double s) AppSettings.Current.TextScale[key] = s;
        else AppSettings.Current.TextScale.Remove(key);
        AppSettings.Current.Save();
        ViewportWanted?.Invoke();
    }

    /// <summary>Device points per Mac point for the viewport: null is Off (the Mac window left alone).</summary>
    public double? Scale => TextScale.ScaleAt(TextScalePosition);

    // MARK: Commands

    [RelayCommand]
    Task SelectWindow(WindowItemViewModel? w) => w is null ? Task.CompletedTask : Model.Select(StreamSource.OfWindow(w.Id));

    /// <summary>The Desktop button: picks the Desktop, or, while it streams on a Mac with several displays, steps to the next.</summary>
    [RelayCommand]
    Task SelectDesktop()
    {
        var list = Model.LastList;
        return DesktopButton.For(list?.DesktopDisplays, list?.DesktopDisplay, IsDesktopActive).Steps ? Model.NextDisplay() : Model.Select(StreamSource.DesktopSource);
    }

    /// <summary>An open app: its first window, or the next one while one of its windows shows (the iOS drawer's `show`).</summary>
    [RelayCommand]
    Task ShowApp(OpenAppViewModel? app)
    {
        if (app is null || app.AppWindows.Count == 0) return Task.CompletedTask;
        var target = app.AppWindows[0];
        if (Active is StreamSource.Window w && app.AppWindows.ToList().FindIndex(x => x.Id == w.Id) is int i and >= 0)
            target = app.AppWindows[(i + 1) % app.AppWindows.Count];
        return Model.Select(StreamSource.OfWindow(target.Id));
    }

    [RelayCommand]
    Task Launch(AppItemViewModel? app) => app is null ? Task.CompletedTask : Model.Launch(app.Info.BundleId);

    [RelayCommand]
    Task CloseWindow(WindowItemViewModel? w) => w is null ? Task.CompletedTask : Model.Command(w.Id, WindowAction.Close);

    [RelayCommand]
    Task MinimizeWindow(WindowItemViewModel? w) => w is null ? Task.CompletedTask : Model.Command(w.Id, WindowAction.Minimize);

    [RelayCommand]
    Task FullScreenWindow(WindowItemViewModel? w) => w is null ? Task.CompletedTask : Model.Command(w.Id, WindowAction.FullScreen);

    /// <summary>Paste: this PC's clipboard text to the Mac, then ⌘V once the Mac has it.</summary>
    [RelayCommand]
    async Task PasteAsync()
    {
        var text = await ClipboardService.ReadTextAsync();
        if (string.IsNullOrEmpty(text)) { Notice = "There’s no text on this PC’s clipboard to paste."; return; }
        Notice = await Model.PasteAsync(text) ? null : $"{MacName} didn’t take the clipboard. Check Share Clipboard in Sill on the Mac.";
    }

    [RelayCommand]
    Task Gesture(string gesture) => Model.SendGesture(gesture, 3);

    public void Dispose()
    {
        AppSettings.Changed -= OnAppSettingsChanged;
        statsTimer.Stop();
        Video.Dispose();
    }
}
