# OpenHC 电脑版（Windows / WinUI 3）

把华为 HiCar 手机投到 **Windows 电脑**上，用鼠标操作手机画面。这是 OpenHC 的一个实验性桌面分支：
协议、认证、投屏协商和输入封包复用仓库里纯 Kotlin 的 `core:*`，界面和 Windows 平台层用 **C# + WinUI 3**。

> **状态：实验性。** 已接入有线 USB、无线发现与扫码、同一 WiFi 投屏和鼠标回控。已在一台 Windows 11 电脑和一部华为鸿蒙手机上跑通无线投屏。有线仍待完整真机验证，见 [运行记录](RUNLOG.md)。
> 电脑端音频和麦克风默认开启（PCM）。和安卓版一样，需要你自己的 `openhc-identity.json`。

## 它是怎么工作的

```
华为手机 ══ USB 数据线 ══ Windows 电脑
   │                          │
   │  ① 厂商控制传输 carInfo   │  OpenHC 电脑版（C#）
   │  ◀──────────────────────  │  ├─ libusb：枚举手机、发 91 字节 carInfo
   │                          │  ├─ Windows 自带 UsbNcm.sys：手机切成 CDC-NCM 后生成网卡
   │  ② 手机重新枚举成 NCM 网卡 │  ├─ 给网卡配 192.168.66.150/24 + 防火墙放行
   │  ◀──────────────────────▶ │  ├─ MediaStreamSource + MediaPlayer：硬解 H.264
   │  ③ TCP：控制/认证/设备/投屏│  ├─ 鼠标 → 触摸包
   │                          │  └─ 调用 IKVM 转出来的 Kotlin 协议核心
   │                          │
```

- **协议核心不重写**：`desktop/jvm` 把 `core:*` 和纯逻辑的触摸换算编成一个 fat jar，
  `OpenHC.Core` 用 [IKVM](https://github.com/ikvmnet/ikvm) 在构建时把它转成 .NET 程序集，C# 直接调用。
  上游修协议时，重新构建 jar 即可，不用维护两份实现。
- **数据面交给 Windows**：手机切成 NCM 后，Windows 的 `UsbNcm.sys` 会自动生成一块以太网卡，
  TCP 走系统网络栈。因此不需要自己实现 NCM/NTB16、TUN 或 Wintun。
- **视频**：`core:hisight` 交出的 H.264 Annex-B 访问单元直接喂给 Media Foundation，
  由系统硬解，在 `MediaPlayerElement` 里显示；鼠标坐标经 `TouchMapper` 换算后封成 UIBC 触摸包。

## 电脑端目前能做什么

- 有线 USB 连接华为/荣耀手机（HiCar 有线）。
- **无线连接（实验，同一 WiFi）**：电脑蓝牙 + 手机/电脑同一局域网；手机 USB 调试可以继续开着，不需要 WinUSB。
- 首次配对显示 6 位连接码；之后免码回连（信任库用 Windows DPAPI 加密）。
- 投屏显示、鼠标单指操作（点击、拖动）、全屏（F11 / Esc）。
- 电脑端播放手机声音，麦克风默认开启（PCM）；底部状态栏提供手机返回键。
- 沉浸式标题栏 + Mica 背景，跟随 Windows 深色/浅色主题（Windows 11；Windows 10 自动退回普通背景）。
- 设置页内置日志和 USB/WiFi 诊断。
- 设置二级页面（分辨率自定义、日志、诊断、关于；修改后返回自动保存）；开机自启、关闭到托盘、启动自动全屏、自动连接上次成功方式。
- 电脑麦克风（16 kHz 单声道 PCM，默认开启，设置里可关）。
- 自动发送 carInfo、发现 UsbNcm 网卡、配置静态 IP、添加防火墙规则（一次 UAC 授权）。

**暂未实现**：电脑开热点/直连、连接中断后的自动重连、方向盘/媒体键、缩放/多指手势、多显示器。

## 环境要求

- Windows 10 1809 及以上（推荐 Windows 11；有线需要系统自带 `UsbNcm.sys`，本机 `C:\Windows\INF\usbncm.inf` 存在即可）。
- x64 电脑；有线需要一个可用的 USB-A/USB-C 数据口，无线需要蓝牙 + WiFi（或网线）。
- 带 HiCar 的华为/荣耀手机。有线：**关闭手机的 USB 调试**，插线时选择「传输文件」；无线：手机蓝牙和 WiFi 打开，USB 调试可以继续开着。
- 与安卓版相同格式的 `openhc-identity.json`（仓库不提供，见下文）。
- 有线首次连接需要一个管理员授权（UAC）：发送 carInfo、配置网卡 IP、添加防火墙规则需要管理员权限；
  无线只需要一次 UAC 添加防火墙规则。主程序本身以普通权限运行，只有这些操作会启动一个自身的管理员实例。

构建还需要：

- JDK 17（只用于构建 Kotlin 核心；运行电脑版不需要 Java）。
- .NET 8 SDK。
- 构建 jar 时会访问 Maven Central；如果走代理，取消 `desktop/jvm/gradle.properties` 里的代理注释。

## 构建

在仓库根目录：

```powershell
# 1) 编协议核心（fat jar）
.\gradlew.bat -p desktop\jvm fatJar

# 2) 编 WinUI 3 应用
dotnet build desktop\app\OpenHC.Desktop\OpenHC.Desktop.csproj -c Release -p:Platform=x64
```

或者用脚本一次完成（会发布成自包含目录，目标机器不需要装 .NET）：

```powershell
powershell -ExecutionPolicy Bypass -File desktop\build.ps1
```

发布产物在 `desktop\dist\OpenHC.Desktop.exe`（脚本默认 `dotnet publish --self-contained true`）。

### 安装包

需要 Inno Setup 6（只用于生成安装包，运行不需要），然后：

```powershell
powershell -ExecutionPolicy Bypass -File desktop\installer\build-installer.ps1
```

产物在 `desktop\installer\output\`：`OpenHC-Setup-0.1.3-x64.exe` 和 `.sha256`。
用户级安装到 `%LOCALAPPDATA%\Programs\OpenHC`，创建开始菜单项和可选的桌面快捷方式；
支持 `/VERYSILENT` 静默安装，卸载不删除 `%LOCALAPPDATA%\OpenHC`。详见
[installer/README.md](installer/README.md)。

> `desktop/jvm` 没有自己的 Gradle wrapper，使用仓库根目录的 `gradlew`。
> 第一次构建会下载 Gradle、Kotlin 和 IKVM 的 NuGet 包，耗时较长。

## 第一次使用

### 1. 准备身份文件

和安卓版完全一样：需要一份 `openhc-identity.json`（车型编号、nearby 密钥材料、认证服务身份）。
它不随源码发布。把文件放到 `OpenHC.Desktop.exe` 旁边，或 `%LOCALAPPDATA%\OpenHC\openhc-identity.json`，
也可以在应用的「设置 → 身份文件」里选择它。程序启动时会自动在这两个位置找。
`docs/identity.example.json` 只是格式示例，**不能连真机**。

### 2. 给手机装一次 WinUSB 驱动

发 carInfo 是向手机发一个厂商 USB 控制传输，Windows 需要能访问手机的普通状态接口，所以要用
[Zadig](https://zadig.akeo.ie/) 给手机的 USB 接口装 WinUSB。**只需要做一次。**

> 只用无线的话可以跳过这一步：无线走蓝牙 + WiFi，不需要 WinUSB，也不发送 carInfo。

1. 手机用数据线连电脑，选择「传输文件」，关闭 USB 调试。
2. 打开 Zadig → `Options` → 勾选 `List All Devices`。
3. 在设备列表里找到你的手机。复合设备会列出父设备和若干接口；**选接口（Interface）而不是整个复合设备**，
   通常是 MTP/厂商接口。目标驱动选 **WinUSB**，点 `Install Driver`（或 `Replace Driver`）。
4. 拔出手机，等几秒再插回。

> 为什么强调「接口」：如果给整个复合设备装 WinUSB，手机切成 NCM 后 Windows 就不会再给 NCM 装
> `UsbNcm` 驱动，数据面就不通。装错的话，在设备管理器里卸载该设备并「扫描硬件改动」，让 Windows
> 恢复原来的 MTP 驱动，然后按上面的步骤只给接口装。
>
> 装 WinUSB 后，Windows 可能不再把手机识别成 MTP（文件传输）。需要恢复时：设备管理器 → 找到手机 →
> 右键「卸载设备」→ 菜单「操作 → 扫描检测硬件改动」，Windows 会重新安装原来的驱动。

### 3. 连接

1. 启动 `OpenHC.Desktop.exe`。第一次没有身份文件时，点「设置」选择。
2. 点「有线连接」。程序会先开控制监听，然后弹出 UAC：允许后，它会向手机发 carInfo、等 Windows
   出现 UsbNcm 网卡、把网卡配成 `192.168.66.150/24`、添加防火墙规则。
3. 手机上如果弹出「连接」确认，点连接。首次配对时电脑会显示 6 位连接码，在手机上输入。
4. 画面出现后就可以用鼠标点按/拖动。F11 全屏，Esc 退出全屏。
5. 结束连接后，如果还要连，**拔下手机等 5 秒再插**：手机每次插入只响应一次 carInfo。

## 无线连接（实验，同一 WiFi）

不需要车机，也不需要关闭手机的 USB 调试；走蓝牙 + WiFi，和有线独立。

**要求**

- 电脑有蓝牙和 WiFi（电脑用网线也行，只要手机能访问电脑的 IP）；手机是带 HiCar 的华为/荣耀手机，蓝牙和 WiFi 打开。
- 手机和电脑需要做一次**系统蓝牙配对**。OpenHC 的 6 位连接码用于后续的 HiCar 配对。手机连入时 OpenHC 会自动
  发起配对，在手机弹窗点「配对」即可；没弹的话可以在「设置 → 打开 Windows 蓝牙设置」里手动配对。
- 电脑和手机连同一个 WiFi；路由器不能开「客户端隔离」，手机和电脑要在同一网段。
- 第一次用之前，在「设置 → 无线（同一 WiFi）」里填 WiFi 密码；WiFi 名称留空会使用电脑当前 WiFi；
  频段按实际选（默认 5 GHz，2.4 GHz 网络选 2.4）。
- 身份文件同上；无线不需要 WinUSB，也不需要发送 carInfo。

**步骤**

1. 手机连上同一个 WiFi（或保持 WiFi 打开，等 HiCar 自己加入）。
2. 点「无线连接」；如果弹出 UAC（防火墙），允许。
3. 电脑显示二维码和 6 位连接码。用手机 HiCar 扫码，或点手机上的「发现车机」提示后输入连接码。附近发现取决于 Windows 的 BLE 支持。
4. 手机通过蓝牙连电脑；第一次会弹系统蓝牙配对，在手机上点「配对」（电脑会自动发起），认证后加入 WiFi，画面出现。
5. 结束时点「断开」；下次启动会自动按上次成功连接方式开始连接，手机仍按 HiCar 提示操作。

**排查**

- 手机蓝牙连不上 / 扫码没反应：确认电脑蓝牙打开；手机连入后电脑会自动发起系统配对，手机上点「配对」；
  日志里会显示蓝牙监听、手机蓝牙连入、配对结果、认证各阶段。
- 蓝牙握手后断开：先看日志有没有打开认证子通道。手机日志里的 `device is not online` 和 `status: 7` 要结合绑定结果和后续事件判断。
- 认证已通过但 WiFi 连不上：确认手机和电脑在同一 WiFi 网段、路由器没开 AP 隔离；
  `--diagnose`（或「诊断」）会列出电脑当前 WiFi 的 SSID/BSSID/信道/IP；日志里会显示 WiFi 协商和手机连入。
- 第一次连接卡在「等待手机连入」后超时：Windows 防火墙规则按 exe 路径生效，换了构建目录要重新允许一次；
  正常模式会在显示二维码前请求 UAC。取消过授权的话，点「无线连接」重试并允许。
- 手机在 2.4 GHz 网络就把设置里的频段改成 2.4；5 GHz 网络保持 5。
- 电脑端没有开热点：这里用的是现有 WiFi；开热点、连接中断后的自动重连还没做。

## 常见问题

**「没有找到可访问的华为/荣耀手机」**

- 手机是否在「传输文件」模式、USB 调试是否关闭。
- Zadig 是否只给手机接口装了 WinUSB；装完是否拔插过。
- 在「设置」页底部点「诊断」，把结果和 README 的排查提示对照。诊断会列出 libusb 能看到的华为设备、
  网络适配器和 `UsbNcm` 驱动包是否存在。

**「carInfo 已发送，但 30 秒内没看到 USB 网卡」**

- 手机屏幕上有没有「连接」确认。
- 设备管理器里有没有带黄叹号的 NCM 设备。如果有，说明 `UsbNcm` 没绑定：多半是 WinUSB 装到了
  整个复合设备上（见上面「为什么强调接口」）。
- 发过 carInfo 后请拔插手机再试。

**手机连不上控制端口**

- 确认 Windows 网卡已经是 `192.168.66.150/24`（设置里改了车机 IP 的话以设置为准）。
- 防火墙：管理员任务会添加名为 `OpenHC Desktop` 的入站规则；第三方安全软件可能另外拦截。
- 「设置」页的「日志」里会有控制监听端口、手机地址、各阶段诊断。

**视频黑屏 / 解码失败**

- 日志里看「视频管线已配置」「已送出第一帧」「视频解码失败」。
- 先看日志里的「视频管线已配置」「已送出第一帧视频样本」；没有首帧时先确认手机端在出帧。
- 手机端如果是 H.265 或特殊编码，Media Foundation 可能不支持；目前按上游声明协商 H.264。

**画面能动但鼠标点不准**

- 画面是等比缩放居中（黑边），鼠标坐标会按实际解码尺寸换算；如果外接显示器缩放不是 100%，
  仍应正确。若发现偏移，把日志和屏幕缩放比例一起反馈。

## 诊断与日志

- 应用内「日志」面板；文件在 `%LOCALAPPDATA%\OpenHC\logs\openhc-*.log`。
- 「设置」页底部的「诊断」；或运行 `OpenHC.Desktop.exe --diagnose`，结果写到
  `%LOCALAPPDATA%\OpenHC\logs\diagnostics.txt`。
- 管理员任务的日志在 `%LOCALAPPDATA%\OpenHC\logs\admin-*.log`。

## 安全与隐私

- 连接、认证、投屏都在本机 USB 链路内完成，不连任何服务器。
- 信任库 `%LOCALAPPDATA%\OpenHC\trust.bin` 含本机长期 Ed25519 私钥，使用 Windows DPAPI（当前用户）
  加密；换 Windows 用户后需要重新配对。
- 日志不打印会话密钥、完整设备标识或连接码内容。
- 主程序不需要管理员常驻；只有发 carInfo/配网卡/防火墙的管理员实例会请求 UAC。

## 上游仓库

安卓车机版原项目：[GGBondLab/OpenHC](https://github.com/GGBondLab/OpenHC)。

## 许可

桌面版沿用 OpenHC 的 [GPL-3.0-only](../LICENSE)。第三方组件与许可见
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

HiCar 是华为技术有限公司的商标。本实现是独立开发的兼容实现，与华为及任何车企无关；
使用风险自负，请在停车时设置和测试。
