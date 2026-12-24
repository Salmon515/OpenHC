# OpenHC2Windows 安装包

用户级单文件安装器，参考同类项目「单文件、自包含负载、可选快捷方式、静默安装、校验文件」的做法，
用 **Inno Setup 6** 实现。安装器本身不需要管理员权限；应用首次无线连接时仍会单独请求 UAC 加防火墙规则。

## 构建

需要 Inno Setup 6（只用于生成安装包，运行应用不需要）：

```powershell
winget install --id JRSoftware.InnoSetup -e
```

在仓库根目录执行：

```powershell
powershell -ExecutionPolicy Bypass -File desktop\installer\build-installer.ps1
```

脚本会先用 `desktop\build.ps1` 发布自包含应用到 `desktop\dist`，再编译安装包。
如果 `desktop\dist` 已经是新的，可以加 `-SkipPublish` 只重新编译安装包：

```powershell
powershell -ExecutionPolicy Bypass -File desktop\installer\build-installer.ps1 -SkipPublish
```

产物：

```text
desktop\installer\output\OpenHC2Windows-Setup-0.1.0-x64.exe
desktop\installer\output\OpenHC2Windows-Setup-0.1.0-x64.exe.sha256
```

版本号可以覆盖：`-Version 0.2.0`。

## 安装行为

- 默认装到 `%LOCALAPPDATA%\Programs\OpenHC2Windows`，当前用户可用，不要求管理员。
- 创建开始菜单项；桌面快捷方式是可选项。
- 安装完成后可直接启动应用；卸载在「设置 → 应用」或开始菜单里。
- 不打包 `openhc-identity.json`、`trust.bin`、日志和 PDB；身份文件由用户自己放到程序目录或
  `%LOCALAPPDATA%\OpenHC`。
- 卸载只删除程序目录，不删除 `%LOCALAPPDATA%\OpenHC` 下的设置、信任库和日志。
- 静默安装：`OpenHC2Windows-Setup-0.1.0-x64.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART`；
  指定目录加 `/DIR="..."`。静默安装不会自动启动应用。
- 安装包 SHA-256 写在同名 `.sha256` 文件里，可用于分发校验。

## 说明

- 安装向导默认是英文（Inno Setup 自带语言）；应用界面和文档仍是中文。
- 应用首次无线连接会在显示二维码前请求 UAC 添加防火墙规则；第一次连接超时通常是因为没允许这条规则。
- 安装包只支持 Windows 10 1809+ / Windows 11 x64。

## 文件

- `OpenHC2Windows.iss`：Inno Setup 脚本。
- `build-installer.ps1`：发布 + 编译 + 生成 SHA-256。
- `install-notes.txt`：安装前说明页。
