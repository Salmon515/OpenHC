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
- 手机 RFCOMM 连入后能完成应用层握手（`加密=True`），说明车机侧身份和 91 字节 carInfo 协商没在第一步被拒。
- 电脑能从 WinRT `StreamSocket.Information.RemoteAddress` 取到手机蓝牙地址，并据此发起系统配对。
- 演示视频解码/渲染、WinUI 3 界面和自包含发布正常。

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
