using AudioFromWhatDevice;
using Microsoft.Win32;

var count = 0;
void Expect(Activity expected, Activity actual, string scenario)
{
    if (expected != actual) throw new Exception($"{scenario}: expected {expected}, got {actual}");
    count++;
}
var state = new ActivityState();
Expect(Activity.NoSignal, state.Update(0, false, 1, 1000), "Available does not mean playing");
Expect(Activity.Signal, state.Update(.01f, false, 1, 1050), "Signal detected");
Expect(Activity.Recent, state.Update(0, false, 1, 1649), "Short gap has hold status");
Expect(Activity.NoSignal, state.Update(0, false, 1, 1650), "Hold expires at 600 ms");
Expect(Activity.Signal, state.Update(.01f, false, 1, 1700), "Signal resumes");
Expect(Activity.Muted, state.Update(.9f, true, 1, 1750), "Pre-volume peak cannot override mute");
Expect(Activity.NoSignal, state.Update(0, false, 1, 1800), "Mute clears previous hold");
Expect(Activity.Muted, state.Update(.9f, false, 0, 1850), "Zero gain is not output");
Expect(Activity.NoSignal, state.Update(float.NaN, false, 1, 1900), "Invalid peak is not activity");
Expect(Activity.NoSignal, state.Update(ActivityState.Threshold, false, 1, 1950), "Noise threshold");
// Same display name must not cause state to be shared between physical endpoints.
var first = new EndpointSnapshot("endpoint-a", "Headphones", null, .1f, 1, false, false, Activity.Signal, null);
var second = first with { Id = "endpoint-b", Activity = Activity.NoSignal };
var byId = new[] { first, second }.ToDictionary(d => d.Id);
if (byId.Count != 2 || first.ShortId == second.ShortId) throw new Exception("Endpoint identity was collapsed");
count++;

void Check(bool condition, string scenario)
{
    if (!condition) throw new Exception(scenario);
    count++;
}
Check(TrayLabels.Suggest("扬声器 (Realtek(R) Audio)") == "RT", "Recognizable sound card label");
Check(TrayLabels.Suggest("扬声器 (MagicMic Virtual Audio Device(WDM))") == "MM", "Recognizable virtual device label");
Check(TrayLabels.Suggest("耳机 (WH-1000XM5)") == "XM5", "Preserve headset model suffix");
Check(TrayLabels.Suggest("Galaxy Buds2 Pro") == "B2", "Do not truncate into the middle of a model word");
Check(TrayLabels.Suggest("耳机 (华为蓝牙耳机)") == "华为", "Use actual Chinese brand, not endpoint prefix");
Check(TrayLabels.IsValid("耳机") && TrayLabels.IsValid("XM5") && TrayLabels.IsValid("AB12"), "Supported short labels");
Check(!TrayLabels.IsValid("蓝牙耳机") && !TrayLabels.IsValid("ABCDE") && !TrayLabels.IsValid("A!"), "Reject labels that cannot fit clearly");
var settingsFile = Path.Combine(Path.GetTempPath(), "AudioFromWhatDevice-label-test-" + Guid.NewGuid().ToString("N") + ".json");
try
{
    var labels = new TrayLabels(settingsFile);
    var a = first with { Name = "耳机 (WH-1000XM5)" };
    var b = second with { Name = a.Name, Activity = Activity.Signal };
    var names = labels.Resolve([a, b]);
    Check(names[a.Id] != names[b.Id], "Identically named headsets must have different visible labels");
    Check(labels.Resolve([b, a])[a.Id] == names[a.Id], "Enumeration order cannot change labels");
    var both = new MonitorSnapshot([a, b], null, DateTimeOffset.Now) { DefaultOutputId = b.Id };
    var badge = TrayPresentation.Build(both, false, names);
    Check(badge.Id == b.Id && badge.Text == names[b.Id], "Same-name outputs select the default by full ID");
    Check(badge.Description.Contains("另有 1 台输出"), "Concurrent output is disclosed without extra tray icons");
    var idle = both with { Devices = [a with { Activity = Activity.Muted }, b with { Activity = Activity.NoSignal }] };
    var idleBadge = TrayPresentation.Build(idle, false, names);
    Check(idleBadge.Id == b.Id && idleBadge.Text == badge.Text, "Idle default keeps its name");
    Check(!idleBadge.Description.Contains("正在输出") && idleBadge.Description.Contains("系统默认"),
        "Idle default status cannot imply playback");
    Check(TrayPresentation.Build(both, true, names).Kind == TrayBadgeKind.Warning, "Stale readings show one warning");
    var partial = both with { Devices = [a, b with { Activity = Activity.Unavailable, Error = "meter failed" }] };
    Check(TrayPresentation.Build(partial, false, names).Id == a.Id, "A healthy playing endpoint takes priority over a failed default");
    labels.Save(a.Id, "耳机");
    Check(labels.Resolve([a, b])[a.Id] == "耳机", "Custom label shown immediately");
    var reloaded = new TrayLabels(settingsFile);
    Check(reloaded.Resolve([a, b])[a.Id] == "耳机", "Custom label survives restart");
    reloaded.Save(b.Id, "耳机");
    var duplicate = reloaded.Resolve([a, b]);
    Check(duplicate.Values.Distinct().Count() == 2 && duplicate.Values.All(TrayLabels.IsValid), "Duplicate aliases remain distinguishable and fit");
    reloaded.Save(a.Id, "");
    Check(new TrayLabels(settingsFile).Alias(a.Id) is null, "Restore automatic label persists");
}
finally { if (File.Exists(settingsFile)) File.Delete(settingsFile); }
Check(BluetoothDeviceDetector.IsBluetoothEnumerator("BTHENUM"), "Classic Bluetooth metadata");
Check(BluetoothDeviceDetector.IsBluetoothEnumerator("BTHHFENUM"), "Hands-free Bluetooth metadata");
Check(BluetoothDeviceDetector.IsBluetoothEnumerator("bthledevice"), "LE Bluetooth metadata is case insensitive");
Check(!BluetoothDeviceDetector.IsBluetoothEnumerator("INTELAUDIO") && !BluetoothDeviceDetector.IsBluetoothEnumerator("HDAUDIO"), "Onboard audio is not Bluetooth");
Check(!BluetoothDeviceDetector.IsBluetoothEnumerator("USB") && !BluetoothDeviceDetector.IsBluetoothEnumerator("SWD") && !BluetoothDeviceDetector.IsBluetoothEnumerator(null), "USB and software endpoints are not automatically Bluetooth");
var speaker = first with { Name = "Realtek Speakers", Activity = Activity.NoSignal, Peak = 0 };
var bluetooth = second with { Name = "Renamed headphones", IsBluetooth = true, Activity = Activity.NoSignal, Peak = 0 };
var virtualDevice = speaker with { Id = "virtual-device", Name = "MagicMic Virtual Audio" };
var connectionLabels = new Dictionary<string, string> { [speaker.Id] = "RT", [bluetooth.Id] = "HE", [virtualDevice.Id] = "MM" };
var connected = new MonitorSnapshot([speaker, bluetooth, virtualDevice], null, DateTimeOffset.Now) { DefaultOutputId = bluetooth.Id };
TrayBadge Display(MonitorSnapshot snapshot, string? previous = null) => TrayPresentation.Build(snapshot, false, connectionLabels, previous);

var startup = Display(connected);
Check(startup.Id == bluetooth.Id && startup.Text == "HE" && startup.BackgroundColor == "#4169E1",
    "Three idle endpoints at startup must produce the default Bluetooth badge");
Check(startup.Description.Contains("系统默认") && !startup.Description.Contains("正在输出"),
    "Silent Bluetooth remains named without pretending to play");
Check(Display(connected with { DefaultOutputId = speaker.Id }).Id == speaker.Id,
    "Changing the Windows default changes the single idle badge");
Check(Display(connected with { DefaultOutputId = speaker.Id }).BackgroundColor == "#12704A",
    "Default internal speaker uses green");
Check(Display(connected with { DefaultOutputId = virtualDevice.Id }).Text == "MM",
    "A deliberately selected virtual default must not be silently replaced by a physical device");
foreach (var activity in new[] { Activity.Signal, Activity.Recent, Activity.NoSignal, Activity.Muted })
{
    var snapshot = connected with { Devices = [speaker, bluetooth with { Activity = activity }, virtualDevice] };
    var badge = Display(snapshot);
    Check(badge.Id == bluetooth.Id && badge.Text == "HE" && badge.BackgroundColor == "#4169E1",
        $"Default Bluetooth name and color survive {activity}");
}
var zeroVolume = bluetooth with { Volume = 0, Activity = Activity.Muted };
Check(Display(connected with { Devices = [speaker, zeroVolume, virtualDevice] }).Description.Contains("已静音"),
    "Zero-volume default keeps its name with an accurate mute status");
var routedPlayback = connected with { DefaultOutputId = speaker.Id,
    Devices = [speaker, bluetooth with { Activity = Activity.Signal, Peak = .5f }, virtualDevice] };
Check(Display(routedPlayback).Id == bluetooth.Id, "Real non-default playback outranks an idle system default");
Check(Display(routedPlayback with { Devices = [speaker, bluetooth with { Activity = Activity.Recent }, virtualDevice] }).Id == bluetooth.Id,
    "Short playback gaps retain the active device");
Check(Display(routedPlayback with { Devices = [speaker, bluetooth, virtualDevice] }, bluetooth.Id).Id == speaker.Id,
    "After playback ends, select the current system default");
Check(Display(connected with { Devices = [speaker with { Activity = Activity.Signal }, bluetooth, virtualDevice] }).Id == speaker.Id,
    "Wired playback outranks idle Bluetooth without any name or transport preference");

var concurrent = connected with { Devices = [speaker with { Activity = Activity.Signal }, bluetooth with { Activity = Activity.Signal }, virtualDevice] };
Check(Display(concurrent, speaker.Id).Id == bluetooth.Id, "Concurrent outputs prefer the playing default");
Check(Display(concurrent).Description.Contains("另有 1 台输出"), "Single icon discloses other active outputs in its tooltip");
var nonDefaultConcurrent = concurrent with { DefaultOutputId = virtualDevice.Id };
Check(Display(nonDefaultConcurrent, speaker.Id).Id == speaker.Id,
    "Concurrent non-default outputs retain the displayed device to avoid cycling");
Check(Display(nonDefaultConcurrent, bluetooth.Id).Id == bluetooth.Id, "Either current active device can remain stable");
Check(Display(nonDefaultConcurrent).Id == Display(nonDefaultConcurrent with { Devices = concurrent.Devices.Reverse().ToArray() }).Id,
    "Enumeration order cannot randomly change the selected device");

var unplugged = bluetooth with { IsAvailable = false, Activity = Activity.Unavailable, Error = "disconnected" };
var disconnected = connected with { Devices = [speaker, unplugged, virtualDevice], DefaultOutputId = speaker.Id };
Check(Display(disconnected, bluetooth.Id).Id == speaker.Id, "Unplugging switches to the new available default");
Check(Display(connected, speaker.Id).Id == bluetooth.Id, "Reconnecting as default restores the Bluetooth name");
Check(Display(connected with { DefaultOutputId = null }, bluetooth.Id).Id == bluetooth.Id,
    "During missing default metadata retain a known available device");
Check(Display(connected with { DefaultOutputId = "missing-endpoint" }, "also-missing").Id == speaker.Id,
    "Missing default and previous device fall back to an available named endpoint");

var unreadable = bluetooth with { Activity = Activity.Unavailable, Error = "meter failed" };
var warning = Display(connected with { Devices = [speaker, unreadable, virtualDevice] });
Check(warning.Text == "HE" && warning.Kind == TrayBadgeKind.Warning,
    "Unreadable idle default stays identifiable as a single warning badge");
Check(Display(connected with { Devices = [speaker, bluetooth, virtualDevice with { Activity = Activity.Unavailable, Error = "failed" }] }).Id == bluetooth.Id,
    "An unrelated failed endpoint must not create a second icon or hide the default");
Check(TrayPresentation.Build(connected, true, connectionLabels).Kind == TrayBadgeKind.Warning,
    "Stale default data shows one warning");
Check(Display(connected with { Error = "audio service unavailable" }).Kind == TrayBadgeKind.Warning,
    "Global audio failure shows one warning");
var empty = Display(new([], null, DateTimeOffset.Now));
Check(empty.Text == "—" && empty.Kind == TrayBadgeKind.NoDevices, "No devices produces one neutral status badge");
Check(Display(connected with { Devices = [unplugged] }).Kind == TrayBadgeKind.NoDevices,
    "Disconnected-only snapshots cannot retain a device badge");

Check(BluetoothDeviceDetector.BatteryPercent([81]) == 81 && BluetoothDeviceDetector.BatteryPercent([0]) == 0 &&
    BluetoothDeviceDetector.BatteryPercent([100]) == 100, "Battery byte is a percentage");
Check(BluetoothDeviceDetector.BatteryPercent([101]) is null && BluetoothDeviceDetector.BatteryPercent([255]) is null &&
    BluetoothDeviceDetector.BatteryPercent([]) is null && BluetoothDeviceDetector.BatteryPercent(null) is null &&
    BluetoothDeviceDetector.BatteryPercent([50, 0]) is null, "Missing or malformed battery data shows no level");
var charged = connected with { Devices = [speaker, bluetooth with { Battery = 81 }, virtualDevice] };
var chargedBadge = Display(charged);
Check(chargedBadge.Id == bluetooth.Id && chargedBadge.Text == "HE" && chargedBadge.Battery == 81,
    "Default Bluetooth headset badge keeps its name and carries its battery level");
Check(chargedBadge.Description.StartsWith("电量 81% · "), "Tooltip leads with the level so truncation cannot hide it");
Check(Display(connected).Battery is null && !Display(connected).Description.Contains("电量"),
    "A headset without a reported level shows no gauge and no level");
Check(Display(charged with { DefaultOutputId = speaker.Id }).Battery is null,
    "The gauge belongs to the displayed device, not to another connected headset");
Check(Display(charged with { DefaultOutputId = speaker.Id, Devices = [speaker, bluetooth with { Battery = 5 }, virtualDevice] }).Id == speaker.Id,
    "A low battery never changes which device is shown");
var unreadableCharged = Display(connected with { Devices = [speaker, unreadable with { Battery = 40 }, virtualDevice] });
Check(unreadableCharged.Kind == TrayBadgeKind.Warning && unreadableCharged.Battery == 40,
    "An unreadable meter does not hide a level the headset reported");
Check(TrayPresentation.Build(charged, true, connectionLabels).Battery is null && Display(charged with { Error = "failed" }).Battery is null,
    "Stale and failed status badges show no battery");
Check(TrayPalette.BatteryHex(100) == "#FFFFFF" && TrayPalette.BatteryHex(21) == "#FFFFFF" &&
    TrayPalette.BatteryHex(20) == "#FFC83D" && TrayPalette.BatteryHex(11) == "#FFC83D" &&
    TrayPalette.BatteryHex(10) == "#FF6B6B" && TrayPalette.BatteryHex(0) == "#FF6B6B", "Battery colors change at 20% and 10%");
// Reads this machine's real PnP tree; a machine without Bluetooth simply reports nothing.
Check(BluetoothDeviceDetector.ReadBatteryLevels().Values.All(level => level is >= 0 and <= 100),
    "Live battery levels are percentages");

// What an Android 14 phone prints for `dumpsys media_session` while NetEase plays and YouTube is paused.
var sessionsReport = """
    MEDIA SESSION SERVICE (dumpsys media_session)

    5 sessions listeners.
    Global priority session is null
    User Records:
    Record for full_user=0
      Media button session is com.netease.cloudmusic/MusicSession (userId=0)
      Sessions Stack - have 3 sessions:
        MusicSession com.netease.cloudmusic/MusicSession (userId=0)
          ownerPid=8123, ownerUid=10321, userId=0
          package=com.netease.cloudmusic
          launchIntent=PendingIntent{9a3b1c7: PendingIntentRecord{5d0c2f4 com.netease.cloudmusic startActivity}}
          mediaButtonReceiver=MBR {pi=PendingIntent{e1f: PendingIntentRecord{a2 com.netease.cloudmusic broadcastIntent}}, type=1}
          active=true
          flags=3
          rating type=0
          controllers: 4
          state=PlaybackState {state=PLAYING(3), position=45123, buffered position=0, speed=1.0, updated=98765432, actions=3895, custom actions=[], active item id=-1, error=null}
          audioAttrs=AudioAttributes: usage=USAGE_MEDIA content=CONTENT_TYPE_MUSIC flags=0x800 tags= bundle=null
          volumeType=LOCAL, controlType=ABSOLUTE, max=0, current=0, volumeControlId=null
          metadata: size=9, description=晴天, 周杰伦, 叶惠美
          queueTitle=null, size=0
        YouTube playerlib com.google.android.youtube/YouTube playerlib (userId=0)
          ownerPid=9001, ownerUid=10188, userId=0
          package=com.google.android.youtube
          active=true
          state=PlaybackState {state=PAUSED(2), position=1000, buffered position=0, speed=0.0, updated=5, actions=823, custom actions=[], active item id=-1, error=null}
          metadata: size=5, description=Rock, Paper, Scissors, Some Channel, null
        Stale com.example.old/Stale (userId=0)
          package=com.example.old
          active=false
          state=PlaybackState {state=PLAYING(3), position=0, buffered position=0, speed=1.0, updated=1, actions=0, custom actions=[], active item id=-1, error=null}
          metadata: size=0, description=null
    """;
var parsed = AndroidMedia.ParseSessions(sessionsReport);
Check(parsed.Length == 2 && parsed[0] is { Package: "com.netease.cloudmusic", Playing: true, Title: "晴天", Artist: "周杰伦" },
    "The playing phone session is read with its title and artist");
Check(parsed[1] is { Package: "com.google.android.youtube", Playing: false, Title: "Rock, Paper, Scissors, Some Channel", Artist: null },
    "A paused session is not playing, and commas in a title do not invent an artist");
// Android 11 prints the bare state number and has no description yet.
var olderReport = "    package=com.spotify.music\n      active=true\n      state=PlaybackState {state=3, position=7, buffered position=0, speed=1.0, updated=2, actions=1, custom actions=[], active item id=-1, error=null}\n      metadata: size=0, description=null\n" +
    "    package=org.videolan.vlc\n      active=true\n      state=PlaybackState {state=6, position=0, buffered position=0, speed=1.0, updated=2, actions=1, custom actions=[], active item id=-1, error=null}\n" +
    "    package=com.example.idle\n      active=true\n      state=null\n";
var older = AndroidMedia.ParseSessions(olderReport);
Check(older.Length == 2 && older[0] is { Package: "com.spotify.music", Playing: true, Title: null } && older[1].Playing,
    "Older state format is read, buffering counts as playing, a session without state is skipped");
Check(AndroidMedia.ParseSessions("").Length == 0 && AndroidMedia.ParseSessions("error: closed").Length == 0, "No report means no sessions");

var bluetoothRoute = """
    - STREAM_MUSIC:
       Muted: false
       Muted Internally: false
       Min: 0
       Max: 25
       streamVolume:14
       Current: 2 (speaker): 9, 80 (bt_a2dp): 14, 40000000 (default): 9
       Devices: bt_a2dp(80)
       Volume Group: AUDIO_STREAM_MUSIC
    - STREAM_ALARM:
       Muted: false
       Devices: speaker(2)
    --
      [DeviceInfo: type:0x80 (bt_a2dp) name:OWS Pro addr:XX:XX:XX:XX:5C:1A identity addr: codec: 2000000 group:-1 peer addr: peer identity addr: disabled modes: {}]
      [DeviceInfo: type:0x4 (headset) name:Wired addr: identity addr: codec: 0 group:-1 peer addr: peer identity addr: disabled modes: {}]
    """;
var route = AndroidMedia.ParseRoute(bluetoothRoute);
Check(route.ViaBluetooth == true && route.Names is ["OWS Pro"], "Music routed to Bluetooth names the headset, not other connected outputs");
var speakerRoute = AndroidMedia.ParseRoute("- STREAM_MUSIC:\n   Muted: false\n   Devices: speaker\n- STREAM_ALARM:\n   Devices: bt_a2dp\n  [DeviceInfo: type:0x80 (bt_a2dp) name:OWS Pro addr:00:11 codec: 0]");
Check(speakerRoute.ViaBluetooth == false && speakerRoute.Names.Length == 0, "Music on the phone's own speaker is not Bluetooth playback, in the older format too");
Check(AndroidMedia.ParseRoute("- STREAM_MUSIC:\n   Devices: bt_sco_hs(20)").ViaBluetooth == false, "A call link is not media output");
Check(AndroidMedia.ParseRoute("- STREAM_MUSIC:\n   Devices: speaker(2), ble_headset(20000000)\n [DeviceInfo: type:0x20000000 (ble_headset) name:Buds LE addr:x").Names is ["Buds LE"],
    "LE Audio output counts, also when the sound is duplicated");
Check(AndroidMedia.ParseRoute("").ViaBluetooth is null && AndroidMedia.ParseRoute("/system/bin/sh: grep: not found").ViaBluetooth is null,
    "An unreadable routing report leaves the route unknown rather than guessed");

var adbDevices = AdbClient.ParseDevices("R58M12ABCDE          device product:o1sxxx model:SM_G991B device:o1s transport_id:3\n" +
    "192.168.1.23:5555      unauthorized transport_id:4\nemulator-5554 offline\n\n");
Check(adbDevices.Length == 3 && adbDevices[0] is { Serial: "R58M12ABCDE", State: "device", Model: "SM G991B" } &&
    adbDevices[1] is { Serial: "192.168.1.23:5555", State: "unauthorized", Model: null } && adbDevices[2].State == "offline",
    "ADB device list is read with state and model");
var phoneOutput = sessionsReport + "\r\n" + AndroidMedia.Separator + "\r\n" + bluetoothRoute.Replace("\n", "\r\n");
var phoneSession = AndroidMedia.ToSession(adbDevices[0], phoneOutput)!;
Check(phoneSession is { Key: "adb:R58M12ABCDE", Origin: MediaOrigin.Phone, IsPlaying: true, ViaBluetooth: true, Title: "晴天" } &&
    phoneSession.BluetoothNames is ["OWS Pro"] && phoneSession.Label == "手机 · 网易云音乐 · 晴天 — 周杰伦",
    "One phone poll yields the playing app, the track and the Bluetooth output");
Check(AndroidMedia.ToSession(adbDevices[0], olderReport) is { IsPlaying: true, ViaBluetooth: null, Source: "Spotify" },
    "Without a routing report the phone session is still controllable");
Check(AndroidMedia.ToSession(adbDevices[0], olderReport, nameDevice: true) is { Source: "SM G991B · Spotify" } &&
    AndroidMedia.ToSession(adbDevices[1], olderReport, nameDevice: true) is { Source: "Spotify" },
    "With several phones the model tells them apart, when ADB reports one");
Check(AndroidMedia.ToSession(adbDevices[0], AndroidMedia.Separator + "\n" + bluetoothRoute) is null, "A phone with no media session offers nothing to pause");
Check(AndroidMedia.KeyCommand(true).EndsWith("input keyevent 127") && AndroidMedia.KeyCommand(false).EndsWith("input keyevent 126") &&
    AndroidMedia.KeyCommand(true).Contains("dispatch pause") && AndroidMedia.KeyCommand(false).Contains("dispatch play "),
    "Pause and play are sent as discrete keys, never as a toggle that could start playback");
Check(AndroidMedia.AppName("com.spotify.music") == "Spotify" && AndroidMedia.AppName("app.podcast.cosmos") == "小宇宙", "Known apps show their own name");
Check(AndroidMedia.AppName("com.unknown.player") == "unknown" && AndroidMedia.AppName("com.example.tunes") == "tunes" &&
    AndroidMedia.AppName("io.github.someone.podplayer.android") == "podplayer" && AndroidMedia.AppName("com.android.music") == "com.android.music" &&
    AndroidMedia.AppName("player") == "player", "Unknown apps are named by the telling part of their package, or the package when none is");
// The episode title from the reported menu, which stretched it across the screen.
var episode = phoneSession with { Source = "小宇宙", Title = "Ep170 帕丁森为什么适合007？赵涛为什么好过赞达亚？", Artist = "银河影评" };
Check(episode.ShortLabel() == "手机 · 小宇宙 · Ep170 帕丁森为什么适合007？赵涛为什么好…" && episode.Label.EndsWith("— 银河影评"),
    "A long title is cut to the menu width with an ellipsis, and the full label is kept for the tooltip");
Check(phoneSession.ShortLabel() == phoneSession.Label && MediaControl.Fit("abcdef", 6) == "abcdef" && MediaControl.Fit("abcdefg", 6) == "abcd…" &&
    MediaControl.Fit("晴天晴天", 6) == "晴天…" && MediaControl.Fit("Song · Artist — Album", 9) == "Song…" && MediaControl.Fit("", 4) == "",
    "Text that fits is untouched; cut text counts CJK as double width and never ends in a separator");

var localPlaying = new MediaSession("win:Spotify.exe", MediaOrigin.ThisPc, "Spotify", true);
var localPaused = new MediaSession("win:MSEdge", MediaOrigin.ThisPc, "Edge", false);
MediaSnapshot Media(params MediaSession[] sessions) => new(sessions, new(PhoneLink.Connected, "SM G991B"));
var everything = MediaControl.Primary(Media(localPaused, localPlaying, phoneSession));
Check(everything.Pause && everything.Targets.Select(t => t.Key).SequenceEqual(["adb:R58M12ABCDE", "win:Spotify.exe"]),
    "One click pauses the phone and this PC together, and leaves paused sessions alone");
var phonePaused = phoneSession with { IsPlaying = false };
Check(MediaControl.Primary(Media(localPaused, phonePaused)).Targets.Length == 0,
    "With nothing playing, one click never starts playback the user did not pause from here");
var resume = MediaControl.Primary(Media(localPaused, phonePaused) with { PausedHere = ["adb:R58M12ABCDE"] });
Check(!resume.Pause && resume.Targets is [{ Key: "adb:R58M12ABCDE" }], "Resume brings back exactly what was paused from here");
Check(MediaControl.Primary(Media(localPlaying with { CanPause = false })).Targets.Length == 0, "A session that cannot be paused is not a target");
Check(MediaControl.Primary(MediaSnapshot.Empty).Targets.Length == 0, "No sessions, nothing to do");

// The reported case: the headset is the idle Windows default while the phone plays through it.
var owsPro = bluetooth with { Name = "耳机 (OWS Pro)", Battery = 90 };
var owsLabels = new Dictionary<string, string>(connectionLabels) { [owsPro.Id] = "OP" };
var withPhone = connected with { Devices = [speaker, owsPro, virtualDevice] };
TrayBadge WithMedia(MonitorSnapshot snapshot, MediaSnapshot media, string? previous = null) => TrayPresentation.Build(snapshot, false, owsLabels, previous, media);
var phoneBadge = WithMedia(withPhone, Media(phoneSession));
Check(phoneBadge.Id == owsPro.Id && phoneBadge.PhonePlaying && phoneBadge.Battery == 90 && phoneBadge.Kind == TrayBadgeKind.Bluetooth,
    "Phone playback through the default headset is flagged on its badge");
Check(phoneBadge.Description == "电量 90% · 耳机 (OWS Pro) · 正在播放手机内容 · 系统默认" && !phoneBadge.Description.Contains("未检测到信号"),
    "The headset playing phone audio is no longer described as having no signal");
Check($"{phoneBadge.Text} · {phoneBadge.Description}".Length <= 63, "The phone playback tooltip fits without truncation");
Check(MediaControl.PhoneOutputEndpoint(Media(phoneSession), withPhone.Devices) == owsPro.Id, "The phone's output name identifies the Windows endpoint");
var nonDefaultHeadset = WithMedia(withPhone with { DefaultOutputId = speaker.Id }, Media(phoneSession));
Check(nonDefaultHeadset.Id == owsPro.Id && nonDefaultHeadset.Description == "电量 90% · 耳机 (OWS Pro) · 正在播放手机内容",
    "With no PC output, the headset the phone plays through outranks an idle default speaker and is not called a fallback");
var pcOnSpeaker = withPhone with { DefaultOutputId = speaker.Id, Devices = [speaker with { Activity = Activity.Signal }, owsPro, virtualDevice] };
var pcBadge = WithMedia(pcOnSpeaker, Media(phoneSession));
Check(pcBadge.Id == speaker.Id && pcBadge.PhonePlaying && pcBadge.Description.StartsWith("手机蓝牙播放中 · "),
    "Real PC output keeps the icon, and the tooltip still leads with the phone playback");
var bothOnHeadset = WithMedia(withPhone with { Devices = [speaker, owsPro with { Activity = Activity.Signal }, virtualDevice] }, Media(phoneSession));
Check(bothOnHeadset.Description.StartsWith("手机蓝牙播放中 · 电量 90% · ") && bothOnHeadset.Description.Contains("正在输出"),
    "PC output measured on the headset is reported as such, with the phone noted");
Check(MediaControl.Status(owsPro with { Activity = Activity.Muted }, owsPro.Id) == "正在播放手机内容" &&
    MediaControl.Status(owsPro with { Activity = Activity.Unavailable, Error = "failed" }, owsPro.Id) == "暂不可读" &&
    MediaControl.Status(owsPro, speaker.Id) == owsPro.Status, "Phone playback replaces only an idle, readable status of the matching endpoint");
var pausedBadge = WithMedia(withPhone, Media(phonePaused));
Check(!pausedBadge.PhonePlaying && pausedBadge.Description == "电量 90% · 耳机 (OWS Pro) · 已连接 · 未检测到信号 · 系统默认",
    "A paused phone leaves the badge exactly as before");
Check(TrayPresentation.Build(withPhone, false, owsLabels).Description == pausedBadge.Description && !TrayPresentation.Build(withPhone, false, owsLabels).PhonePlaying,
    "Without media information the badge is unchanged");
var onPhoneSpeaker = phoneSession with { ViaBluetooth = false, BluetoothNames = [] };
Check(!WithMedia(withPhone, Media(onPhoneSpeaker)).PhonePlaying && MediaControl.PhoneOutputEndpoint(Media(onPhoneSpeaker), withPhone.Devices) is null,
    "A phone playing on its own speaker is not attributed to the headset");
Check(MediaControl.Primary(Media(onPhoneSpeaker)).Targets.Length == 1, "A phone playing on its own speaker can still be paused");
var unknownRoute = phoneSession with { ViaBluetooth = null, BluetoothNames = [] };
var unknownBadge = WithMedia(withPhone with { DefaultOutputId = speaker.Id }, Media(unknownRoute));
Check(unknownBadge.Id == speaker.Id && unknownBadge.PhonePlaying && unknownBadge.Description.StartsWith("手机播放中 · "),
    "A phone with an unknown route is flagged without claiming a headset");
var otherHeadset = phoneSession with { BluetoothNames = ["Car Stereo"] };
Check(MediaControl.PhoneOutputEndpoint(Media(otherHeadset), withPhone.Devices) is null && WithMedia(withPhone, Media(otherHeadset)).Description.StartsWith("手机蓝牙播放中 · 电量 90% · 耳机 (OWS Pro) · 已连接"),
    "A phone playing through a different Bluetooth device does not relabel this headset");
var twin = owsPro with { Id = "endpoint-twin" };
Check(MediaControl.PhoneOutputEndpoint(Media(phoneSession), [speaker, owsPro, twin]) is null, "Two headsets of the same name stay unattributed");
Check(MediaControl.PhoneOutputEndpoint(Media(phoneSession), [twin with { ContainerId = "C1" }, owsPro with { ContainerId = "c1" }]) == owsPro.Id,
    "Two endpoints of one physical headset resolve to one of them, deterministically");
Check(MediaControl.PhoneOutputEndpoint(Media(phoneSession), [owsPro with { IsBluetooth = false }]) is null &&
    MediaControl.PhoneOutputEndpoint(Media(phoneSession), [owsPro with { IsAvailable = false }]) is null &&
    MediaControl.PhoneOutputEndpoint(Media(phoneSession with { BluetoothNames = ["OP"] }), [owsPro]) is null,
    "Only a connected Bluetooth endpoint with a distinctive name can match");
Check(TrayPresentation.Build(withPhone, true, owsLabels, null, Media(phoneSession)) is { Kind: TrayBadgeKind.Warning, PhonePlaying: false },
    "Stale audio data shows the warning, not phone playback");

Check(WindowsMediaApps.Name("Spotify.exe") == "Spotify" && WindowsMediaApps.Name("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify") == "SpotifyMusic" &&
    WindowsMediaApps.Name("MSEdge") == "Edge" && WindowsMediaApps.Name("308046B0AF4A39CB") == "Firefox" && WindowsMediaApps.Name("") == "未知应用",
    "Windows session sources get readable names");
Check(WindowsMediaApps.Name("Comet.QS4PLG7L36JTSDVSNQ5M67CPU.UserData.Profile1") == "Comet" && WindowsMediaApps.Name("com.squirrel.slack.slack") == "slack" &&
    WindowsMediaApps.Name("Chrome.UserData.Default") == "Chrome" && WindowsMediaApps.Name("foobar2000") == "foobar2000" &&
    WindowsMediaApps.Name("AnExtremelyLongApplicationIdentifierWithoutDots") == "AnExtremelyLongApplicat…",
    "Browser profile and installer-style IDs are reduced to the app name, and no name runs on");
Check(WindowsMediaApps.Origin("Microsoft.YourPhone_8wekyb3d8bbwe!App") == MediaOrigin.Phone && WindowsMediaApps.Origin("Spotify.exe") == MediaOrigin.ThisPc,
    "Only Phone Link sessions count as phone playback among Windows sessions");

var optionsFile = Path.Combine(Path.GetTempPath(), "AudioFromWhatDevice-settings-test-" + Guid.NewGuid().ToString("N") + ".json");
try
{
    var options = new AppSettings(optionsFile);
    Check(options.AndroidPlayback && options.AndroidAddress is null, "Phone detection is on by default with no address");
    options.Save(true, " 192.168.1.23:5555 ");
    Check(new AppSettings(optionsFile) is { AndroidPlayback: true, AndroidAddress: "192.168.1.23:5555" }, "The phone address survives a restart");
    options.Save(false, "");
    Check(new AppSettings(optionsFile) is { AndroidPlayback: false, AndroidAddress: null }, "Turning phone detection off persists");
    var rejected = false;
    try { options.Save(true, "192.168.1.23:5555; reboot"); } catch (ArgumentException) { rejected = true; }
    Check(rejected && options.AndroidAddress is null, "Text that is not an address is never stored or sent to ADB");
    Check(AppSettings.IsAddress("pixel-7.lan:5555") && !AppSettings.IsAddress("192.168.1.23") && !AppSettings.IsAddress("192.168.1.23:0") &&
        !AppSettings.IsAddress(":5555") && !AppSettings.IsAddress("a b:5555"), "Addresses need a host and a valid port");
    File.WriteAllText(optionsFile, "{ not json");
    Check(new AppSettings(optionsFile).AndroidPlayback, "A damaged settings file falls back to defaults");
}
finally { if (File.Exists(optionsFile)) File.Delete(optionsFile); }
// Talks to this machine's ADB server when one runs; a machine without it simply has no phones.
try { Check(AdbClient.Devices(1500).All(device => device.Serial.Length > 0), "Live ADB device list is well formed"); }
catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException) { Check(true, "No ADB server on this machine"); }

Check(StartupRegistration.Targets("\"C:\\Apps\\Audio.exe\"", @"C:\Apps\Audio.exe"), "Quoted Run command starts this copy");
Check(StartupRegistration.Targets(@" c:\apps\AUDIO.EXE ", @"C:\Apps\Audio.exe"), "Unquoted Run command matches regardless of case");
Check(StartupRegistration.Targets("\"C:\\Apps\\Audio.exe\" --tray", @"C:\Apps\Audio.exe"), "Arguments do not change the started copy");
Check(!StartupRegistration.Targets("\"D:\\Old\\Audio.exe\"", @"C:\Apps\Audio.exe") && !StartupRegistration.Targets(null, @"C:\Apps\Audio.exe"),
    "A moved copy or a missing entry is not this copy");
Check(StartupRegistration.IsApproved(null) && StartupRegistration.IsApproved([2, 0, 0, 0]) && StartupRegistration.IsApproved([6, 0, 0, 0]),
    "Entries not turned off in Task Manager are approved");
Check(!StartupRegistration.IsApproved([3, 0, 0, 0]) && !StartupRegistration.IsApproved([7, 0, 0, 0]),
    "Entries turned off in Task Manager are not approved");
// Exercise the real registry under a throwaway key; the actual Run key is never touched.
var startupKey = @"Software\AudioFromWhatDevice-startup-test-" + Guid.NewGuid().ToString("N");
try
{
    var registration = new StartupRegistration(@"C:\Apps\Audio.exe", startupKey + @"\Run", startupKey + @"\Approved");
    Check(!registration.IsEnabled, "Start on boot stays off until chosen");
    registration.Enable();
    using (var run = Registry.CurrentUser.OpenSubKey(startupKey + @"\Run"))
        Check(registration.IsEnabled && run?.GetValue("AudioFromWhatDevice") as string == "\"C:\\Apps\\Audio.exe\"",
            "Enabling writes a quoted Run command");
    using (var approved = Registry.CurrentUser.CreateSubKey(startupKey + @"\Approved"))
        approved.SetValue("AudioFromWhatDevice", new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
    Check(!registration.IsEnabled, "Turning the entry off in Task Manager unchecks the menu");
    registration.Enable();
    Check(registration.IsEnabled, "Checking it again overrides the Task Manager choice");
    Check(!new StartupRegistration(@"D:\Other\Audio.exe", startupKey + @"\Run", startupKey + @"\Approved").IsEnabled,
        "Another copy of the app does not show as enabled");
    registration.Disable();
    registration.Disable();
    Check(!registration.IsEnabled, "Disabling removes the entry and can be repeated");
}
finally { Registry.CurrentUser.DeleteSubKeyTree(startupKey, throwOnMissingSubKey: false); }
Console.WriteLine($"PASS: {count} activity, identity, single-tray selection, battery, phone-playback, saved-label and start-on-boot checks");