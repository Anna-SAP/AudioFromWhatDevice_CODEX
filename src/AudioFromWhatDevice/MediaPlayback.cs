using System.Text;
using System.Text.Json;

namespace AudioFromWhatDevice;

internal enum MediaOrigin { ThisPc, Phone }

// One playback that can be paused and resumed: an app on this PC, or a phone reached over ADB.
internal sealed record MediaSession(string Key, MediaOrigin Origin, string Source, bool IsPlaying)
{
    public string? Title { get; init; }
    public string? Artist { get; init; }
    public bool CanPause { get; init; } = true;
    public bool CanPlay { get; init; } = true;
    // Phone only: whether its media audio goes to a Bluetooth device, and what the phone calls it.
    // Null and empty when the phone does not say.
    public bool? ViaBluetooth { get; init; }
    public string[] BluetoothNames { get; init; } = [];

    public string Label
    {
        get
        {
            var track = string.Join(" — ", new[] { Title, Artist }.Where(part => !string.IsNullOrWhiteSpace(part)));
            return (Origin == MediaOrigin.Phone ? "手机 · " : "本机 · ") + Source + (track.Length > 0 ? " · " + track : "");
        }
    }

    // The label cut to a display width, for a menu line. Episode titles run to a full sentence, and
    // one long line would stretch the whole menu across the screen.
    public string ShortLabel(int width = 60) => MediaControl.Fit(Label, width);
}

internal enum PhoneLink { Checking, Off, NoServer, NoDevice, Unauthorized, Offline, Connected }

internal sealed record PhoneStatus(PhoneLink State, string? Detail = null)
{
    public string Text => State switch
    {
        PhoneLink.Checking => "正在检查",
        PhoneLink.Off => "未启用",
        PhoneLink.NoServer => Detail ?? "ADB 服务未运行",
        PhoneLink.NoDevice => "ADB 已就绪，未发现手机",
        PhoneLink.Unauthorized => $"等待手机上允许调试（{Detail}）",
        PhoneLink.Offline => $"手机离线（{Detail}）",
        _ => $"已连接 {Detail}"
    };
}

internal sealed record MediaSnapshot(MediaSession[] Sessions, PhoneStatus Phone)
{
    // Sessions paused from this app and still paused: what "resume" brings back.
    public string[] PausedHere { get; init; } = [];
    public string? WindowsError { get; init; }
    public static MediaSnapshot Empty { get; } = new([], new(PhoneLink.Checking));
}

internal sealed record MediaAction(bool Pause, MediaSession[] Targets);

internal static class MediaControl
{
    // The one-click action. Anything playing, on the phone or on this PC, is paused together, so the
    // headset goes quiet whichever device feeds it. Otherwise it resumes exactly what it paused; it
    // never starts something the user did not stop from here.
    public static MediaAction Primary(MediaSnapshot media)
    {
        var playing = Ordered(media.Sessions.Where(session => session.IsPlaying && session.CanPause));
        if (playing.Length > 0) return new(true, playing);
        return new(false, Ordered(media.Sessions.Where(session =>
            !session.IsPlaying && session.CanPlay && media.PausedHere.Contains(session.Key))));
    }

    public static MediaSession[] Ordered(IEnumerable<MediaSession> sessions) => sessions
        .OrderByDescending(session => session.Origin == MediaOrigin.Phone)
        .ThenByDescending(session => session.IsPlaying)
        .ThenBy(session => session.Key, StringComparer.Ordinal).ToArray();

    // A phone that is playing, unless it says the sound stays off Bluetooth (its own speaker, a cable).
    public static MediaSession? PhonePlayback(MediaSnapshot? media) => media?.Sessions.FirstOrDefault(session =>
        session.Origin == MediaOrigin.Phone && session.IsPlaying && session.ViaBluetooth != false);

    // The endpoint of this PC that is the headset the playing phone names as its Bluetooth output.
    // Only a name match counts: a phone that merely plays over some Bluetooth device proves nothing
    // about the headset connected here.
    public static string? PhoneOutputEndpoint(MediaSnapshot? media, IEnumerable<EndpointSnapshot> devices)
    {
        if (PhonePlayback(media) is not { ViaBluetooth: true } phone) return null;
        var names = phone.BluetoothNames.Select(Normalize).Where(name => name.Length >= 3).ToArray();
        var matches = devices.Where(device => device.IsAvailable && device.IsBluetooth &&
            names.Any(name => Normalize(device.Name).Contains(name, StringComparison.Ordinal)))
            .OrderBy(device => device.Id, StringComparer.Ordinal).ToArray();
        // Several endpoints of one headset share a Container ID; two headsets of one model stay ambiguous.
        var containers = matches.Select(device => device.ContainerId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return matches.Length == 1 || matches.Length > 1 && containers is [not null] ? matches[0].Id : null;
    }

    // Width in menu columns: a CJK character takes two. Longer text ends in an ellipsis.
    public static string Fit(string text, int width)
    {
        if (Width(text) <= width) return text;
        var used = 0;
        var kept = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var size = rune.IsAscii ? 1 : 2;
            // The last two columns are the ellipsis.
            if (used + size > width - 2) break;
            used += size;
            kept += rune.Utf16SequenceLength;
        }
        return text[..kept].TrimEnd(' ', '·', '—') + "…";
    }

    private static int Width(string text) => text.EnumerateRunes().Sum(rune => rune.IsAscii ? 1 : 2);

    // "耳机 (OWS Pro)" on Windows and "OWS Pro" on the phone are the same device.
    private static string Normalize(string name) => string.Concat(name.EnumerateRunes()
        .Where(Rune.IsLetterOrDigit).Select(rune => rune.ToString())).ToLowerInvariant();

    // The PC meter cannot hear what the phone sends to the headset; say so instead of "no signal".
    public static string Status(EndpointSnapshot device, string? phoneEndpointId) =>
        device.Id == phoneEndpointId && device.IsAvailable && device.Error is null &&
        device.Activity is not (Activity.Signal or Activity.Recent) ? "正在播放手机内容" : device.Status;
}

// Options the user sets from the tray. Saved next to the device labels.
internal sealed class AppSettings
{
    private sealed record Stored(bool AndroidPlayback = true, string? AndroidAddress = null, string? AdbPath = null);

    private readonly string path;
    private Stored stored = new();

    public AppSettings(string? path = null)
    {
        this.path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AudioFromWhatDevice", "settings.json");
        try
        {
            if (File.Exists(this.path)) stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(this.path)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    // Read by the media thread while the UI thread replaces the whole record.
    public bool AndroidPlayback => Volatile.Read(ref stored).AndroidPlayback;
    // Optional "host:port" of the phone's ADB-over-Wi-Fi listener, reconnected whenever it drops.
    public string? AndroidAddress => Volatile.Read(ref stored).AndroidAddress;
    // Optional full path of adb.exe, for installs outside the usual places. Edited in the file.
    public string? AdbPath => Volatile.Read(ref stored).AdbPath;

    public void Save(bool androidPlayback, string? androidAddress)
    {
        androidAddress = string.IsNullOrWhiteSpace(androidAddress) ? null : androidAddress.Trim();
        if (androidAddress is not null && !IsAddress(androidAddress))
            throw new ArgumentException("请输入手机的 IP 地址和端口，例如 192.168.1.23:5555。");
        var next = stored with { AndroidPlayback = androidPlayback, AndroidAddress = androidAddress };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(next, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, true);
            Volatile.Write(ref stored, next);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    // The address goes to the ADB server as text; accept nothing but a host name or IP and a port.
    internal static bool IsAddress(string text)
    {
        var colon = text.LastIndexOf(':');
        return colon > 0 && int.TryParse(text[(colon + 1)..], out var port) && port is > 0 and < 65536 &&
            text[..colon].All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') && text.Length <= 80;
    }
}
