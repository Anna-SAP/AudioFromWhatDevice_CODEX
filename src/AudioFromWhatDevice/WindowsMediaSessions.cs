namespace AudioFromWhatDevice;

#if WINDOWS10_0_19041_0_OR_GREATER
using Windows.Media.Control;

// What Windows itself lists as media playback: the sessions behind the keyboard media keys and the
// Quick Settings player. They cover the apps on this PC, and any companion app that publishes a
// phone's playback there. Used from the media thread only.
internal sealed class WindowsMediaSessions
{
    private GlobalSystemMediaTransportControlsSessionManager? manager;
    private Dictionary<string, GlobalSystemMediaTransportControlsSession> current = new(StringComparer.Ordinal);
    public string? Error { get; private set; }

    public MediaSession[] Read()
    {
        var result = new List<MediaSession>();
        var sessions = new Dictionary<string, GlobalSystemMediaTransportControlsSession>(StringComparer.Ordinal);
        try
        {
            manager ??= GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().GetAwaiter().GetResult();
            foreach (var session in manager.GetSessions())
            {
                // A session can end between being listed and being read; skip it, keep the others.
                try
                {
                    var app = session.SourceAppUserModelId ?? "";
                    var playback = session.GetPlaybackInfo();
                    var key = "win:" + app;
                    for (var copy = 2; sessions.ContainsKey(key); copy++) key = $"win:{app}#{copy}";
                    var (title, artist) = Properties(session);
                    result.Add(new(key, WindowsMediaApps.Origin(app), WindowsMediaApps.Name(app),
                        playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                    {
                        Title = title, Artist = artist,
                        CanPause = playback.Controls.IsPauseEnabled, CanPlay = playback.Controls.IsPlayEnabled
                    });
                    sessions.Add(key, session);
                }
                catch (Exception) { }
            }
            Error = null;
        }
        catch (Exception ex)
        {
            // Ask for a new manager next time: the old one is useless after a shell restart.
            manager = null;
            Error = "无法读取 Windows 媒体会话：" + ex.Message;
        }
        current = sessions;
        return result.ToArray();
    }

    private static (string? Title, string? Artist) Properties(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            var properties = session.TryGetMediaPropertiesAsync().AsTask().GetAwaiter().GetResult();
            return (Blank(properties?.Title), Blank(properties?.Artist));
        }
        catch (Exception) { return (null, null); }
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    public bool Send(MediaSession target, bool pause)
    {
        if (!current.TryGetValue(target.Key, out var session)) return false;
        try
        {
            return (pause ? session.TryPauseAsync() : session.TryPlayAsync()).AsTask().GetAwaiter().GetResult();
        }
        catch (Exception) { return false; }
    }
}
#else
// Built without the Windows SDK projection (the compiler-only verification script): no PC sessions.
internal sealed class WindowsMediaSessions
{
    public string? Error => null;
    public MediaSession[] Read() => [];
    public bool Send(MediaSession target, bool pause) => false;
}
#endif

internal static class WindowsMediaApps
{
    // Phone Link is the one in-box app that mirrors a phone; its sessions, if it publishes any,
    // are the phone's playback rather than this PC's.
    public static MediaOrigin Origin(string appUserModelId) =>
        appUserModelId.Contains("Microsoft.YourPhone", StringComparison.OrdinalIgnoreCase) ? MediaOrigin.Phone : MediaOrigin.ThisPc;

    // A readable name from the app user model ID: "Spotify.exe", "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify",
    // "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "MSEdge", a hash for some desktop apps,
    // "Comet.QS4PLG7L36JTSDVSNQ5M67CPU.UserData.Profile1" for a browser profile, "com.squirrel.slack.slack".
    public static string Name(string appUserModelId)
    {
        var id = appUserModelId.Trim();
        if (id.Length == 0) return "未知应用";
        if (Origin(id) == MediaOrigin.Phone) return "Phone Link";
        foreach (var (marker, name) in Known)
            if (id.Contains(marker, StringComparison.OrdinalIgnoreCase)) return name;
        var bang = id.IndexOf('!');
        // Packaged app: the package name, without publisher prefix and hash.
        if (bang > 0) id = id[..bang].Split('_')[0].Split('.')[^1];
        else if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) id = id[..^4];
        else if (id.Split('.', StringSplitOptions.RemoveEmptyEntries) is { Length: > 1 } parts)
            // Dotted desktop IDs lead with the app, unless written like a domain, which ends with it.
            id = parts[0].ToLowerInvariant() is "com" or "org" or "net" or "io" ? parts[^1] : parts[0];
        return id.Length > 24 ? id[..23] + "…" : id;
    }

    private static readonly (string Marker, string Name)[] Known =
    [
        ("MSEdge", "Edge"), ("Chrome", "Chrome"), ("308046B0AF4A39CB", "Firefox"), ("Firefox", "Firefox"),
        ("ZuneMusic", "媒体播放器"), ("ZuneVideo", "电影和电视"), ("cloudmusic", "网易云音乐"), ("QQMusic", "QQ音乐")
    ];
}
