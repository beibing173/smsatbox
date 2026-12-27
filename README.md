# SMSATBOX

> 直连 ML307A-DSLN 4G 模组的短信 / 未接来电管理工具
> 不经过任何中转服务器，插上模组就能用

**[下载最新版](https://github.com/beibing173/smsatbox/releases/latest)** ·
**[使用说明](docs/使用说明.md)** ·
**[架构规划](docs/ARCHITECTURE.md)**

---

## 这是什么

一个 Windows / Linux 程序，直接通过 AT 命令驱动 4G 模组，收发短信、记录未接来电。

**和旧版的区别**：不再需要 ESP32 硬件，也不再依赖云端中转。电脑插上模组就能用。

| | 旧版（v1.x） | 现在（v3.x） |
| --- | --- | --- |
| 硬件 | ESP32 + 模组 | **只要模组** |
| 中转 | 必须部署云端 | **可选**，不配就是纯本地 |
| 费用 | 要服务器 | **零** |

---

## 四种用法

| 形态 | 直连模组 | 界面 | 手机能看 | 适合 |
| --- | --- | --- | --- | --- |
| **Windows 端** | ✅ | 桌面窗口 | 可选开局域网 | 个人电脑 |
| **Linux 端** | ✅ | Web 页面 | ✅ 默认开 | 小主机 / 树莓派 |
| **Docker 服务端** | ❌ | Web 页面 | ✅ | 多设备汇总 |
| **上报端** | ✅ | 无 | 靠中心 | 低配设备长挂 |

---

## 快速开始

### Windows

选择 x64 或 ARM64 安装包，也可以下载对应的 `smsatbox-windows-*.zip`，解压后双击 `SMSATBOX.exe`。

程序会自动识别模组并连接。看到「已连接」就可以用了。

桌面端使用 Flutter 和 Prism UI，构建见 [Windows 开发说明](src/SmsatBox.Ui/README.md)。

### Android

Android 客户端使用 Flutter 和 [Prism UI](https://github.com/chen08209/prism_ui)。
在客户端填写中心服务端地址并用账号密码或访问令牌登录，也可以连接启用了局域网访问的 Windows/Linux 服务端。

移动端源码在 `src/SmsatBox.Mobile/`。构建和签名见 [Android 开发说明](src/SmsatBox.Mobile/README.md)。

### Linux

```bash
tar -xzf smsatbox-linux-*.tar.gz
cd smsatbox-linux-*
sudo usermod -aG dialout $USER    # 串口权限，重新登录生效
./smsatbox --port /dev/ttyUSB0 --web-port 8899 --web-code 你的口令
```

手机同 WiFi 打开 `http://<本机IP>:8899`。

### Docker（中心服务端）

```bash
docker run -d --name smsatbox-server --restart unless-stopped \
  -p 8080:8080 \
  -e ADMIN_PASSWORD='换成强密码' \
  -e SECRET_KEY="$(openssl rand -base64 48)" \
  -v smsatbox-data:/data \
  beibing173/smsatbox-server:latest
```

浏览器打开 `http://<服务器IP>:8080`，默认 `admin`。

支持 `linux/amd64` 和 `linux/arm64`。

---

## 功能

| 功能 | 状态 |
| --- | --- |
| 中文短信收发 | ✅ 实测通过 |
| 长短信自动分段拼接 | ✅ 实测通过 |
| 未接来电判定 | ✅ 区分未接/已接/取消/拒接 |
| 验证码自动提取 | ✅ 一点即复制 |
| 四网识别 | ✅ 移动/联通/电信/广电 |
| 通讯录与号码归属 | ✅ |
| eSIM 检测 | ✅ 支持 eUICC 检测 |
| 主题跟随系统 | ✅ 深浅色自动切换 |
| 局域网访问 | ✅ 手机浏览器看短信 |
| 多服务端上报 | ✅ 自建 / 涂鸦 / Webhook |
| 发短信 | ✅ |

---

## 项目结构

```
src/
  SmsatBox.Core/       跨平台核心库（AT 引擎、PDU 编解码、存储、上报）
  SmsatBox.Ui/         Windows 桌面端（Flutter / Prism UI）
  SmsatBox.DesktopHost/ Windows 桌面后台（.NET）
  SmsatBox.Mobile/     Android 客户端（Flutter / Prism UI）
  SmsatBox.Daemon/     Linux / Docker 端（模组 + Web）
  SmsatBox.Reporter/   上报端（只上报）
  SmsatBox.Cli/        命令行工具
server/                中心服务端（FastAPI，可选部署）
docker/                Docker 镜像与 compose
docs/                  文档
tests/                 自动化测试
legacy/                旧架构存档（ESP32 / 旧 Windows）
```

---

## 架构

```
                    ┌─────────────────────────────┐
                    │   中心服务端（可选）          │
                    │   Docker · FastAPI          │
                    └──────────┬──────────────────┘
                               │
              ┌────────────────┼────────────────┐
              │                │                │
      ┌───────▼──────┐ ┌───────▼──────┐ ┌──────▼───────┐
      │ Windows 端   │ │  Linux 端    │ │   上报端      │
      │ 直连模组     │ │  直连模组    │ │  直连模组     │
      │ 桌面界面     │ │  Web 界面    │ │  只上报       │
      │ 端口默认关   │ │  端口默认开  │ │  无端口       │
      └──────────────┘ └──────────────┘ └──────────────┘
                              ↑
                        ML307A 模组
```

中心服务端是可选的。短信和来电可以保存在本机，也可以配置上报。

---

## 技术栈

| 部分 | 技术 |
| --- | --- |
| 核心库 | C# / .NET 8（跨平台，不依赖 Windows API） |
| Windows 端 | Flutter / Prism UI + .NET 8 桌面后台 |
| Linux / Docker 端 | .NET 8 控制台 + 内置 HTTP 服务 |
| 中心服务端 | Python / FastAPI + SQLite |

选 C# 的原因：AT 引擎、PDU 编解码这些踩过坑的逻辑，三端可以完全复用同一份代码。

---

## 硬件

**ML307A-DSLN**（中国移动物联模组），USB 转串口。

已验证：

```
型号     ML307A
厂商     ML307A-DSLN-MTSH1S00
IMEI     ***
短信     ✓ 实测收发
语音     ✓ 支持（取决于卡）
eSIM     ✗ 需 eUICC 卡，本卡不支持
STK      ✗ 固件不开放 AT 接口
```

其他 AT 兼容模组大概率能用，但没实测过。

---

## 开发

```bash
# 构建
dotnet build -c Release

# 跑测试（不需要硬件）
dotnet run --project tests/SmsatBox.Test -c Release -- --no-hw

# 连硬件跑
dotnet run --project tests/SmsatBox.Test -c Release
```

---

## 已知限制

- **STK 用不了**：ML307A 的 AT 固件不开放 STK 接口，18 条指令实测全部返回 ERROR，官方手册也无相关章节。这是模组限制，不是软件问题。
- **eSIM 需要 eUICC 卡**：普通 USIM 卡没有 ISD-R 应用，读不到。换 eSIM 卡可用。
- **涂鸦云对接受限**：涂鸦的「自定义功能不支持第三方云对接」，短信盒子属于非标准品类，只能自定义功能，所以云 API 上报走不通。用自建服务端或 Webhook 代替。
- **多设备未实测**：只有一块模组，多设备场景代码支持但没实机验证。

---

## 旧版本

`legacy/` 目录存放旧架构代码（ESP32 硬件端 + 旧 Windows 客户端），仅作存档，不再维护。

如果你需要旧版，可以从 [Releases](https://github.com/beibing173/smsatbox/releases) 下载历史版本。

---

## 许可证

核心和服务端使用 [MIT](LICENSE)。Prism UI [Windows 桌面端](src/SmsatBox.Ui/LICENSE)和 [Android 客户端](src/SmsatBox.Mobile/LICENSE)使用 GPL-3.0。

`drivers/` 下的模组驱动与官方文档版权归中移物联网所有，不适用 MIT 许可。
详见 [THIRD-PARTY.md](THIRD-PARTY.md)。
