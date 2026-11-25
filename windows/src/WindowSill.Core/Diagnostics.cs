namespace WindowSill.Core;

/// <summary>
/// The connection's story, line by line (dial, TLS, the first messages, the end), for a log file the
/// app keeps. Never carries what is typed, copied or shown: only kinds, sizes, names and errors.
/// </summary>
public static class Diagnostics
{
    public static event Action<string>? Line;

    public static void Log(string text) => Line?.Invoke($"{DateTimeOffset.Now:HH:mm:ss.fff} {text}");
}
