# SMSATBOX Android

用 Flutter 和 [Prism UI](https://github.com/chen08209/prism_ui) 实现的 Android 客户端。支持中心服务端和 Windows/Linux 内置的局域网服务。

填写完整服务端地址后点「检测服务端」。中心服务使用账号或访问令牌登录。连接 3.0 系列 Windows/Linux 时，在服务端启用局域网访问，填入实际地址及端口（默认 8899），再用局域网口令登录。eSIM 管理由中心服务端提供。

在「设置 → 外观」或登录页的「外观」中可以预览和调整深浅色、四种配色风格、强调色，以及液态玻璃的关闭、标准或高质量模式。Android 12 及以上支持从系统壁纸取色。「页面切换」支持淡化、滑动和关闭动画。动画应用于点选底栏标签时的转场。

## 构建

使用 Flutter 3.50.4、JDK 17、Android SDK 36，以及 NDK 28.2.13676358。

```sh
cd src/SmsatBox.Mobile
flutter pub get
flutter analyze
flutter test
flutter build apk --release
```

APK 生成在 `build/app/outputs/flutter-apk/app-release.apk`。Android 7.0 起可安装，包含 ARM32、ARM64 和 x86_64。

未提供发布密钥时，构建使用调试证书和 `com.smsatbox.app.prism` 包名，可与官方客户端并存。使用原发布密钥时，构建前设置 `SMSATBOX_KEYSTORE`、`KEYSTORE_PASSWORD`、`KEY_ALIAS` 和 `KEY_PASSWORD`，发布版沿用 `com.smsatbox.app` 和既有登录配置。覆盖安装还要求版本序号高于设备上已安装的版本。

## 许可

移动端使用 [GPL-3.0](LICENSE)。Prism UI 由 chen08209 开发。原 SMSATBOX Android 启动图标来自仓库的 MIT 许可版本，见[仓库许可](../../LICENSE)。

主标签页的分页和快照淡化参考并改编自 GPL-3.0 的 [FlClash 首页实现](https://github.com/concord-net/FlClash/blob/3bd22c49e67c1ae805a6278d102bd317435ad844/lib/pages/home.dart)。

浮动顶栏使用 Prism 的页面布局和玻璃按钮，参考 [FlClash 顶栏实现](https://github.com/concord-net/FlClash/blob/3bd22c49e67c1ae805a6278d102bd317435ad844/lib/ui/scaffold/scaffold.dart#L615)。

刷新图标使用同一版本 FlClash 的 [描边图标](https://github.com/concord-net/FlClash/blob/3bd22c49e67c1ae805a6278d102bd317435ad844/lib/ui/icons/app_glyphs.dart#L292)。

「设置 → 关于」固定检查 [beibing173/smsatbox 的 GitHub 稳定版](https://github.com/beibing173/smsatbox/releases/latest)，也可在这里设置启动时自动检查。应用信息与列表分组参考 [FlClash 关于页](https://github.com/concord-net/FlClash/blob/3bd22c49e67c1ae805a6278d102bd317435ad844/lib/views/about.dart)。
