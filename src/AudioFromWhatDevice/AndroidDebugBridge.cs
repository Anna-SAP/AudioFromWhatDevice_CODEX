using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace AudioFromWhatDevice;

// A headset connected to this PC and to a phone plays the phone's audio over a link the PC cannot
// see, and Bluetooth gives the PC no way to pause it. The Android Debug Bridge does reach the phone:
// it reports what the phone plays and where the sound goes, and delivers the pause and play keys.

internal sealed record AdbDevice(string Serial, string State, string? Model);

internal sealed class AdbException(string message) : IOException(message);

// Talks to the ADB server on this PC (the process adb.exe leaves running) in its own socket
// protocol, so a poll every few seconds does not start a process each time.
internal static class AdbClient
{
    private static int Port =>
        int.TryParse(Environment.GetEnvironmentVariable("ANDROID_ADB_SERVER_PORT"), out var port) && port is > 0 and < 65536 ? port : 5037;

    public static AdbDevice[] Devices(int timeout = 3000)
    {
        using var socket = Open(timeout);
        Request(socket, "host:devices-l");
        return ParseDevices(ReadBlock(socket));
    }

    // Asks the server to reach a phone listening for ADB over Wi-Fi. Returns the server's answer.
    public static string Connect(string address, int timeout = 6000)
    {
        using var socket = Open(timeout);
        Request(socket, "host:connect:" + address);
        return ReadBlock(socket).Trim();
    }

    public static string Shell(string serial, string command, int timeout = 6000)
    {
        using var socket = Open(timeout);
        Request(socket, "host:transport:" + serial);
        Request(socket, "shell:" + command);
        // The phone closes the stream when the command ends.
        var output = new MemoryStream();
        var buffer = new byte[16384];
        var clock = Stopwatch.StartNew();
        for (int read; (read = socket.Receive(buffer)) > 0;)
        {
            output.Write(buffer, 0, read);
            if (output.Length > 4 << 20 || clock.ElapsedMilliseconds > timeout) throw new AdbException("手机的回复过长或超时");
        }
        return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
    }

    private static Socket Open(int timeout)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
            { NoDelay = true, SendTimeout = timeout, ReceiveTimeout = timeout };
        try
        {
            // Windows takes about two seconds to refuse a closed local port; do not wait longer.
            if (!socket.ConnectAsync(IPAddress.Loopback, Port).Wait(Math.Min(timeout, 3000)))
                throw new AdbException("ADB 服务没有响应");
            return socket;
        }
        catch (Exception ex)
        {
            socket.Dispose();
            if (ex is AggregateException { InnerException: SocketException inner }) throw inner;
            throw;
        }
    }

    // A request is its length as four hex digits, then the text; the answer starts with OKAY or FAIL.
    private static void Request(Socket socket, string text)
    {
        var payload = Encoding.UTF8.GetBytes(text);
        socket.Send(Encoding.ASCII.GetBytes(payload.Length.ToString("x4", CultureInfo.InvariantCulture)));
        socket.Send(payload);
        var status = Encoding.ASCII.GetString(ReadExact(socket, 4));
        if (status == "OKAY") return;
        throw new AdbException(status == "FAIL" ? ReadBlock(socket) : "ADB 服务的回复无法识别");
    }

    private static string ReadBlock(Socket socket)
    {
        var header = Encoding.ASCII.GetString(ReadExact(socket, 4));
        if (!int.TryParse(header, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var length))
            throw new AdbException("ADB 服务的回复无法识别");
        return Encoding.UTF8.GetString(ReadExact(socket, length));
    }

    private static byte[] ReadExact(Socket socket, int length)
    {
        var buffer = new byte[length];
        for (var offset = 0; offset < length;)
        {
            var read = socket.Receive(buffer, offset, length - offset, SocketFlags.None);
            if (read == 0) throw new AdbException("ADB 服务中断了连接");
            offset += read;
        }
        return buffer;
    }

    // "serial  device product:x model:Pixel_7 device:y transport_id:3", one line per phone.
    internal static AdbDevice[] ParseDevices(string text) => text
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        .Where(fields => fields.Length >= 2)
        .Select(fields => new AdbDevice(fields[0], fields[1],
            fields.FirstOrDefault(field => field.StartsWith("model:", StringComparison.Ordinal))?[6..].Replace('_', ' ')))
        .ToArray();

    public static string? FindExecutable(string? configured)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string?[] sdkRoots = [Environment.GetEnvironmentVariable("ANDROID_HOME"), Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"),
            local.Length > 0 ? Path.Combine(local, "Android", "Sdk") : null];
        var candidates = new List<string?> { configured, Path.Combine(AppContext.BaseDirectory, "adb.exe"),
            Path.Combine(AppContext.BaseDirectory, "platform-tools", "adb.exe") };
        candidates.AddRange(sdkRoots.Select(root => string.IsNullOrEmpty(root) ? null : Path.Combine(root, "platform-tools", "adb.exe")));
        candidates.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(folder => folder.Trim().Trim('"')).Where(folder => folder.Length > 0)
            .Select(folder => (string?)Path.Combine(folder, "adb.exe")));
        return candidates.FirstOrDefault(candidate =>
        {
            try { return !string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate); }
            catch (ArgumentException) { return false; }
        });
    }

    // The server keeps running after this returns, as it does after any adb command.
    public static bool StartServer(string executable)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(executable, "start-server")
                { UseShellExecute = false, CreateNoWindow = true });
            if (process is null) return false;
            if (process.WaitForExit(15000)) return process.ExitCode == 0;
            process.Kill();
            return false;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return false; }
    }
}

internal sealed record AndroidSession(string Package, bool Playing, string? Title, string? Artist);

// Reads the two reports the phone prints for ADB: its media sessions and its audio routing.
internal static class AndroidMedia
{
    public const string Separator = "@@AFWD-AUDIO@@";

    // One round trip. Only the music stream and the connected-device lines of the long audio report
    // are needed; grep on the phone keeps the rest from crossing the link every poll.
    public const string Query = "dumpsys media_session; echo " + Separator +
        "; dumpsys audio | grep -E -A 12 '^- STREAM_MUSIC|DeviceInfo: type'";

    // The dedicated command answers at once; `input` works on every release but starts a runtime first.
    public static string KeyCommand(bool pause) => pause
        ? "cmd media_session dispatch pause >/dev/null 2>&1 || input keyevent 127"
        : "cmd media_session dispatch play >/dev/null 2>&1 || input keyevent 126";

    private static readonly Dictionary<string, string> Apps = new(StringComparer.Ordinal)
    {
        ["com.spotify.music"] = "Spotify", ["com.netease.cloudmusic"] = "网易云音乐", ["com.tencent.qqmusic"] = "QQ音乐",
        ["com.kugou.android"] = "酷狗音乐", ["cn.kuwo.player"] = "酷我音乐", ["com.ximalaya.ting.android"] = "喜马拉雅",
        ["tv.danmaku.bili"] = "哔哩哔哩", ["com.ss.android.ugc.aweme"] = "抖音", ["com.tencent.mm"] = "微信",
        ["com.google.android.youtube"] = "YouTube", ["com.google.android.apps.youtube.music"] = "YouTube Music",
        ["com.apple.android.music"] = "Apple Music", ["com.android.chrome"] = "Chrome", ["org.videolan.vlc"] = "VLC",
        ["app.podcast.cosmos"] = "小宇宙", ["fm.qingting.qtradio"] = "蜻蜓FM", ["com.yibasan.lizhifm"] = "荔枝",
        ["com.luojilab.player"] = "得到", ["com.tencent.weread"] = "微信读书", ["com.luna.music"] = "汽水音乐",
        ["com.xs.fm"] = "番茄畅听", ["cmccwm.mobilemusic"] = "咪咕音乐", ["com.tencent.qqlive"] = "腾讯视频",
        ["com.qiyi.video"] = "爱奇艺", ["com.youku.phone"] = "优酷", ["com.xingin.xhs"] = "小红书",
        ["com.smile.gifmaker"] = "快手", ["com.sec.android.app.music"] = "三星音乐", ["com.audible.application"] = "Audible",
        ["au.com.shiftyjelly.pocketcasts"] = "Pocket Casts", ["org.mozilla.firefox"] = "Firefox", ["com.microsoft.emmx"] = "Edge"
    };

    // Words that end many package names without naming the app: "com.spotify.music", "com.kugou.android".
    private static readonly HashSet<string> GenericParts = new(StringComparer.OrdinalIgnoreCase)
        { "android", "app", "apps", "application", "client", "mobile", "phone", "music", "player", "video", "lite", "pro", "free", "hd" };

    // ADB cannot read an app's display name, so an app missing from the table is named by the most
    // telling part of its package: "com.example.tunes" is "tunes".
    public static string AppName(string package)
    {
        if (Apps.TryGetValue(package, out var name)) return name;
        var parts = package.Split('.', StringSplitOptions.RemoveEmptyEntries);
        // Never the leading "com" or "org": it says nothing.
        for (var index = parts.Length - 1; index > 0; index--)
            if (!GenericParts.Contains(parts[index])) return parts[index];
        return package;
    }

    // Sessions come in priority order: the one the media keys reach first leads the list.
    public static AndroidSession[] ParseSessions(string report)
    {
        var sessions = new List<AndroidSession>();
        string? package = null, title = null, artist = null;
        var active = false;
        int? state = null;
        void Close()
        {
            // 3 is playing and 6 buffering; anything else is paused, stopped or not started.
            if (package is not null && active && state is not null)
                sessions.Add(new(package, state is 3 or 6, title, artist));
            (package, title, artist, active, state) = (null, null, null, false, null);
        }
        foreach (var raw in report.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("package=", StringComparison.Ordinal)) { Close(); package = line[8..]; }
            else if (package is null) continue;
            else if (line.StartsWith("active=", StringComparison.Ordinal)) active = line == "active=true";
            // "state=3" up to Android 12, "state=PLAYING(3)" since.
            else if (Regex.Match(line, @"^state=PlaybackState \{state=(?:[A-Z_]+\()?(\d+)") is { Success: true } match)
                state = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            else if (line.StartsWith("metadata:", StringComparison.Ordinal))
                (title, artist) = ParseDescription(line);
        }
        Close();
        return sessions.ToArray();
    }

    // "metadata: size=11, description=Title, Artist, Album". Commas inside a title are not escaped,
    // so with more than three parts the text before the last one is kept whole.
    private static (string? Title, string? Artist) ParseDescription(string line)
    {
        var start = line.IndexOf("description=", StringComparison.Ordinal);
        if (start < 0) return (null, null);
        var parts = line[(start + 12)..].Split(", ");
        static string? Clean(string value) => value.Trim() is { Length: > 0 } text && text != "null" ? text : null;
        return parts.Length == 3 ? (Clean(parts[0]), Clean(parts[1])) : (Clean(string.Join(", ", parts[..Math.Max(1, parts.Length - 1)])), null);
    }

    // Where the music stream goes. Null when the report has no such line (grep missing, format changed).
    public static (bool? ViaBluetooth, string[] Names) ParseRoute(string report)
    {
        var lines = report.Split('\n').Select(line => line.Trim()).ToArray();
        var music = Array.FindIndex(lines, line => line.StartsWith("- STREAM_MUSIC", StringComparison.Ordinal));
        string[]? outputs = null;
        for (var index = music + 1; music >= 0 && index < lines.Length && !lines[index].StartsWith("- STREAM_", StringComparison.Ordinal); index++)
        {
            if (!lines[index].StartsWith("Devices:", StringComparison.Ordinal)) continue;
            // "bt_a2dp" up to Android 13, "bt_a2dp(80)" since; several when the sound is duplicated.
            outputs = lines[index][8..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(name => name.Split('(')[0]).ToArray();
            break;
        }
        if (outputs is null) return (null, []);
        var bluetooth = outputs.Where(IsBluetoothOutput).ToHashSet(StringComparer.Ordinal);
        // "[DeviceInfo: type:0x80 (bt_a2dp) name:OWS Pro addr:…": the name of each connected output.
        var names = lines.Select(line => Regex.Match(line, @"DeviceInfo: type:0x[0-9a-f]+ \(([a-z0-9_]+)\) name:(.*?) addr:"))
            .Where(match => match.Success && bluetooth.Contains(match.Groups[1].Value))
            .Select(match => match.Groups[2].Value.Trim()).Where(name => name.Length > 0).Distinct().ToArray();
        return (bluetooth.Count > 0, names);
    }

    // Media outputs only: bt_sco carries calls, not music.
    private static bool IsBluetoothOutput(string name) =>
        name.StartsWith("bt_a2dp", StringComparison.Ordinal) || name.StartsWith("ble_", StringComparison.Ordinal) ||
        name.StartsWith("hearing_aid", StringComparison.Ordinal);

    // The phone's model is part of the name only when asked for: with one phone it is just noise.
    public static MediaSession? ToSession(AdbDevice device, string output, bool nameDevice = false)
    {
        var split = output.Replace("\r", "").Split(Separator, 2);
        var sessions = ParseSessions(split[0]);
        // The playing session, else the paused one the play key would resume.
        var current = sessions.FirstOrDefault(session => session.Playing) ?? sessions.FirstOrDefault();
        if (current is null) return null;
        var (bluetooth, names) = ParseRoute(split.Length > 1 ? split[1] : "");
        var phone = !nameDevice || string.IsNullOrWhiteSpace(device.Model) ? "" : device.Model + " · ";
        return new("adb:" + device.Serial, MediaOrigin.Phone, phone + AppName(current.Package), current.Playing)
            { Title = current.Title, Artist = current.Artist, ViaBluetooth = bluetooth, BluetoothNames = names };
    }
}

// The phone side of the media monitor. It polls on a thread of its own: a missing ADB server or an
// unreachable phone takes seconds to fail, and pausing must not wait behind that.
internal sealed class AndroidPlayback(AppSettings settings)
{
    private readonly AutoResetEvent wake = new(false);
    private long nextServerStart, nextConnect;
    private long nextPoll;
    private MediaSession[] sessions = [];
    private PhoneStatus status = new(PhoneLink.Checking);
    public MediaSession[] Sessions => Volatile.Read(ref sessions);
    public PhoneStatus Status { get => Volatile.Read(ref status); private set => Volatile.Write(ref status, value); }

    // The settings changed: retry the server and the address now rather than at the next interval.
    public void Reset()
    {
        Interlocked.Exchange(ref nextServerStart, 0);
        Interlocked.Exchange(ref nextConnect, 0);
        PollSoon(0);
    }

    public void PollSoon(int delay)
    {
        var due = Environment.TickCount64 + delay;
        long current;
        do { current = Interlocked.Read(ref nextPoll); }
        while (due < current && Interlocked.CompareExchange(ref nextPoll, due, current) != current);
        wake.Set();
    }

    public void Run(WaitHandle stop)
    {
        while (!stop.WaitOne(0))
        {
            var now = Environment.TickCount64;
            if (now >= Interlocked.Read(ref nextPoll))
            {
                // Unset while the poll runs, so a time a command asks for meanwhile is kept afterwards.
                Interlocked.Exchange(ref nextPoll, long.MaxValue);
                var found = Poll(now);
                Volatile.Write(ref sessions, found ?? []);
                // A phone is polled every 3 seconds; without one, looking again every 10 is enough.
                Interlocked.CompareExchange(ref nextPoll, now + (found is null ? 10000 : 3000), long.MaxValue);
            }
            var wait = Interlocked.Read(ref nextPoll) - Environment.TickCount64;
            WaitHandle.WaitAny([stop, wake], (int)Math.Clamp(wait, 0, 1000));
        }
    }

    // Null when there is no phone to ask.
    private MediaSession[]? Poll(long now)
    {
        if (!settings.AndroidPlayback) { Status = new(PhoneLink.Off); return null; }
        try
        {
            var devices = ListDevices(now);
            if (devices is null) return null;
            var address = settings.AndroidAddress;
            if (address is not null && !devices.Any(device => device.Serial == address && device.State == "device") && now >= nextConnect)
            {
                nextConnect = now + 15000;
                AdbClient.Connect(address);
                devices = AdbClient.Devices();
            }
            var online = devices.Where(device => device.State == "device").ToArray();
            if (online.Length == 0)
            {
                var waiting = devices.FirstOrDefault(device => device.State == "unauthorized") ?? devices.FirstOrDefault();
                Status = waiting is null ? new(PhoneLink.NoDevice) :
                    new(waiting.State == "unauthorized" ? PhoneLink.Unauthorized : PhoneLink.Offline, waiting.Model ?? waiting.Serial);
                return null;
            }
            var found = online.Select(device => AndroidMedia.ToSession(device, AdbClient.Shell(device.Serial, AndroidMedia.Query), online.Length > 1))
                .OfType<MediaSession>().ToArray();
            Status = new(PhoneLink.Connected, string.Join("、", online.Select(device => device.Model ?? device.Serial)));
            return found;
        }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException)
        {
            Status = new(PhoneLink.NoServer, "ADB 出错：" + ex.Message);
            return null;
        }
    }

    private AdbDevice[]? ListDevices(long now)
    {
        try { return AdbClient.Devices(); }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException)
        {
            // Nothing listens: start the server when adb.exe is installed, at most once a minute.
            var executable = AdbClient.FindExecutable(settings.AdbPath);
            if (executable is not null && now >= nextServerStart)
            {
                nextServerStart = now + 60000;
                if (AdbClient.StartServer(executable)) return AdbClient.Devices();
            }
            Status = new(PhoneLink.NoServer, executable is null ? "未找到 adb.exe" : "ADB 服务未能启动");
            return null;
        }
    }

    public bool Send(MediaSession session, bool pause)
    {
        try
        {
            AdbClient.Shell(session.Key["adb:".Length..], AndroidMedia.KeyCommand(pause));
            return true;
        }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException) { return false; }
    }
}
