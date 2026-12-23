# 电脑版第三方声明

电脑版（`desktop/`）沿用 OpenHC 的 GPL-3.0-only。下面列出桌面版额外引入的组件。

## 运行时依赖

| 组件 | 用途 | 许可 |
|---|---|---|
| [IKVM](https://github.com/ikvmnet/ikvm) 8.16.3 | 构建时把 Kotlin 协议核心转成 .NET 程序集；运行时提供 Java 类库 | IKVM 自身为 zlib 风格许可；`IKVM.Java.dll` 含 GNU Classpath/OpenJDK 代码，为 GPL-2.0 + Classpath exception。原文见 [licenses/IKVM-LICENSE.md](licenses/IKVM-LICENSE.md) |
| Kotlin 标准库、kotlinx.serialization | 协议核心 | Apache-2.0，原文见 [../docs/licenses/Apache-2.0.txt](../docs/licenses/Apache-2.0.txt) |
| Bouncy Castle（bcprov-jdk18on） | `core:auth` 的 X25519、Ed25519 | MIT 风格 Bouncy Castle 许可，原文见 [../docs/licenses/BouncyCastle.txt](../docs/licenses/BouncyCastle.txt) |
| [libusb](https://libusb.info/) 1.0.27（x64 DLL） | 枚举手机、发送 carInfo 控制传输 | LGPL-2.1，原文见 [licenses/libusb-COPYING.txt](licenses/libusb-COPYING.txt)，随程序复制 `libusb-COPYING.txt` |
| [32feet.NET / InTheHand.Net.Bluetooth](https://github.com/inthehand/32feet) 4.2.2 | 无线连接的蓝牙 RFCOMM 服务端与 SDP | MIT |
| [ZXing.Net](https://github.com/micjahn/ZXing.Net) 0.16.11 | 无线配对二维码编码 | Apache-2.0，原文见 [../docs/licenses/Apache-2.0.txt](../docs/licenses/Apache-2.0.txt) |
| [Windows App SDK](https://github.com/microsoft/WindowsAppSDK)（WinUI 3） | 桌面 UI、Media Foundation 播放 | MIT |
| .NET 8 运行时、System.Management、System.Security.Cryptography.ProtectedData、System.Text.Encoding.CodePages | 运行时与 WMI/DPAPI/编码 | MIT |
| Windows 自带 `UsbNcm.sys` | 手机切成 CDC-NCM 后的 USB 网卡驱动 | Windows 系统组件，未随本项目分发 |

`IKVM.Java.dll` 按 GPL-2.0 + Classpath exception 使用和分发。Classpath exception 明确允许把它与
不同许可的独立模块链接后，按你选择的条款分发可执行文件，同时需要满足 GPL 对该库本身的要求；
完整许可文本见 [licenses/IKVM-LICENSE.md](licenses/IKVM-LICENSE.md)。IKVM 的源码可在其项目主页获取。

`libusb-1.0.dll` 以动态链接方式使用，未修改；LGPL-2.1 许可文本随程序放在
`libusb-COPYING.txt`。如需替换该 DLL，使用同版本、同 ABI 的 x64 构建即可。

## 构建/开发时使用（不随程序分发）

| 组件 | 用途 | 许可 |
|---|---|---|
| Gradle、Kotlin Gradle 插件 | 构建协议 jar | Apache-2.0 |
| .NET SDK、MSBuild、NuGet 包 | 构建 C# 部分 | MIT |
| FFmpeg / libx264 | 生成 `Assets/demo.h264` 测试画面（合成图案，不含第三方素材） | FFmpeg LGPL/GPL、x264 GPL-2.0；产物是合成测试视频 |

## 协议实现

协议核心的移植来源与安卓版相同，见仓库根目录的 [docs/THIRD_PARTY_NOTICES.md](../docs/THIRD_PARTY_NOTICES.md)。

## 商标

HiCar 是华为技术有限公司的商标，本项目提到它只是为了说明兼容范围。本项目是独立开发的兼容实现，
与华为及任何车企无关，未获得它们的授权或认可。
