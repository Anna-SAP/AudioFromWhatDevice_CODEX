# AudioFromWhatDevice

## v0.8：识别手机上的播放，并在托盘暂停/继续

蓝牙耳机同时连着这台电脑和一部安卓手机时，手机上的播放现在能被识别，并可在托盘上暂停和继续：

- **识别**：手机正在播放、且声音送往这副耳机时，悬浮提示由“已连接 · 未检测到信号”改为“正在播放手机内容”，例如 `OP · 电量 90% · 耳机 (OWS Pro) · 正在播放手机内容 · 系统默认`；图标顶部出现一条黄色横条。电脑没有输出时，即使这副耳机不是系统默认设备，图标也会显示它。
- **暂停/继续**：右键菜单最上方列出每一个播放来源（手机、本机各应用），点击即暂停或继续；**中键单击托盘图标**一步暂停所有正在播放的内容，再点一次恢复刚才暂停的那些；设备列表窗口顶部有同样的按钮。无论声音来自手机还是这台电脑，都能在托盘上立即让耳机安静下来。
- 中键只会恢复它自己暂停的内容，不会启动你没有在这里暂停过的播放；暂停和播放作为两个独立的按键发送，不使用可能误触发播放的“播放/暂停”切换键。

### 为什么需要 ADB

手机把声音直接发给耳机，这条蓝牙链路不经过电脑，电脑的音频电平里看不到它；蓝牙协议也不允许电脑通过耳机去暂停另一台设备。按微软的说明，Phone Link 的手机播放控制只在它自己的窗口里，键盘媒体键也不会转发给它，即没有接入 Windows 的媒体会话（若今后接入，程序会把它的会话归为“手机”）。因此程序通过 Android 调试桥（ADB）直接询问手机：正在播放什么（`dumpsys media_session`）、音乐流送往哪个输出设备及其名称（`dumpsys audio`），并发送暂停/播放键（`cmd media_session dispatch`，旧系统回退到 `input keyevent`）。手机上不需要安装任何应用。

本机应用的播放通过 Windows 媒体会话（`GlobalSystemMediaTransportControlsSessionManager`，即键盘媒体键和快速设置播放器背后的接口）读取和控制。

### 设置步骤

1. 电脑：下载 [Android SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools)，把 `adb.exe` 所在文件夹加入 PATH，或把 `platform-tools` 文件夹放在本程序旁边。
2. 手机：设置 › 关于手机，连点“版本号”打开开发者选项，再打开“USB 调试”。
3. 用数据线连接电脑，在手机弹出的对话框中勾选“始终允许”并确定。右键菜单中的“安卓手机：已连接 …”表示可以使用。
4. 不想一直插线：连着线时执行 `adb tcpip 5555`，然后在右键菜单“安卓手机…”窗口中填写 `手机IP:5555` 并保存，之后同一 Wi-Fi 下程序会自动重连（手机重启后需重做这一步）。Android 11 及以上也可改用“无线调试”配对（`adb pair`）。

程序找到 `adb.exe` 且 ADB 服务未运行时，会执行一次 `adb start-server`；该服务与平时使用 adb 命令时一样常驻后台。可在“安卓手机…”窗口取消勾选以关闭手机检测。设置保存在 `%LOCALAPPDATA%\AudioFromWhatDevice\settings.json`，其中的 `AdbPath` 可指定 `adb.exe` 的完整路径。

### 判定方式与边界

- 手机每 3 秒查询一次；暂停/继续后界面立即更新，约 1 秒后再向手机确认。
- “正在播放手机内容”要求三项同时成立：手机有正在播放的媒体会话、手机的音乐流送往蓝牙输出、该输出的名称与这台电脑上某个蓝牙端点的名称吻合（如手机上的“OWS Pro”与 Windows 的“耳机 (OWS Pro)”）。名称不吻合或手机未报告名称时，只在悬浮提示开头注明“手机蓝牙播放中”或“手机播放中”，不会把播放归到这副耳机上。手机用自带扬声器外放时不作标记，但仍可在菜单中暂停。
- 电脑自身有输出时，图标仍优先显示电脑实际输出的设备，悬浮提示开头注明手机也在播放。
- 暂停键由手机交给当前的媒体会话处理；个别不响应媒体键的应用无法由此暂停。
- 本机应用只有接入了 Windows 媒体会话的才会出现在列表中（浏览器、Spotify、媒体播放器等）；游戏等没有媒体会话的声音无法由此暂停。

2026-12-10 验证：0.8.0 已在 Windows 11 实机上测试通过（Samsung SM F7410 手机经 ADB 连接，OWS Pro 耳机）：右键菜单列出了手机上的播客以及本机的 QQ 音乐和浏览器会话，识别与暂停/继续均正常。CI 在 Windows 上运行全部 134 项检查通过并发布了单文件 EXE（约 135 MiB，比 0.7 增加的部分是 Windows SDK 投影）。此外，ADB 链路用真实的 ADB 服务（platform-tools 37.0.3）加一个模拟手机端到端验证过：自动启动服务、按地址连接、读取播放与蓝牙输出名称、暂停、继续；`dumpsys` 的输出格式对照 AOSP 源码（Android 11 与主线）核对。如状态与实际不符，`--probe` 生成的 `.media.json` 可用于排查。

### 0.8.1：菜单显示修正

实机测试中发现的三处显示问题，不涉及功能：

- 手机应用不在内置名单里时不再显示完整包名，而是取包名中最有辨识度的一段（`com.example.tunes` 显示为 `tunes`）；名单补充了小宇宙、蜻蜓FM、得到、微信读书等常见应用。ADB 读不到应用的显示名称，所以名单之外的应用只能这样命名。只连接一部手机时，菜单行不再重复手机型号。
- 本机来源名不再显示浏览器配置文件之类的内部标识：`Comet.QS4PLG7L36JTSDVSNQ5M67CPU.UserData.Profile1` 显示为 `Comet`。
- 每个播放来源的菜单行限制在约 30 个汉字宽，超出部分以“…”结尾，鼠标悬停可看完整标题；暂停符号改用所有界面字体都有的“‖”。

本次修正的 139 项检查中与平台无关的 132 项已在 Linux 上通过，应用以 Windows 为目标编译无警告；显示效果尚未在实机上确认。发布版本为 0.8.1。

## v0.7：托盘图标直接显示蓝牙耳机电量

托盘图标显示的是蓝牙耳机时（正在输出，或空闲时为系统默认设备），图标底部会出现一节电池，填充长度即剩余电量；简称保持原有字号。电池右端的正极凸头用来与音量/电平条区分。电量 20% 及以下时电池变为琥珀色，10% 及以下变为红色。悬浮提示以“电量 79%”开头，避免被系统截断；右键菜单和设备列表新增的“电量”列显示具体数值。

电量与 Windows“设置 › 蓝牙和其他设备”中显示的是同一份数据：耳机通过免提协议（HFP）或低功耗蓝牙电池服务上报，Windows 将其记录在设备节点的电池属性 `{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2` 上。程序按音频端点的 Container ID 找到同一台物理设备，随每 3 秒的设备重扫刷新，无需管理员权限，也不与耳机直接通信。耳机未上报电量（Windows 设置中也不显示）时不绘制电池，设备列表显示“未上报”；有线和内置设备不显示电池。

2026-10-12 验证：87 项检查通过；本机 Sony WF-1000XM5 实时读出 79%，与 PnP 属性一致；托盘徽标为宝蓝色 XM5 加电池，悬浮提示为“XM5 · 电量 79% · Headphones (WF-1000XM5) · 正在输出 · 系统默认”。本机 205 个设备节点下，读取一次电量约 3.7 ms。发布版本为 0.7.0。

## v0.6：右键菜单新增开机启动与关于

右键菜单新增可勾选的“开机启动”，按当前用户注册，与“设置 › 应用 › 启动”及任务管理器中的启用状态保持一致；“关于”显示版本、构建提交和项目主页。

## v0.5：仅一个托盘图标，明确当前输出设备

通知区域始终只有一个图标。播放时显示实际输出设备的简称；没有音频、暂停或静音时显示 Windows 当前默认输出设备的简称，不会变成无名称的灰色横线。蓝牙使用宝蓝色背景（#4169E1），内置扬声器使用绿色背景（#12704A）。其他已连接设备可在设备列表中查看，不再各自创建托盘图标。

如果多台设备同时输出，优先显示正在输出的系统默认设备；默认设备未参与输出时，保持当前仍有输出的设备，避免图标来回轮换。悬浮提示注明其他输出数量，菜单和列表显示所有设备的实际状态。默认设备不可用时选择仍可用的设备；仅没有可用设备时显示灰色横线。读取异常使用橙色提示。

可在设备列表中选中设备，保存 1–2 个汉字或 1–4 个字母/数字作为简称，如“耳机”“音箱”。越短越清楚；设置按完整 Endpoint ID 保存到 `%LOCALAPPDATA%\AudioFromWhatDevice\tray-labels.json`。同名设备或重复简称会自动追加编号区分，完整名称仍可在悬浮提示和设备列表查看。

已针对 16/24/32 像素检查文字绘制，图标会按任务栏 DPI 选择尺寸，显示内容不变时复用现有图标。Windows 仍决定图标是否放进折叠区，用户可在任务栏设置中将它设为始终显示。

2026-09-26 验证：64 项检查通过，覆盖三设备启动、默认设备切换、非默认设备实际播放、静默、静音、零音量、断开重连、同时输出、同名设备与简称保存。真实单文件 EXE 在无音频和正在播放时均只显示一个绿色 RT 图标，对应系统默认的 Realtek 扬声器；MagicMic 未增加托盘图标。自包含运行时和退出验证通过。发布版本为 0.5.0。

**可直接运行：双击项目根目录的 AudioFromWhatDevice.exe。** Windows 11 x64 单文件版（约 135 MiB），包含 .NET 运行时，无需安装 SDK 或 .NET。启动后在系统托盘中显示；左键查看设备，右键菜单可暂停/继续播放、设置开机启动、查看关于或退出，中键暂停或继续播放。

2026-09-26：已使用 .NET SDK 10.0.401 正式发布并通过独立 EXE 启动、真实音频读取、托盘退出及内嵌运行时验证。

Windows 11 音频输出设备监测示例。启动后驻留系统托盘；左键打开实时设备列表，右键查看设备、设置开机启动、查看关于和退出。关闭列表窗口后仍继续监测。

## 技术栈建议

**C# + .NET 10 LTS + WinForms NotifyIcon + Windows Core Audio API。**

| 方案 | 对本项目的适用性 |
| --- | --- |
| C# / .NET / WinForms | 首选。托盘与消息循环是框架内置能力；COM 互操作方便；容易发布 Windows EXE。 |
| C# / WPF | 若后续增加复杂设置页、图表、主题，可使用 WPF 做主界面，托盘部分仍可复用 NotifyIcon。 |
| Python / pycaw / pystray | 适合快速验证；最终分发还需处理 Python、COM、GUI 事件循环和打包依赖。 |
| C++ / Win32 | 能直接调用相同音频 API、精细控制资源；开发和维护成本更高。 |

.NET 10 是当前受支持的 LTS，支持期至 2028 年 11 月。参见 [Microsoft .NET 支持策略](https://dotnet.microsoft.com/en-us/platform/support/policy)。本项目直接声明所需 Core Audio COM 接口，没有第三方 NuGet 包；Windows 媒体会话使用 .NET SDK 自带的 Windows SDK 投影（目标框架 `net10.0-windows10.0.19041.0`）。也可以用 NAudio 封装这些接口，但应固定版本并核对对应版本 API。

## 检测原理

```text
IMMDeviceEnumerator.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE)
    └─ 逐个可用输出端点
         ├─ IMMDevice.GetId：唯一身份
         ├─ IPropertyStore：显示名称、Container ID
         ├─ IAudioMeterInformation.GetPeakValue：当前采样电平
         └─ IAudioEndpointVolume：系统静音、主音量
                    ↓
          独立线程 50 ms 采样 → 600 ms 显示保持
                    ↓
          托盘图标 / 悬浮提示 / 设备列表 200 ms 刷新
```

`DEVICE_STATE_ACTIVE` 表示设备可用，并不表示正在播放。默认输出设备也不能作为播放依据：应用可以被路由到另一个输出端点。程序对每个端点单独监测。TrayPresentation.Build 返回唯一的 TrayBadge，界面只创建一个 NotifyIcon。优先从正在输出（含短暂保持）的端点中选择；没有音频时依据 DefaultOutputId 显示默认设备。默认设备 ID 通过 GetDefaultAudioEndpoint(eRender, eMultimedia) 获取，默认设备通知和定期重扫都会刷新。仅配对但未连接、已断开或已禁用的设备不计入可用列表。

判定阈值为 `0.0001`（约 −80 dBFS，设备主音量调节前）。最新采样超过阈值且端点未静音、音量大于零时显示“正在输出”；之后最多 600 ms 显示“刚有输出（保持）”，与即时信号区分；静音立即清除保持状态。未检测到信号不代表设备一定空闲。

设备通知通过 `IMMNotificationClient` 接收，回调只设置刷新标志，不执行 COM 查询或阻塞操作。查询、释放、重建设备对象均在独立 MTA 线程执行；每 3 秒额外重新枚举，作为遗漏通知和暂时读取异常的恢复手段。音频服务错误会显示异常并重试。

蓝牙电量不在音频端点上，而在同一设备的另一个服务节点上（经典蓝牙耳机为免提服务 `BTHENUM\{0000111E-…}`，低功耗蓝牙设备为 `BTHLE\DEV_…`），它也不是端点的上级节点。因此每次重扫时列出当前存在的 `BTH*` 设备节点，读取电池属性和 Container ID，再按蓝牙端点的 Container ID 匹配；同一设备有多个节点上报时取最低值。电量变化不会触发端点通知，依靠这一定期重扫更新。只有存在蓝牙输出端点时才执行这项读取。

## 多蓝牙设备如何区分

- **内部以完整 Endpoint ID 为键**，不以蓝牙名称为键；两台同名耳机不会合并。ID 按不透明字符串使用，不解析其中的内容。
- 显示 Windows 提供的完整名称及 Endpoint ID 的 8 位 SHA-256 前缀，帮助区分同名条目。短码只用于显示；选择条目可查看、复制完整 ID。
- 展示 `PKEY_Device_ContainerId`，为后续关联同一物理设备的多个端点提供信息，但本示例不自动合并端点。部分设备返回系统共享容器或不提供有效值，不能仅凭 Container ID 无条件合并。
- Windows 11 的经典蓝牙音频通常为 A2DP/HFP 提供统一输出端点，系统会根据麦克风使用和通信流切换模式。不能靠设备名中的 `Stereo` / `Hands-Free` 猜测播放状态或蓝牙模式。
- 图标颜色依据 `PKEY_Device_EnumeratorName` 的蓝牙总线枚举器属性判定（BTHENUM、BTHHFENUM、BTHLE 等）。若端点提供 PnP Instance ID，也会检查设备及其父节点。不会根据可改名的设备名称、耳机形态或默认输出设置猜测。
- USB、HDMI、声卡、虚拟设备也使用相同监测机制，非蓝牙输出沿用绿色。Windows 暴露的端点才是可观测单位。

官方说明：[Bluetooth Classic Audio](https://learn.microsoft.com/en-us/windows-hardware/drivers/bluetooth/bluetooth-classic-audio)、[Endpoint ID](https://learn.microsoft.com/en-us/windows/win32/api/mmdeviceapi/nf-mmdeviceapi-immdevice-getid)、[Container ID](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/devpkey-device-containerid)。

## 核心代码位置

| 文件 | 内容 |
| --- | --- |
| `src/AudioFromWhatDevice/Program.cs` | STA 入口、单实例、Application.Run、诊断参数 |
| `src/AudioFromWhatDevice/TrayApplicationContext.cs` | 唯一文字图标、右键菜单（暂停/继续、开机启动、关于）、设备窗口与简称设置、安卓手机设置窗口 |
| `src/AudioFromWhatDevice/StartupRegistration.cs` | 开机启动：当前用户 Run 注册表项，识别任务管理器中的禁用状态 |
| `src/AudioFromWhatDevice/TrayBadgeRenderer.cs` | DPI 感知的文字图标、底部电量电池与顶部手机播放横条绘制、图标资源复用与释放 |
| `src/AudioFromWhatDevice/TrayLabels.cs` | 自动简称、同名冲突消解、按设备 ID 保存设置、托盘显示状态 |
| `src/AudioFromWhatDevice/AudioMonitor.cs` | MTA 采样、端点枚举、电平/静音读取、通知注册和恢复 |
| `src/AudioFromWhatDevice/BluetoothDeviceDetector.cs` | 蓝牙枚举器识别、PnP 父节点查询、按 Container ID 读取电量 |
| `src/AudioFromWhatDevice/CoreAudioInterop.cs` | 所需原生 COM 接口、GUID、PROPVARIANT 生命周期 |
| `src/AudioFromWhatDevice/ActivityState.cs` | 阈值、保持、静音状态、按端点区分的快照 |
| `src/AudioFromWhatDevice/MediaPlayback.cs` | 播放来源模型、一键暂停/继续的规则、手机输出与端点的匹配、用户设置 |
| `src/AudioFromWhatDevice/AndroidDebugBridge.cs` | ADB 服务的套接字协议、`dumpsys` 报告解析、手机轮询与按键发送 |
| `src/AudioFromWhatDevice/WindowsMediaSessions.cs` | 本机应用的 Windows 媒体会话读取与暂停/播放 |
| `src/AudioFromWhatDevice/MediaMonitor.cs` | 播放监测线程：合并手机与本机会话，执行暂停/继续 |

音频采样的核心调用位于 `AudioMonitor.Endpoint.Sample`：

```csharp
Native.Check(meter!.GetPeakValue(out var peak));
Native.Check(volume!.GetMute(out var muted));
Native.Check(volume.GetMasterVolumeLevelScalar(out var level));
return new(Id, name, containerId, peak, level, muted, hardwareMeter,
    State.Update(peak, muted, level, now), null);
```

托盘常驻通过没有主窗体的 `ApplicationContext` 实现：

```csharp
tray = new NotifyIcon
{
    Icon = TrayBadgeRenderer.Create("RT", TrayBadgeKind.NonBluetooth, 16),
    Text = "音频输出监测 · 正在连接",
    Visible = true,
    ContextMenuStrip = menu
};
// 入口：using var context = new TrayApplicationContext();
//       Application.Run(context);
```

## 构建与运行

要求：Windows 11 x64，安装 [.NET 10 SDK x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)。仅安装 Desktop Runtime 不足以执行 `dotnet build/publish`。

在项目根目录执行：

```powershell
dotnet --list-sdks
dotnet run --project .\src\AudioFromWhatDevice\AudioFromWhatDevice.csproj
```

运行后可以在任务栏隐藏图标区域找到托盘图标。可在 Windows 任务栏设置中让它始终显示。

构建脚本先运行 139 项测试，再发布包含 .NET 运行时的单文件 EXE：

```powershell
.\build.ps1
.\artifacts\publish\win-x64\AudioFromWhatDevice.exe
```

也可直接发布：

```powershell
dotnet publish .\src\AudioFromWhatDevice\AudioFromWhatDevice.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:PublishTrimmed=false -p:DebugType=None `
  -o .\artifacts\publish\win-x64
```

目标电脑无需单独安装 .NET。首轮发布可能需要联网获取运行时包。为了减少文件体积，可执行 `./build.ps1 -FrameworkDependent`，此时目标电脑需要 .NET 10 Desktop Runtime。不要启用裁剪或 NativeAOT；本示例使用传统 COM 互操作和 WinForms。

程序以普通用户权限运行。无需管理员、无需录音权限，不录制音频，也不修改设备路由、音量或静音。唯一会改变播放状态的操作是用户点击的暂停/继续：对本机应用通过 Windows 媒体会话，对手机通过 ADB 发送暂停/播放键。

右键菜单勾选“开机启动”后，登录 Windows 时自动运行：程序在 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 写入 `AudioFromWhatDevice`，指向当前 EXE，无需管理员权限，可在“设置 › 应用 › 启动”或任务管理器中查看。在那里关闭后菜单同步显示未勾选，在菜单中重新勾选即恢复。移动或更换 EXE 后需重新勾选；取消勾选即删除该项。

## 准确性边界

1. **检测的是 Windows 端点中的信号，不是耳机振膜的物理发声。** 蓝牙设备本体静音、设备故障等无法仅由电脑端点电平证明。另一台手机送往耳机的音频同样不在端点电平里，需按 v0.8 的说明经 ADB 向手机查询；未连接 ADB 的手机、iPhone 以及其他电脑上的播放仍无法识别。
2. 电平是端点音量衰减前的信号，因此同时检查端点静音和音量；驱动自身处理、每声道硬件控制等仍有差异。
3. **独占模式存在限制。** 有硬件电平表时 Core Audio 可在共享/独占模式读取；只有软件电平表时独占播放会返回零。界面显示硬件/软件支持，“未检测到信号”不等于“没有播放”。ASIO 等绕过 Windows 音频引擎的路径不属于本示例保证覆盖范围。
4. 电平值反映上一设备周期，50 ms 轮询不保证捕捉每个极短提示音；600 ms 保持只能防止已捕获信号闪烁，不能补回漏采样。如要分析所有共享模式音频帧，可扩展为逐端点 WASAPI loopback 捕获并计算能量，但会增加采集成本，仍无法绕开所有独占/硬件限制。
5. 本示例不把 `AudioSessionStateActive` 当作发声证据；一个启动但传输静音样本的会话也可能处于 Active。
6. **电量由耳机自行上报。** 程序显示的是 Windows 当前记录的值，与 Windows 设置一致；精度、更新频率以及真无线耳机报告哪一侧或哪个汇总值，取决于耳机型号和所用协议。程序最多每 3 秒读取一次。耳机不支持上报或 Windows 尚未收到上报时不显示电池，不会估算电量。

依据：[IAudioMeterInformation](https://learn.microsoft.com/en-us/windows/win32/api/endpointvolume/nn-endpointvolume-iaudiometerinformation)、[GetPeakValue](https://learn.microsoft.com/en-us/windows/win32/api/endpointvolume/nf-endpointvolume-iaudiometerinformation-getpeakvalue)、[通知回调约束](https://learn.microsoft.com/en-us/windows/win32/api/mmdeviceapi/nn-mmdeviceapi-immnotificationclient)。

## 验证记录与验收

本机验证（2026-09-25）：

- 使用本机 PowerShell 7.6 自带 Roslyn 和 .NET 10 Desktop Runtime 成功编译所有 C# 源码。
- 11 项状态/标识检查通过，覆盖静音、零音量、阈值、保持期边界、同名不同 ID。
- 实际 Core Audio 枚举/属性/电平/静音 API 成功，读取到 Realtek 与 MagicMic 两个输出端点。
- 托盘程序启动、菜单生成、设备列表更新、自动退出通过；修复了退出期间重复释放资源的问题。
- 当前无可用蓝牙输出端点，尚未实测多蓝牙同时播放、蓝牙热插拔、独占播放、音频服务重启或 UI 各 DPI 下的视觉布局。
- 2026-09-26 已补齐项目内 SDK，并通过 MSBuild、自包含单文件 EXE 发布及隔离目录运行验证；本机实时识别到 Realtek 正在输出。验证脚本：scripts/verify-published.ps1。

本机编译产物在 `artifacts/local-validation`，已安装 .NET 10 Desktop Runtime 时可运行：

```powershell
dotnet .\artifacts\local-validation\AudioFromWhatDevice.dll
```

可复现的 SDK 缺失环境验证脚本为 `scripts/verify-with-local-compiler.ps1`；它依赖本机 Roslyn 和指定版本运行时，仅作为源码/API 验证手段。正式构建请使用上面的 SDK 步骤。

进一步实机验收：连接蓝牙设备 A/B，在 Windows 音量混合器中将两个持续播放的应用分别路由到 A/B；确认两者都显示输出。暂停一个、静音另一个，再断开和重连，分别核对保持到期、立即静音、端点移除与恢复。另用同名耳机确认完整 ID 不同；确认通知区域始终只有一个图标；播放优先，暂停/静音后显示默认设备。切换系统默认设备时，空闲图标相应切换名称和蓝色/绿色；断开后回退到可用设备。连接会上报电量的蓝牙耳机，确认图标底部出现电池，悬浮提示中的百分比与 Windows 设置一致；切换到扬声器后电池消失。

可用 scripts/verify-published.ps1 -RequireIdleSelection 验证无播放时只有一个默认设备文字图标；验证结果保存默认设备 ID、被选设备、图标数量、名称、颜色及 EXE 哈希。

只读诊断参数：

```powershell
# 约 1.8 秒后输出所有端点的单次快照并退出；播放来源与手机连接状态写入 probe.json.media.json
AudioFromWhatDevice.exe --probe .\probe.json
# 约 2.5 秒后生成托盘菜单与列表数据、保存快照并退出
AudioFromWhatDevice.exe --smoke .\tray-smoke.json
```

默认设备 API：[Microsoft GetDefaultAudioEndpoint](https://learn.microsoft.com/en-us/windows/win32/api/mmdeviceapi/nf-mmdeviceapi-immdeviceenumerator-getdefaultaudioendpoint)。
