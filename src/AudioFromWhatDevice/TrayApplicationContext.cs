using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;

namespace AudioFromWhatDevice;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private const string ProjectUrl = "https://github.com/Anna-SAP/AudioFromWhatDevice_CODEX";
    private readonly AudioMonitor monitor = new();
    private readonly TrayLabels labels = new();
    private readonly AppSettings settings = new();
    private readonly MediaMonitor media;
    private PhoneWindow? phoneWindow;
    private readonly StartupRegistration? startup = StartupRegistration.ForCurrentProcess();
    private readonly ContextMenuStrip menu = new();
    private readonly TraySlot primary;
    private TaskDialogPage? about;

    private readonly System.Windows.Forms.Timer timer = new() { Interval = 200 };
    private readonly DeviceWindow window;
    private TrayBadge? visibleBadge;
    private System.Windows.Forms.Timer? smokeTimer;
    private bool disposed;

    public TrayApplicationContext()
    {
        media = new MediaMonitor(settings);
        window = new DeviceWindow(labels);
        window.LabelsChanged += (_, _) => UpdateDisplay();
        window.PlaybackToggled += (_, _) => media.Toggle();
        // Middle click is the one-click pause; left and right keep the list and the menu.
        primary = new TraySlot(menu, ShowWindow, media.Toggle);
        menu.Opening += (_, _) => RebuildMenu();
        timer.Tick += (_, _) => UpdateDisplay();
        UpdateDisplay();
        timer.Start();
    }

    private bool IsStale => (DateTimeOffset.Now - monitor.Latest.CapturedAt).TotalSeconds > 5;

    private void UpdateDisplay() => UpdateDisplay(monitor.Latest, media.Latest);

    private void UpdateDisplay(MonitorSnapshot snapshot, MediaSnapshot playback)
    {
        var stale = (DateTimeOffset.Now - snapshot.CapturedAt).TotalSeconds > 5;
        visibleBadge = TrayPresentation.Build(snapshot, stale, labels.Resolve(snapshot.Devices), visibleBadge?.Id, playback);
        // Reuse one shell icon for every device and status; never allocate per-device tray slots.
        primary.Show(visibleBadge, TrayBadgeRenderer.IconSize());
        if (window.Visible) window.UpdateSnapshot(snapshot, stale, playback);
        if (phoneWindow is { Visible: true }) phoneWindow.UpdateStatus(playback);
    }

    private void RebuildMenu()
    {
        while (menu.Items.Count > 0)
        {
            var item = menu.Items[0];
            menu.Items.RemoveAt(0);
            item.Dispose();
        }
        var snapshot = monitor.Latest;
        var names = labels.Resolve(snapshot.Devices);
        var playback = media.Latest;
        var phoneEndpoint = MediaControl.PhoneOutputEndpoint(playback, snapshot.Devices);
        AddPlaybackItems(playback);
        menu.Items.Add(new ToolStripMenuItem("单图标：播放设备优先，空闲显示默认设备") { Enabled = false });
        if (snapshot.Error is not null || IsStale)
            menu.Items.Add(new ToolStripMenuItem(IsStale ? "数据已过期" : snapshot.Error) { Enabled = false });
        foreach (var device in snapshot.Devices.OrderBy(d => d.Name))
        {
            var battery = device.Battery is int level ? $" · 电量 {level}%" : "";
            var status = MediaControl.Status(device, phoneEndpoint);
            var item = new ToolStripMenuItem($"[{names[device.Id]}] {device.Name} · {status}{battery}" + (device.Id == snapshot.DefaultOutputId ? " · 系统默认" : ""))
            {
                Checked = !IsStale && device.IsAvailable && (device.Activity is Activity.Signal or Activity.Recent || status != device.Status),
                ToolTipText = device.Error ?? device.Id
            };
            item.Click += (_, _) => ShowWindow();
            menu.Items.Add(item);
        }
        if (snapshot.Devices.Length == 0 && snapshot.Error is null)
            menu.Items.Add(new ToolStripMenuItem("没有可用的输出端点") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("设置设备简称 / 查看电平…", null, (_, _) => ShowWindow());
        menu.Items.Add($"安卓手机：{playback.Phone.Text}…".Replace("&", "&&"), null, (_, _) => ShowPhoneWindow());
        // Read on every opening: Settings and Task Manager can change it while the app runs.
        var startOnBoot = new ToolStripMenuItem("开机启动") { Checked = startup?.IsEnabled == true, Enabled = startup is not null };
        startOnBoot.Click += (_, _) => SetStartOnBoot(!startOnBoot.Checked);
        menu.Items.Add(startOnBoot);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("关于", null, (_, _) => ShowAbout());
        menu.Items.Add("退出", null, (_, _) => ExitThread());
    }

    // Pause and play lead the menu: they are what the user opens it for while something plays.
    private void AddPlaybackItems(MediaSnapshot playback)
    {
        var action = MediaControl.Primary(playback);
        if (action.Targets.Length > 1)
            menu.Items.Add((action.Pause ? "‖ 全部暂停" : "▶ 继续播放") + $"（{action.Targets.Length} 项）", null, (_, _) => media.Toggle());
        foreach (var session in playback.Sessions.Take(8))
        {
            // "&" would otherwise underline the next character of a track title.
            var item = new ToolStripMenuItem(((session.IsPlaying ? "‖ 暂停 · " : "▶ 播放 · ") + session.ShortLabel()).Replace("&", "&&"))
                { Enabled = session.IsPlaying ? session.CanPause : session.CanPlay, ToolTipText = session.Label };
            item.Click += (_, _) => media.Toggle(session.Key);
            menu.Items.Add(item);
        }
        if (playback.Sessions.Length == 0)
            menu.Items.Add(new ToolStripMenuItem(playback.WindowsError ?? "没有可暂停的播放") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
    }

    private void ShowPhoneWindow()
    {
        phoneWindow ??= new PhoneWindow(settings, media.Refresh);
        phoneWindow.UpdateStatus(media.Latest);
        if (!phoneWindow.Visible)
        {
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            phoneWindow.Location = new Point(Math.Max(area.Left, area.Right - phoneWindow.Width - 12),
                Math.Max(area.Top, area.Bottom - phoneWindow.Height - 12));
            phoneWindow.Show();
        }
        phoneWindow.Activate();
    }

    private void SetStartOnBoot(bool enabled)
    {
        try
        {
            if (enabled) startup?.Enable();
            else startup?.Disable();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        { MessageBox.Show(ex.Message, "开机启动未更改", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private void ShowAbout()
    {
        // Another click brings the open dialog forward instead of stacking a second one.
        if (about?.BoundDialog is { } open) { Native.SetForegroundWindow(open.Handle); return; }
        var version = typeof(TrayApplicationContext).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+') ?? ["开发版本"];
        var build = version is [_, { Length: >= 7 } commit, ..] ? $"提交 {commit[..7]} · " : "";
        about = new TaskDialogPage
        {
            Caption = "关于 AudioFromWhatDevice",
            Heading = $"AudioFromWhatDevice {version[0]}",
            Text = "Windows 11 音频输出设备监测。通知区域只显示一个图标：播放时显示正在输出的设备，" +
                "空闲时显示系统默认输出设备；蓝牙设备为宝蓝色，其他设备为绿色。" +
                "蓝牙设备上报电量时，图标底部的电池显示剩余电量，20% 及以下变为琥珀色，10% 及以下变为红色。\n\n" +
                "耳机同时连着安卓手机时，手机上的播放可经 ADB 识别：图标顶部出现黄色横条，" +
                "右键菜单顶部和中键单击可暂停、继续播放，本机应用的播放也一并控制。\n\n" +
                "左键打开设备列表，右键打开菜单，中键暂停或继续播放。只读取电平和设备信息，不录制音频。",
            Footnote = new TaskDialogFootnote($"{build}{RuntimeInformation.FrameworkDescription} · <a href=\"{ProjectUrl}\">项目主页</a>"),
            Icon = TaskDialogIcon.Information,
            EnableLinks = true,
            AllowCancel = true,
            Buttons = { TaskDialogButton.OK }
        };
        about.LinkClicked += (_, e) => Process.Start(new ProcessStartInfo(e.LinkHref) { UseShellExecute = true });
        try { TaskDialog.ShowDialog(about, TaskDialogStartupLocation.CenterScreen); }
        finally { about = null; }
    }

    private void ShowWindow()
    {
        window.UpdateSnapshot(monitor.Latest, IsStale, media.Latest);
        if (!window.Visible)
        {
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            window.Location = new Point(Math.Max(area.Left, area.Right - window.Width - 12),
                Math.Max(area.Top, area.Bottom - window.Height - 12));
            window.Show();
        }
        window.Activate();
    }

    internal void EnableSmokeTest(string path)
    {
        smokeTimer = new System.Windows.Forms.Timer { Interval = 2500 };
        smokeTimer.Tick += (_, _) =>
        {
            smokeTimer.Stop();
            // Record the exact snapshot used for badges, avoiding races with the monitor thread.
            var snapshot = monitor.Latest;
            var playback = media.Latest;
            UpdateDisplay(snapshot, playback);
            RebuildMenu();
            window.UpdateSnapshot(snapshot, IsStale, playback);
            Program.WriteSnapshot(path, snapshot);
            Program.WriteJson(path + ".media.json", playback);
            File.WriteAllText(path + ".badges.json", JsonSerializer.Serialize(new[] { visibleBadge }));
            TrayBadgeRenderer.WritePreview(path + ".png");
            ExitThread();
        };
        smokeTimer.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            timer.Dispose();
            smokeTimer?.Dispose();
            primary.Dispose();

            menu.Dispose();
            window.Dispose();
            phoneWindow?.Dispose();
            media.Dispose();
            monitor.Dispose();
        }
        base.Dispose(disposing);
    }
}
internal sealed class DeviceWindow : Form
{
    private readonly Label summary = new() { Dock = DockStyle.Top, Height = 42, Padding = new Padding(10) };
    private readonly ListView devices = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
        HideSelection = false, ShowItemToolTips = true
    };
    private readonly TextBox details = new()
    {
        Dock = DockStyle.Bottom, Height = 86, Multiline = true, ReadOnly = true,
        ScrollBars = ScrollBars.Vertical
    };
    private readonly Dictionary<string, ListViewItem> rows = new(StringComparer.Ordinal);
    private MonitorSnapshot snapshot = MonitorSnapshot.Initial;
    private MediaSnapshot playback = MediaSnapshot.Empty;
    private readonly Button playbackButton = new() { AutoSize = true, Enabled = false, Text = "‖ 暂停" };
    private readonly Label playbackText = new() { AutoSize = true, Padding = new Padding(4, 5, 0, 0) };
    public event EventHandler? PlaybackToggled;

    private readonly TrayLabels labels;
    private readonly TextBox aliasInput = new() { Width = 90, MaxLength = 4 };
    private readonly Label aliasHint = new() { AutoSize = true, Padding = new Padding(0, 5, 0, 0) };
    private string? editingId;
    public event EventHandler? LabelsChanged;

    public DeviceWindow(TrayLabels labels)
    {
        this.labels = labels;
        Text = "音频输出监测 · 设备简称";
        ClientSize = new Size(950, 475);
        MinimumSize = new Size(800, 430);
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        Font = new Font("Microsoft YaHei UI", 9);
        devices.Columns.Add("输出设备 / 端点标识", 310);
        devices.Columns.Add("托盘文字", 85);
        devices.Columns.Add("状态", 160);
        devices.Columns.Add("电量", 70);
        devices.Columns.Add("电平 dBFS", 90);
        devices.Columns.Add("系统音量", 85);
        devices.Columns.Add("电平表", 100);
        var note = new Label
        {
            Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(10, 5, 10, 5),
            Text = "只显示一个图标：播放时显示输出设备，空闲时显示默认设备。蓝牙宝蓝色，扬声器绿色；图标底部电池为蓝牙设备电量。\n" +
                "50 ms 采样，600 ms 保持。软件电平表无法确认独占播放或耳机本体是否发声。"
        };
        var aliasBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(10, 4, 0, 0) };
        var save = new Button { Text = "保存简称", AutoSize = true };
        var reset = new Button { Text = "恢复自动", AutoSize = true };
        aliasBar.Controls.Add(new Label { Text = "选中设备简称：", AutoSize = true, Padding = new Padding(0, 5, 0, 0) });
        aliasBar.Controls.Add(aliasInput);
        aliasBar.Controls.Add(save);
        aliasBar.Controls.Add(reset);
        aliasBar.Controls.Add(aliasHint);
        save.Click += (_, _) => SaveAlias(aliasInput.Text);
        reset.Click += (_, _) => SaveAlias("");
        Controls.Add(devices);
        Controls.Add(aliasBar);
        Controls.Add(details);
        Controls.Add(note);
        Controls.Add(summary);
        var playbackBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(10, 6, 0, 0), WrapContents = false };
        playbackBar.Controls.Add(playbackButton);
        playbackBar.Controls.Add(playbackText);
        playbackButton.Click += (_, _) => PlaybackToggled?.Invoke(this, EventArgs.Empty);
        Controls.Add(playbackBar);
        devices.SelectedIndexChanged += (_, _) => UpdateDetails();
        FormClosing += (_, e) =>
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        };
    }

    public void UpdateSnapshot(MonitorSnapshot value, bool stale, MediaSnapshot media)
    {
        snapshot = value;
        playback = media;
        var action = MediaControl.Primary(media);
        var caption = action.Pause ? "‖ 暂停" : "▶ 继续播放";
        var text = action.Targets.Length == 0 ? "没有可暂停的播放" + (media.Phone.State == PhoneLink.Connected ? "" : $" · 安卓手机：{media.Phone.Text}") :
            string.Join("；", action.Targets.Select(session => session.ShortLabel(90)));
        // Assign only on change: the window refreshes five times a second.
        if (playbackButton.Text != caption) playbackButton.Text = caption;
        if (playbackButton.Enabled != action.Targets.Length > 0) playbackButton.Enabled = action.Targets.Length > 0;
        if (playbackText.Text != text) playbackText.Text = text;
        var phoneEndpoint = MediaControl.PhoneOutputEndpoint(media, value.Devices);
        summary.Text = stale ? "数据已过期，正在等待音频服务" : value.Error ??
            $"可用输出端点 {value.Devices.Length} 个 · 检测到信号 {value.Devices.Count(d => d.Activity == Activity.Signal)} 个";
        var names = labels.Resolve(value.Devices);
        var ids = value.Devices.Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
        devices.BeginUpdate();
        try
        {
            foreach (var id in rows.Keys.Where(id => !ids.Contains(id)).ToArray())
            {
                devices.Items.Remove(rows[id]);
                rows.Remove(id);
            }
            foreach (var device in value.Devices.OrderBy(d => d.Name))
            {
                if (!rows.TryGetValue(device.Id, out var row))
                {
                    row = new ListViewItem([device.Label, "", "", "", "", "", ""]) { Tag = device.Id };
                    rows.Add(device.Id, row);
                    devices.Items.Add(row);
                }
                row.Text = (device.Id == value.DefaultOutputId ? "默认 · " : "") + device.Label;
                row.SubItems[1].Text = names[device.Id];
                var status = MediaControl.Status(device, phoneEndpoint);
                row.SubItems[2].Text = stale ? "数据已过期" : status;
                row.SubItems[3].Text = device.Battery is int battery ? $"{battery}%" : device.IsBluetooth ? "未上报" : "—";
                row.SubItems[4].Text = device.Error is not null ? "—" : device.Peak > 0
                    ? $"{20 * Math.Log10(device.Peak):F1}" : "−∞";
                row.SubItems[5].Text = device.Error is null ? $"{device.Volume:P0}" : "—";
                row.SubItems[6].Text = device.HardwareMeter ? "硬件" : "软件";
                row.ForeColor = stale || device.Error is not null ? Color.DarkOrange :
                    device.Activity is Activity.Signal or Activity.Recent || status != device.Status ? (device.IsBluetooth ? Color.RoyalBlue : Color.SeaGreen) : SystemColors.GrayText;
                row.ToolTipText = device.Error ?? device.Id;
            }
        }
        finally { devices.EndUpdate(); }
        if (devices.SelectedItems.Count == 0 && devices.Items.Count > 0) devices.Items[0].Selected = true;
        UpdateDetails();
    }

    private void SaveAlias(string value)
    {
        if (editingId is null) return;
        try
        {
            labels.Save(editingId, value);
            aliasInput.Text = labels.Alias(editingId) ?? "";
            UpdateSnapshot(snapshot, (DateTimeOffset.Now - snapshot.CapturedAt).TotalSeconds > 5, playback);
            LabelsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { MessageBox.Show(this, ex.Message, "简称未保存", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private void UpdateDetails()
    {
        var id = devices.SelectedItems.Count > 0 ? devices.SelectedItems[0].Tag as string : null;
        var device = snapshot.Devices.FirstOrDefault(d => d.Id == id);
        if (id != editingId)
        {
            editingId = id;
            aliasInput.Text = id is null ? "" : labels.Alias(id) ?? "";
        }
        aliasInput.Enabled = device is not null;
        aliasHint.Text = device is null ? "先选择设备" : "1–2 个汉字或 1–4 个字母/数字；越短越清晰";
        var text = device is null ? "选择设备可查看完整标识。关闭此窗口后继续驻留托盘。" :
            $"{device.Name}\r\nEndpoint ID: {device.Id}\r\nContainer ID: {device.ContainerId ?? "驱动未提供"}" +
            (device.Error is null ? "" : $"\r\n{device.Error}");
        if (labels.LoadError is not null) text += "\r\n" + labels.LoadError;
        if (details.Text != text) details.Text = text;
    }
}

// Where the user turns phone detection on and tells the app how to reach the phone.
internal sealed class PhoneWindow : Form
{
    private readonly AppSettings settings;
    private readonly Action changed;
    private readonly CheckBox enabled = new() { AutoSize = true, Text = "检测并控制安卓手机上的播放（通过 ADB）" };
    private readonly TextBox address = new() { Width = 190, MaxLength = 80, PlaceholderText = "例如 192.168.1.23:5555" };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new Size(560, 0), Padding = new Padding(0, 8, 0, 8) };

    public PhoneWindow(AppSettings settings, Action changed)
    {
        this.settings = settings;
        this.changed = changed;
        Text = "音频输出监测 · 安卓手机播放";
        ClientSize = new Size(600, 430);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        Font = new Font("Microsoft YaHei UI", 9);
        enabled.Checked = settings.AndroidPlayback;
        address.Text = settings.AndroidAddress ?? "";
        var save = new Button { Text = "保存并连接", AutoSize = true };
        save.Click += (_, _) => Save();
        var addressBar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 6, 0, 0), WrapContents = false };
        addressBar.Controls.Add(new Label { Text = "手机的无线 ADB 地址（可选）：", AutoSize = true, Padding = new Padding(0, 5, 0, 0) });
        addressBar.Controls.Add(address);
        addressBar.Controls.Add(save);
        var help = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, TabStop = false,
            Text = "手机直接把声音发给耳机，电脑看不到这条蓝牙链路，蓝牙也不允许电脑去暂停它。" +
                "所以程序通过 ADB 向手机询问正在播放什么、声音送往哪里，并把暂停/播放键发给手机。无需在手机上安装应用。\r\n\r\n" +
                "1. 电脑：下载 Android SDK Platform-Tools，把 adb.exe 所在文件夹加入 PATH，或把 platform-tools 文件夹放到本程序旁边。\r\n" +
                "2. 手机：设置 › 关于手机，连点“版本号”打开开发者选项，再打开“USB 调试”。\r\n" +
                "3. 用数据线连接电脑，在手机弹出的对话框中勾选“始终允许”并确定。上方显示“已连接”即可使用。\r\n" +
                "4. 不想一直插线：连着线时在电脑上执行 adb tcpip 5555，然后在上方填写“手机IP:5555”并保存，" +
                "之后手机与电脑在同一 Wi-Fi 下会自动重连。手机重启后需要重新执行这一步。" +
                "Android 11 及以上也可改用“无线调试”配对（adb pair），配对后 ADB 会自动发现手机。\r\n\r\n" +
                "程序只读取媒体会话和音频路由两项系统报告，只发送暂停和播放两个按键，不读取其他内容。"
        };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle());
        layout.RowStyles.Add(new RowStyle());
        layout.RowStyles.Add(new RowStyle());
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(enabled, 0, 0);
        layout.Controls.Add(addressBar, 0, 1);
        layout.Controls.Add(status, 0, 2);
        layout.Controls.Add(help, 0, 3);
        Controls.Add(layout);
        AcceptButton = save;
        FormClosing += (_, e) =>
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        };
    }

    private void Save()
    {
        try
        {
            settings.Save(enabled.Checked, address.Text);
            address.Text = settings.AndroidAddress ?? "";
            changed();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { MessageBox.Show(this, ex.Message, "设置未保存", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    public void UpdateStatus(MediaSnapshot media)
    {
        var phone = media.Sessions.FirstOrDefault(session => session.Key.StartsWith("adb:", StringComparison.Ordinal));
        var route = phone?.ViaBluetooth switch
        {
            true => " · 声音经蓝牙输出" + (phone.BluetoothNames.Length > 0 ? "到 " + string.Join("、", phone.BluetoothNames) : ""),
            false => " · 声音不经蓝牙输出",
            _ => ""
        };
        var text = "状态：" + media.Phone.Text + (phone is null ? "" :
            $"\r\n{(phone.IsPlaying ? "正在播放" : "已暂停")}：{phone.Label}{route}");
        if (status.Text != text) status.Text = text;
    }
}
