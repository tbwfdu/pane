using WindowSill.Core.Net;
using WindowSill.Core.Pairing;

namespace WindowSill.Core.Session;

/// <summary>A Sill host Bonjour found (`_sill._tcp`): its service name, where it resolved, and its TXT record.</summary>
public sealed record DiscoveredMac(string Id, string ServiceName, string Host, int Port, IReadOnlyDictionary<string, string?> Txt)
{
    public HomeDoorTxt.Door Door => HomeDoorTxt.FromTxt(Txt);
    public string? Tag => Txt.FirstOrDefault(kv => string.Equals(kv.Key, RecognitionTag.TxtKey, StringComparison.OrdinalIgnoreCase)).Value;
    public Endpoint Endpoint => new(Host, Port, $"{ServiceName} ({Host})");
}

/// <summary>How a row is dialed (DiscoveryPolicy.HomeDial, docs/home-pairing-plan.md §7.4).</summary>
public enum HomeDial
{
    /// <summary>`sill/1`, pinned to the saved Mac's key; connected at its first window list.</summary>
    Pinned,
    /// <summary>`sill/1` taking any key: an unsaved Mac on an open door (`p=0`). Nothing is saved.</summary>
    AnyKey,
    /// <summary>The ask (`sill-pair/1`, "ask") pinned to the saved key: a saved Mac that removed this PC.</summary>
    AskPinned,
    /// <summary>The ask taking any key: an unsaved Mac that requires pairing.</summary>
    AskAnyKey,
    /// <summary>Plain TCP: a development host with no `p`, only when this PC allows it.</summary>
    Plain,
    /// <summary>Nothing dialed: the Mac's Sill is too old (a plain door) for a release client.</summary>
    UpdateSill,
}

public static class DiscoveryPolicy
{
    /// <summary>
    /// The dial for a click on a row, from its door and what this PC knows of its Mac.
    /// <paramref name="allowPlain"/>: this PC's "development hosts" switch (a SillHost without
    /// --pairing); a Mac ever seen over TLS is never dialed plain (no downgrade).
    /// </summary>
    public static HomeDial ForClick(HomeDoorTxt.Door door, SavedMac? saved, bool allowPlain)
    {
        switch (door)
        {
            case HomeDoorTxt.Door.Plain:
                return allowPlain && saved is null ? HomeDial.Plain : HomeDial.UpdateSill;
            default:
                if (saved is not null) return saved.Revoked ? HomeDial.AskPinned : HomeDial.Pinned;
                return door == HomeDoorTxt.Door.Open ? HomeDial.AnyKey : HomeDial.AskAnyKey;
        }
    }

    /// <summary>
    /// The saved Mac a row is: its TXT tag made with a saved recognition key, else a saved Mac under
    /// its Bonjour name (dialed pinned to that Mac's key all the same, so a look-alike cannot answer).
    /// </summary>
    public static SavedMac? SavedFor(DiscoveredMac row, IEnumerable<SavedMac> saved)
    {
        var list = saved as IList<SavedMac> ?? saved.ToList();
        if (row.Tag is { } tag)
            foreach (var mac in list)
                if (mac.RecognitionKeyBytes is { } key && RecognitionTag.Matches(tag, key)) return mac;
        return list.FirstOrDefault(m => m.BonjourName == row.ServiceName);
    }

    public static string UpdateSillStatus(string mac) =>
        $"{mac} runs a Sill that is too old for Window Sill. Update Sill on the Mac.";

    /// <summary>What the row's caption says.</summary>
    public static string Caption(HomeDoorTxt.Door door, SavedMac? saved) => (door, saved) switch
    {
        (_, { Revoked: true }) => "Not paired",
        (_, not null) => "Paired",
        (HomeDoorTxt.Door.Open, null) => "Open to any device",
        (HomeDoorTxt.Door.PairingRequired, null) => "Click to pair",
        _ => "Development host",
    };
}

/// <summary>The automatic reconnect after a session ends without a goodbye that forbids it.</summary>
public static class ReconnectPolicy
{
    /// <summary>Seconds before the next try: 1, 2, 4, 8, then every 15.</summary>
    public static TimeSpan Delay(int attempt) => TimeSpan.FromSeconds(attempt switch { 0 => 1, 1 => 2, 2 => 4, 3 => 8, _ => 15 });
    /// <summary>The reconnect gives up after this long and leaves the Mac as a row to click.</summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromMinutes(2);
}
