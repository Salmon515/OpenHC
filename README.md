# OpenHC（Windows 电脑版）

把华为 HiCar 手机投到 **Windows 电脑**上：电脑上显示手机画面，用鼠标点按/拖动，在电脑上播放手机声音。

这是 OpenHC 的 Windows 桌面版。协议、认证、投屏协商和输入封包复用仓库里纯 Kotlin 的 `core:*`；
界面和 Windows 平台层用 **C# + WinUI 3**。仓库同时保留安卓车机版的源码与说明：
见 [README-android.md](README-android.md)。

> **状态：实验性。** 已在一台 Windows 11 电脑和一部华为鸿蒙手机上跑通同一 WiFi 下的
> 无线投屏、鼠标回控、PCM 声音和返回键。有线 USB 链路已经实现，仍待完整真机验证。
> 和安卓版一样，需要你自己的 `openhc-identity.json`，仓库不提供。

## 功能

- **无线连接（同一 WiFi）**：电脑蓝牙发现/配对 + 手机扫码；手机 USB 调试可以继续开着，不需要 WinUSB。
- **投屏**：H.264 硬解，默认 60fps；鼠标点击、拖动；F11 全屏，Esc 退出全屏。
- **声音**：电脑扬声器和麦克风默认开启（PCM；可在设置里单独关掉，麦克风为 16 kHz 单声道）。
- **返回键**：底栏中央，发送手机返回键。
- **设置二级页面**：分辨率可选预设或自定义，修改后返回自动保存；内置日志、诊断和关于（版本号、开源仓库地址）。
- **启动选项**：开机自启、关闭窗口最小化到托盘、启动自动全屏，以及按上次成功连接方式自动连接。
- **免码回连**：首次配对显示 6 位连接码，之后走信任库（Windows DPAPI 加密）。
- **界面**：沉浸式标题栏、Mica 背景；日志和 USB/WiFi 诊断在设置页。
- **有线 USB**：carInfo + Windows `UsbNcm.sys` + 静态 IP + 防火墙（实验，待完整验证）。

## 它是怎么工作的

```
华为手机 ══ 蓝牙 RFCOMM / SSP ══ Windows 电脑
   │                               │
   │  ① 扫码/发现，连蓝牙控制通道   │  OpenHC（C# + WinUI 3）
   │  ② 系统蓝牙配对               │  ├─ 32feet/WinRT：RFCOMM + SDP + BLE 发现
   │  ③ 认证，拿到会话密钥         │  ├─ 移动热点/同一 WiFi：手机连电脑的 IP
   │  ④ 同一 WiFi 上的 TCP        │  ├─ Media Foundation：硬解 H.264
   │  ◀──────────────────────────▶ │  ├─ NAudio：播放 PCM
   │  ⑤ 控制/认证/设备/投屏/音频   │  ├─ 鼠标 → UIBC 触摸包
   │                               │  └─ IKVM 转出来的 Kotlin 协议核心
```

- **协议核心不重写**：`desktop/jvm` 把 `core:*` 和纯逻辑的触摸换算编成一个 fat jar，
  `OpenHC.Core` 用 [IKVM](https://github.com/ikvmnet/ikvm) 在构建时把它转成 .NET 程序集，C# 直接调用。
- **视频**：`core:hisight` 交出的 H.264 Annex-B 访问单元直接喂给 Media Foundation，由系统硬解；
  时间轴按帧到达/播放位置排，避免网络抖动后画面几秒才更新。
- **蓝牙**：电脑开 RFCOMM 监听并发布 SDP 记录，手机按二维码里的地址/服务找过来；
  首次连接由电脑主动发起系统蓝牙配对。

## 环境要求

- Windows 10 1809 及以上（推荐 Windows 11），x64。
- 电脑有蓝牙和 WiFi；手机和电脑在**同一个 WiFi/局域网**（电脑用网线也可以，只要手机能访问电脑的 IP）。
- 带 HiCar 的华为/荣耀手机；无线连接时手机蓝牙和 WiFi 打开，USB 调试可以继续开着。
- 与安卓版相同格式的 `openhc-identity.json`（仓库不提供，见下文）。
- 有线首次连接需要一次 UAC：发送 carInfo、配置网卡 IP、添加防火墙规则；
  无线只需要一次 UAC 添加防火墙规则。主程序本身以普通权限运行。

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

或者用脚本一次完成（发布成自包含目录，目标机器不需要装 .NET）：

```powershell
powershell -ExecutionPolicy Bypass -File desktop\build.ps1
```

发布产物在 `desktop\dist\OpenHC.Desktop.exe`。

> `desktop/jvm` 没有自己的 Gradle wrapper，使用仓库根目录的 `gradlew`。
> 第一次构建会下载 Gradle、Kotlin 和 IKVM 的 NuGet 包，耗时较长。

## 安装包

需要 Inno Setup 6（只用于生成安装包，运行不需要），然后：

```powershell
powershell -ExecutionPolicy Bypass -File desktop\installer\build-installer.ps1
```

产物在 `desktop\installer\output\`：`OpenHC-Setup-0.1.3-x64.exe` 和 `.sha256`。
用户级安装到 `%LOCALAPPDATA%\Programs\OpenHC`，不要求管理员权限；创建开始菜单项和可选的桌面快捷方式；
卸载不删除 `%LOCALAPPDATA%\OpenHC` 里的设置和信任库。安装包不包含 `openhc-identity.json`。
详见 [desktop/installer/README.md](desktop/installer/README.md)。

## 第一次使用

### 1. 准备身份文件

和安卓版完全一样：需要一份 `openhc-identity.json`（车型编号、nearby 密钥材料、认证服务身份）。
它不随源码发布。把文件放到 `OpenHC.Desktop.exe` 旁边，或 `%LOCALAPPDATA%\OpenHC\openhc-identity.json`，
也可以在应用的「设置 → 身份文件」里选择它。`docs/identity.example.json` 只是格式示例，**不能连真机**。

### 2. 无线连接（同一 WiFi）

1. 手机和电脑连同一个 WiFi（或同一局域网；电脑用网线也行）。
2. 启动 `OpenHC.Desktop.exe`，在「设置 → 无线」里填一次 WiFi 密码（名称留空用电脑当前 WiFi）；
   频段按实际选（默认 5 GHz，2.4 GHz 网络选 2.4）。
3. 点「无线连接」。如果弹出 UAC（防火墙），允许。
4. 电脑显示二维码和 6 位连接码；用手机 HiCar 扫码。
5. 手机第一次会弹系统蓝牙配对，点「配对」；认证后手机会加入 WiFi，画面出现。
6. 结束后点「断开」；下次启动会自动按上次成功连接方式开始连接，手机仍按 HiCar 提示操作。

> 手机弹窗里显示的车机名取自二维码的 `devicename`，桌面版默认用电脑名。

### 3. 有线连接（实验）

1. 手机用数据线连电脑，选择「传输文件」，**关闭 USB 调试**。
2. 按 [desktop/README.md](desktop/README.md) 用 Zadig 只给手机的 USB **接口**装 WinUSB（只做一次）。
3. 点「有线连接」，允许 UAC；手机出现「连接」确认时点连接，首次输入连接码。

## 底栏与声音

- 底栏从左到右：**状态/车型 · 返回键 · 断开/全屏**；日志、诊断和设置在标题栏的齿轮里。
- 返回键发送手机返回键；主页/多任务/音量键在当前手机不生效，所以只保留了返回键。
- 电脑扬声器和麦克风默认开启，在「设置」里可以单独关；当前只支持 PCM（声明 PCM 扬声器和麦克风）。

## 排查

- **第一次连接卡在“等待手机连入”后超时**：Windows 防火墙规则按 exe 路径生效，换了构建目录要重新允许一次；
  正常模式会在显示二维码前请求 UAC。取消过授权的话，点「无线连接」重试并允许。
- **手机蓝牙连不上 / 扫码没反应**：确认电脑蓝牙打开；手机连入后电脑会自动发起系统配对，手机上点「配对」。
- **认证通过但 WiFi 连不上**：确认手机和电脑在同一网段、路由器没开 AP 隔离；日志里会显示 WiFi 协商和手机连入。
- **画面卡顿/几秒才刷新**：先看日志 `视频统计`（到达/解码/队列/位置）。桌面版已经按播放位置排时间轴；
  手机端在解锁、切换应用或下拉通知栏时可能暂停出帧，锁屏后通常恢复。
- **高帧率**：120fps 可以协商，但实测比 60fps 更卡；建议保持 60。

## 已知限制

- 只支持同一 WiFi/局域网；**电脑开热点/直连、连接中断后的自动重连还没做**。
- 电脑麦克风默认开启（只支持 PCM 16k 单声道）；音频只支持 PCM，暂不支持 AAC。
- 返回键可用；主页/多任务/音量键在当前手机不生效。
- 120fps 可协商但更卡，建议 60。
- 有线 USB 链路待完整真机验证。
- 身份文件不随仓库发布；没有它不能连真机。

## 安全与隐私

- 连接、认证、投屏、音频都在本机/局域网内完成，不连任何服务器。
- 信任库 `%LOCALAPPDATA%\OpenHC\trust.bin` 含本机长期 Ed25519 私钥，使用 Windows DPAPI（当前用户）加密；
  换 Windows 用户后需要重新配对。
- 日志不打印会话密钥、完整设备标识或连接码内容。

## 文档

- [desktop/README.md](desktop/README.md)：桌面版详细说明、构建、无线/有线排查。
- [desktop/RUNLOG.md](desktop/RUNLOG.md)：真机联调记录（含视频时间轴、音频、返回键、首次连接超时的排查过程）。
- [README-android.md](README-android.md)：安卓车机版说明。

## 上游仓库

本项目的上游是安卓车机版 [GGBondLab/OpenHC](https://github.com/GGBondLab/OpenHC)。
Windows 桌面版复用其协议核心，并保留安卓端源码与说明（[README-android.md](README-android.md)）。

## 许可

桌面版沿用 OpenHC 的 [GPL-3.0-only](LICENSE)。第三方组件与许可见
[desktop/THIRD_PARTY_NOTICES.md](desktop/THIRD_PARTY_NOTICES.md)。

HiCar 是华为技术有限公司的商标。本实现是独立开发的兼容实现，与华为及任何车企无关；
使用风险自负，请在停车时设置和测试。
