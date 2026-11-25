using Windows.Devices.Enumeration;
using WindowSill.Core.Session;

namespace WindowSill.App.Services;

/// <summary>
/// Finds Sill hosts on the local network: Bonjour's `_sill._tcp`, through Windows' own DNS-SD
/// (the AssociationEndpointService device kind), with each record's TXT entries (`p`, the home
/// door; `r`, the recognition tag). The Mac's Info.plist registers the same type.
/// </summary>
public sealed class BonjourBrowser : IDisposable
{
    const string DnssdProtocol = "{4526e8c1-8aac-4153-9b16-55e86ada0e54}";
    const string ServiceType = "_sill._tcp";

    static readonly string[] Properties =
    [
        "System.Devices.Dnssd.HostName",
        "System.Devices.Dnssd.InstanceName",
        "System.Devices.Dnssd.PortNumber",
        "System.Devices.Dnssd.TextAttributes",
        "System.Devices.IpAddress",
    ];

    readonly Dictionary<string, DiscoveredMac> rows = [];
    readonly object gate = new();
    DeviceWatcher? watcher;

    /// <summary>The list changed. Raised off the UI thread.</summary>
    public event Action? Changed;

    public IReadOnlyList<DiscoveredMac> Rows
    {
        get { lock (gate) return rows.Values.OrderBy(r => r.ServiceName, StringComparer.CurrentCultureIgnoreCase).ToList(); }
    }

    public void Start()
    {
        if (watcher is not null) return;
        var aqs = $"System.Devices.AepService.ProtocolId:={DnssdProtocol} AND System.Devices.Dnssd.Domain:=\"local\" AND System.Devices.Dnssd.ServiceName:=\"{ServiceType}\"";
        watcher = DeviceInformation.CreateWatcher(aqs, Properties, DeviceInformationKind.AssociationEndpointService);
        watcher.Added += (_, info) => Upsert(info.Id, info.Name, info.Properties);
        watcher.Updated += (_, update) =>
        {
            DiscoveredMac? existing;
            lock (gate) rows.TryGetValue(update.Id, out existing);
            if (existing is null) return;
            var merged = new Dictionary<string, object?>();
            foreach (var kv in update.Properties) merged[kv.Key] = kv.Value;
            Upsert(update.Id, existing.ServiceName, merged, existing);
        };
        watcher.Removed += (_, update) =>
        {
            bool removed;
            lock (gate) removed = rows.Remove(update.Id);
            if (removed) Changed?.Invoke();
        };
        // A watcher stops after its enumeration completes only if asked; restart it if it aborts
        // (a network change), so Macs that come later still appear.
        watcher.Stopped += (_, _) => { watcher = null; };
        watcher.Start();
    }

    /// <summary>Starts again: after a network change, or the person's Refresh.</summary>
    public void Restart()
    {
        Stop();
        lock (gate) rows.Clear();
        Changed?.Invoke();
        Start();
    }

    void Upsert(string id, string name, IReadOnlyDictionary<string, object?> props, DiscoveredMac? previous = null)
    {
        string? Str(string key) => props.TryGetValue(key, out var v) ? v as string : null;
        var instance = Str("System.Devices.Dnssd.InstanceName") ?? previous?.ServiceName ?? name;
        var addresses = props.TryGetValue("System.Devices.IpAddress", out var a) && a is string[] list ? list : [];
        // Prefer an IPv4 address (the Mac's Wi-Fi or Ethernet), then IPv6, then the .local name.
        var host = addresses.FirstOrDefault(x => x.Contains('.') && !x.Contains(':'))
                   ?? addresses.FirstOrDefault()
                   ?? Str("System.Devices.Dnssd.HostName")?.TrimEnd('.')
                   ?? previous?.Host;
        int port = props.TryGetValue("System.Devices.Dnssd.PortNumber", out var p) && p is ushort u ? u
                 : p is int i ? i : previous?.Port ?? 0;
        var txt = previous?.Txt.ToDictionary(kv => kv.Key, kv => kv.Value) ?? new Dictionary<string, string?>();
        if (props.TryGetValue("System.Devices.Dnssd.TextAttributes", out var t) && t is string[] attributes)
        {
            txt.Clear();
            foreach (var attr in attributes)
            {
                var eq = attr.IndexOf('=');
                // A key without "=" is a boolean attribute: present, no value (RFC 6763 §6.4).
                if (eq < 0) txt[attr] = null; else txt[attr[..eq]] = attr[(eq + 1)..];
            }
        }
        if (host is null || port == 0) return;
        lock (gate) rows[id] = new DiscoveredMac(id, instance, host, port, txt);
        Core.Diagnostics.Log($"bonjour: {instance} at {host}:{port} (addresses {string.Join(", ", addresses)}; TXT keys {string.Join(",", txt.Keys)})");
        Changed?.Invoke();
    }

    public void Stop()
    {
        if (watcher is { Status: DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted } w) w.Stop();
        watcher = null;
    }

    public void Dispose() => Stop();
}
