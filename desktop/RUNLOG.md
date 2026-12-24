# OpenHC 电脑版运行记录

> 记录时间：2026-12-24  
> 分支：`desktop/winui3`  
> 范围：无线连接（蓝牙 RFCOMM + 同一 WiFi）的真机联调。有线 USB 链路不在本次记录内。  
> 隐私：蓝牙地址只保留前 4 段；不记录 WiFi 密码、`openhc-identity.json` 内容和配对码。

## 1. 结论速览

- **已经跑通**：二维码/连接码生成、蓝牙 SDP 监听、手机 RFCOMM 连入、应用层握手（日志 `加密=True`）、电脑主动取到手机蓝牙地址。
- **当前卡点**：手机完成蓝牙握手后约 4–5 秒主动关闭控制通道，从未请求认证子通道（PC 侧没有 `needChannel=True`），所以 WiFi 阶段根本没开始。
- 手机 hilog 对应：`ProxyDeviceUnpaired`、`AllConnectManager: notifyApplyResult, device is not online!`、`HiCar_ConnectListenerManager: onBindResult ... status: 7`，随后手机断开。
- **系统蓝牙配对已经完成**（PC 日志：`蓝牙：手机和电脑已经配对`），但手机仍然断开，说明系统蓝牙配对不是唯一条件。
- 下一步：重新连上 hdc，抓断开前后的手机 hilog，重点看 AllConnect/HiCar 在 `status: 7` 之前还检查了哪些车机字段。

## 2. 环境

| 项 | 值 |
| --- | --- |
| 电脑 | Windows 11 10.0.26300 x64 |
| 构建 | .NET 8 + Windows App SDK 1.8，Release 自包含 |
| 手机 | 华为 HiCar 手机，HarmonyOS（系统蓝牙名显示为「畅享 80 Pro Max」） |
| 电脑蓝牙 | `DC:97:BA:CE:xx:xx` |
| 手机蓝牙 | `78:F0:9B:B9:xx:xx` |
| 网络 | 电脑和手机同一 WiFi（5 GHz，信道 161） |

## 3. 时间线

| 时间 | 操作 | 结果 |
| --- | --- | --- |
| 02:06 | 无线连接，手机扫码 | 手机连入；PC 取到的对端地址是 `00:00:00:00:00:00`；握手 `加密=True`；02:07:11 手机关闭控制通道 |
| — | 手机 hilog | `ProxyDeviceUnpaired`、`device is not online!`、`onBindResult status: 7` |
| 13:36 | 新构建启动（加入电脑主动配对） | 二维码就绪 |
| 13:37 | 手机扫码 | 对端地址正确取到 `78:F0:9B:B9:xx:xx`；电脑发起自定义配对，87 ms 后返回 `RequiredHandlerNotRegistered`；手机未弹配对；13:37:16 手机断开 |
| 13:38 | 手动完成系统蓝牙配对后重试 | PC 日志 `蓝牙：手机和电脑已经配对`；握手仍然 `加密=True`；13:38:32 手机再次断开，现象不变 |

## 4. 关键日志摘录

### 4.1 电脑侧（`%LOCALAPPDATA%\OpenHC\logs\openhc-*.log`）

02:06 那次（对端地址没取到）：

```
[02:07:06.443] I 蓝牙控制连接已接受：00:00:00:00:00:00
[02:07:07.289] I 无线：蓝牙握手完成（加密=True）
[02:07:11.703] I 无线会话结束：蓝牙控制通道失败（WiFi 数据通道接上之前手机关闭了蓝牙控制通道）
```

13:38 手动配对后：

```
[13:38:27.331] I 蓝牙控制连接已接受：78:F0:9B:B9:xx:xx
[13:38:27.455] I 无线：蓝牙握手完成（加密=True）
[13:38:27.478] I 蓝牙：手机和电脑已经配对
[13:38:32.604] I 无线会话结束：蓝牙控制通道失败（WiFi 数据通道接上之前手机关闭了蓝牙控制通道）
```

### 4.2 手机 hilog（摘录）

```
ProxyDeviceUnpaired# addr=DC:97:BA:**:**:AE, unpaired
OnPairStatusChanged ... to 2 → 1
AllConnectManager: notifyApplyResult, device is not online!
HiCar_ConnectListenerManager: onBindResult result: -425918441, status: 7
```

## 5. 已确认可用

- Kotlin 协议核心经 IKVM 转成 .NET 程序集，C# 侧调用正常；加密自检通过。
- 二维码生成和连接码显示；蓝牙 SDP 控制监听能被手机发现。
- 手机 RFCOMM 连入后，电脑收到并处理了控制握手首包（`加密=True`）。上游在把应答交给平台写入后就发出这个本地事件。无线流程没有 USB carInfo 步骤。
- 电脑能从 WinRT `StreamSocket.Information.RemoteAddress` 取到手机蓝牙地址，并据此发起系统配对。
- 视频硬解、WinUI 3 界面和自包含发布正常。

## 6. 当前假设（待验证）

1. **HiCar 的 AllConnect 还要求“车机在线/已绑定”**：系统蓝牙 bond 只是必要条件，不是充分条件；手机可能还在等华为设备生态里的车机记录或某个服务应答。
2. **车机侧字段/SDP 记录不满足这个手机版本**：HiCar 可能在 `onBindResult` 之前校验收到的设备类型、厂商字段或服务记录；上游 0.3.0 面向的旧版本未必有这层校验。
3. **无线路径本身不被当前手机接受**：这台手机/系统版本的 HiCar 可能只接受有线或完整车机实现，需要改走有线做对照。
4. `RequiredHandlerNotRegistered` 是未打包桌面进程里自定义配对的限制；手动/系统配对可以成功，所以先不作为主要卡点。

## 7. 复现与日志采集

```powershell
# 仓库根目录：发布自包含版本
dotnet publish desktop\app\OpenHC.Desktop\OpenHC.Desktop.csproj -c Release -r win-x64 `
  -p:Platform=x64 --self-contained true -o desktop\dist-pair

# 自测模式：跳过防火墙 UAC，直接开蓝牙控制监听和二维码
desktop\dist-pair\OpenHC.Desktop.exe --wireless
```

- 应用日志：`%LOCALAPPDATA%\OpenHC\logs\openhc-*.log`
- 管理员任务日志：`%LOCALAPPDATA%\OpenHC\logs\admin-*.log`
- 手机日志：先 `hdc list targets` 确认无线调试在线，再
  `hdc -t <手机IP>:12345 shell "hilog -x" > phone-hilog.txt`。
  hdc 列表为空通常表示手机无线调试掉了或 IP 变了。

## 8. 本次相关提交

- `6fbb406` `fix(desktop): 手机连入时由电脑主动发起系统蓝牙配对`：从 WinRT 套接字取对端地址、自动发起 SSP、配对码输入/核对界面。
- `7a532b7` `fix(desktop): 无线失败时提示先做系统蓝牙配对`：失败时的提示和 Windows 蓝牙设置入口。

本地验证产物在 `desktop/dist-pair/`（构建产物，不进仓库）。

## 9. 复测与上游对照

- 上游扫码顺序是控制 RFCOMM → 手机请求业务 19 的认证子通道 → 认证 → WiFi 协商。按上游约定修改 Windows 监听生命周期，控制通道接入后保留 SDP 记录，直到认证子通道接入或会话结束。
- 13:52 复测，手机扫码、RFCOMM 接入、Windows 确认系统已配对。处理控制握手首包后约 4.6 秒断开，始终没有触发业务 19 的监听。
- 13:59 再测，二维码已按桌面端实际能力同时声明 USB 和无线，结果一致。手机在 Windows 接受 RFCOMM 之前就记录了 AllConnect 的离线提示，握手后出现 `status: 7`。Windows 收到首包中两个上游也标为未解析的字段，不能据此判定绑定失败的原因。
- Android 手动扫码时可以同时发布 BLE 广播，并在经典蓝牙控制通道接入后停止。上游允许没有广播能力的设备扫码。用同一部手机对比 Android 的扫码结果，可区分手机或身份环境的问题与 Windows 适配差异。

### Android 接收端对照

- 14:02，同一部华为手机扫码连接 OnePlus 上的 OpenHC。手机发现了接收端的 BLE 广播。扫描后也出现 AllConnect 的离线提示，但随后绑定回调的结果为 `0`，先报状态 `13` 再报 `7`。Windows 失败时状态 `7` 对应的是非零结果。
- OnePlus 接受了业务 19 的认证子通道，免码认证成功，随后完成 WiFi、设备会话和投屏协商。WiFi 控制握手里也出现了未解析的 tag 16 和 18，会话继续。
- OnePlus 到达 `PlayAccepted` 后持续记录输入 `0.0`、无解码器，没有 `VideoStarted`。画面问题发生在等视频首帧的阶段。此次连接使用 OnePlus 上原有的配对记录，和 Windows 正在验证的首次配对路径有差异。

### Windows BLE 发现复测

- 补上 FDEE 服务数据广播后，华为确认发现电脑。14:09 从「发现车机」进入并输入连接码，14:12 直接扫二维码。两轮中 Windows 都收到手机首包并完成 RFCOMM 应答写入，几秒后断开，未收到业务 19。华为两轮都先回报 `result=0, status=12`，最终回报非零结果和 `status=7`。
- 直接扫码这一轮的握手应答已经在接收首包后约 50 毫秒写入，断开仍然在约 5 秒后发生。两轮分别验证了 BLE 发现和二维码入口都能把手机带到控制握手阶段。
- 本地测试版本位于 `desktop/dist-rfcomm/`。二维码布局在 125% 缩放下验证了从 480×700 到 1280×820 的单列和双列排布，以及日志面板打开时的显示。极矮窗口可以滚动查看完整内容。

### RFCOMM 修复与 Windows 真机投屏

- 14:16，移除华为端 OnePlus 的 HiCar 记录后，扫码触发了真实的 `PIN_PAIRING`。OnePlus 在控制握手后约 35 毫秒开始监听业务 19，PIN 认证成功。它仍在 `PlayAccepted` 后等待首帧。这个对照把 Windows 故障缩小到控制握手应答的传送和手机读取阶段。
- 上游 Android 的 RFCOMM 写线程在每次 `write` 后调用 `flush`。桌面版使用的 32feet 4.2.2 通过带默认缓冲的 WinRT 输出流实现 `Write`，原先没有调用 `Flush`。加上刷新后，14:19 复测中手机在应答写入后立即请求业务 19，Windows 通过 PIN 认证。
- 当时电脑仅通过网线联网，应用没有设置 WiFi 名称，因此在认证后报组网失败。电脑使用已有的 WLAN 配置连上与手机相同的 WiFi，并以正常模式启动 OpenHC，让新版程序配置防火墙。
- 14:22，Windows 真机完成 PIN 配对、同一 WiFi 上的 TCP 连接、设备会话和 H.264 投屏协商。收到并送出 1920×1080@60 的首帧，随后连续送出视频样本。

### 音频与返回键（15:00 前后）

- 无线会话向手机声明 PCM 扬声器（TCP、单总线），手机实际发 PCM；电脑用 NAudio 播放，声音正常。
- 手机的多模态输入不认 Android 键码（hilog 报 `Unknown key code`）。改用 OpenHarmony 键码后，只有返回键（2）正常，主页/多任务/音量键不生效，所以界面只保留返回键。

### 首次连接超时与设备名（15:40）

- 新构建目录 `dist-nav` 没有 Windows 防火墙程序规则；应用原来在显示二维码之后才加规则，手机第一次连 TCP 被挡，20 秒后报“手机没在时限内连上”。
- 修复：正常模式先加防火墙规则，再开蓝牙监听/显示二维码；手机加入 WiFi 的等待从 20 秒放宽到 40 秒。15:40 首次连接直接成功。
- 手机弹窗里的车机名称主要来自二维码的 `devicename`；桌面版用电脑名重建二维码（`Environment.MachineName`，空格等换成 `_`），同时把 RFCOMM SDP 服务名也改成电脑名。BLE 广播载荷本身不带名称。

### 设置页、托盘与启动选项（17:30 前后）

- 设置从 ContentDialog 改为窗口内二级页面：分辨率支持预设 + 自定义（320～7680 × 240～4320 的偶数），诊断和关于（版本 0.1.0、AtomGit 地址）在页面底部。
- 应用名改为 OpenHC，移除“电脑版”徽标；空状态/扫码页用透明背景显示 Mica；返回键只在收到首帧后显示。
- 新增开机自启（HKCU Run，带 `--autostart`）、关闭窗口最小化到托盘（Win32 Shell_NotifyIcon）、启动自动全屏、按上次成功连接方式自动连接。
- 托盘隐藏/恢复已用窗口消息实测通过；安装包名称同步改为 `OpenHC-Setup-0.1.0-x64.exe`。

### 设置自动保存、新底栏与麦克风（17:45 前后）

- 设置改为二级页面：标题栏换成返回箭头 + 「设置」，修改后返回即自动保存，页面内不再有保存/取消；日志、诊断、关于都在页面底部。
- 连接按钮移到内容区（无线/有线），连接/投屏中自动隐藏；底栏左侧是状态和车型，中间返回键，右侧断开/全屏；设置改成标题栏最小化按钮左侧的齿轮图标。
- 新增电脑麦克风（PCM 16k 单声道，设置开关，实验）；无线配置会同时声明扬声器和麦克风，手机在通话/语音助手时向电脑要麦。
- 设置页打开/关闭和自动保存已通过 UI 实际操作验证（日志：打开设置页面/关闭设置页面/设置已保存）。

### 0.1.1 安装器修复（18:00 前后）

- 现象：卸载时应用可能还在托盘里，`OpenHC.Desktop.exe`/DLL 被占用，卸载残留文件，再次安装失败。
- 修复：安装、升级、卸载前用 `taskkill /IM OpenHC.Desktop.exe /F` 结束所有实例（包括最小化到托盘的），再删除文件。
- 重新验证：安装 → 启动 → 关窗口进托盘 → 卸载（目录清空、进程结束）→ 同一目录覆盖安装成功。

### 托盘右键与关窗卡顿（18:55 前后）

- 现象：托盘左键能恢复窗口，右键不弹菜单；关闭窗口（不最小化到托盘）时界面会卡住一会儿才退出。
- 托盘：Windows 11 的右键可能以 `WM_CONTEXTMENU` 回调而不是 `WM_RBUTTONUP`；托盘窗口同时处理两种消息，并加 300ms 去重，防止两条消息各弹一次。
- 用 `PostMessage` 分别模拟 `WM_CONTEXTMENU` 和 `WM_RBUTTONUP`，两次都出现了 `#32768` 菜单窗口；用键盘选中「退出」后进程正常结束。
- 关窗：窗口关闭时只做 UI 解绑和事件解绑，`MediaPlayer`、`WaveOutEvent`、`WaveInEvent` 的释放转到后台，平台对象清理也放到后台，避免 UI 线程等解码器/声卡。
- 关闭到托盘为关闭状态、没有投屏会话时，实测从发 `WM_CLOSE` 到进程退出约 200ms；有投屏时的关窗还需真机复测。
