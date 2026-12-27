# SMSATBOX Windows

Flutter 和 Prism UI 桌面端使用独立的 .NET 进程访问现有 SMSATBOX 核心。桌面后台负责模组连接、SQLite 数据、局域网服务和上报，Flutter 通过子进程标准输入输出读取和修改状态。

## 本地验证

使用 Flutter 3.50.4 和 .NET 8。在 PowerShell 中从仓库根目录运行：

```powershell
dotnet build src/SmsatBox.DesktopHost -c Release
$env:SMSATBOX_TEST_HOST = (Resolve-Path src/SmsatBox.DesktopHost/bin/Release/net8.0/SmsatBox.DesktopHost.exe).Path
Set-Location src/SmsatBox.Ui
flutter pub get
flutter analyze
flutter test
```

设置 `SMSATBOX_TEST_HOST` 后会运行启动真实桌面后台的联调测试。测试使用独立数据库和回环地址。

## Windows 构建

标准 Windows 构建使用 Visual Studio 的「使用 C++ 的桌面开发」工作负载。构建 Flutter 窗口后，将相同架构的 .NET 后台发布到程序旁的 `desktop_host` 目录。

```powershell
Set-Location src/SmsatBox.Ui
flutter build windows --release
dotnet publish ../SmsatBox.DesktopHost -c Release -r win-x64 --self-contained -o build/windows/x64/runner/Release/desktop_host
```

运行 `build/windows/x64/runner/Release/SMSATBOX.exe`。可传入 `--data-dir <目录>` 使用独立的数据库和配置进行验证。

「设置 → 关于」的更新检查固定使用 [beibing173/smsatbox 的 GitHub 稳定版](https://github.com/beibing173/smsatbox/releases/latest)。

Flutter 桌面客户端使用 [GPL-3.0](LICENSE)。
