# SMSATBOX 架构规划

> 定稿时间：2026-12-04
> 状态：规划确定，M1 已完成，M3 待技术栈确认

---

## 一、总体形态

```
                    ┌─────────────────────────────┐
                    │   SMSATBOX Server (中心)     │
                    │   Docker: amd64 / arm64      │
                    │   FastAPI + SQLite           │
                    └──────────┬──────────────────┘
                               │ HTTP + WebSocket
              ┌────────────────┼────────────────┐
              │                │                │
      ┌───────▼──────┐ ┌───────▼──────┐ ┌──────▼───────┐
      │ Windows 完整端│ │ Linux 完整端 │ │  上报端(xN)   │
      │ 直连模组      │ │ 直连模组     │ │ 只上报        │
      │ Prism UI      │ │ Web 界面     │ │ 无界面        │
      │ 端口默认关    │ │ 端口默认开   │ │ 无端口        │
      └──────────────┘ └──────────────┘ └──────────────┘
```

## 二、四种运行形态

| 形态 | 直连模组 | 界面 | 开放端口 | 上报中心 |
| --- | --- | --- | --- | --- |
| **A. Windows 完整端** | ✅ | Flutter / Prism UI | ⚠️ 默认关，可手动开 | ✅ 可选 |
| **B. Linux 完整端** | ✅ | Web | ✅ 默认开 | ✅ 可选 |
| **C. Docker 服务端** | ❌ | Web | ✅ 默认开 | 它就是中心 |
| **D. 上报端** | ✅ | 无 | 无 | ✅ 必填 |

B 和 C 用**同一份代码**，区别只是跑在宿主机还是容器里。

## 三、已确认的决策

| 决策项 | 结论 |
| --- | --- |
| 中心服务端镜像 | **沿用现有 FastAPI** |
| 上报端 | **单独轻量程序** |
| Windows 端口 | **完整 API + Web** |
| 实施顺序 | 全部做，先 M1+M3 |
| **Linux/Docker 技术栈** | **C# / .NET 8**，框架依赖模式（用系统运行时，体积小） |

### 为什么选 C#

`SmsatBox.Core` 里已经有大量经过实测的代码，换语言等于全部重写：

| 已有模块 | 代码量 | 换语言的代价 |
| --- | --- | --- |
| AT 引擎（URC 死锁、'>' 提示符、回声抑制） | ~450 行 | 重写 + 重新踩坑 |
| PDU 编解码（中文/UCS2/长短信拼接） | ~550 行 | 重写 + 重新验证 |
| 来电态机（未接判定） | ~300 行 | 重写 |
| 四网识别 + APN | ~250 行 | 重写 |
| SQLite 存储 | ~400 行 | 重写 |

用 C# 这些直接复用，只需新写 Linux 入口和 Web 服务。

### 部署形态

- **框架依赖**：发布时不含运行时，依赖目标机已装 .NET 8 Runtime
- 体积：约 3 MB（对比自包含约 60 MB）
- 好处：更新只传业务代码
- 代价：目标机要有运行时（Linux 用包管理器装，Docker 用 runtime 基础镜像）

## 四、里程碑

| 阶段 | 内容 | 状态 |
| --- | --- | --- |
| **M1** | Docker 服务端双架构构建 | ✅ CI 已配 amd64+arm64 |
| **M2** | Linux 能直连模组 | ✅ SmsatBox.Daemon |
| **M3** | Daemon 内置 Web 服务（默认开） | ✅ 实测通过 |
| **M4** | Windows 加上报开关 + 端口开关 | ✅ 设置页已加 |
| **M5** | Daemon 打成 Docker 镜像 | ✅ Dockerfile + CI |
| **M6** | 上报端轻量程序 | ✅ SmsatBox.Reporter |

### 交付物清单

| 项目 | 路径 | 说明 |
| --- | --- | --- |
| 核心库 | `src/SmsatBox.Core/` | 跨平台，AT/PDU/存储/Web/服务端连接 |
| Windows 客户端 | `src/SmsatBox.Ui/` | Flutter / Prism UI，六页界面 |
| Windows 后台 | `src/SmsatBox.DesktopHost/` | .NET，复用模组、数据库和局域网服务 |
| Daemon | `src/SmsatBox.Daemon/` | Linux/Docker 端，模组 + Web |
| 上报端 | `src/SmsatBox.Reporter/` | 只上报，最小部署 |
| CLI | `src/SmsatBox.Cli/` | 命令行工具 |
| 中心服务端 | `server/` | FastAPI，Docker 部署 |
| Docker | `docker/` | Daemon 镜像与 compose |
| CI | `.github/workflows/` | 镜像构建、客户端发布 |

### 实测验证记录

| 项目 | 结果 |
| --- | --- |
| Daemon 连模组 | ✅ COM3 / ML307A / 中国联通 |
| Daemon Web API | ✅ HTTP 200，返回正确设备状态 |
| 手机访问地址 | ✅ `http://192.168.3.74:8899` |
| Reporter 连模组 | ✅ 就绪，上报目标已配置 |
| Linux 发布 | ✅ 约 2MB，原生库正确产出 |
| Docker 构建 | ⚠ 本机无 Docker，由 CI 验证 |

## 五、接口契约（已定，与技术栈无关）

上报端 → 中心：

```
POST /api/v1/device/report      设备状态
POST /api/v1/device/messages    消息上报
GET  /api/v1/device/commands    拉取下行指令
```

Header：`X-Device-Token: <设备令牌>`

中心 → 客户端：

```
WebSocket /ws                    实时推送
GET  /api/v1/messages            历史消息
GET  /api/v1/devices             设备列表
```

这套接口**现有 server 已经实现**，不用改。

## 六、安全要求

| 项 | 要求 |
| --- | --- |
| 设备鉴权 | Device-Token，一设备一令牌 |
| 用户鉴权 | JWT + RBAC（现有） |
| Windows 端口 | 开启时必须设访问口令 |
| 上报端 | 密钥写在配置里，不硬编码 |

## 七、待定事项

1. **Linux/Docker 端技术栈** —— 等用户决定
   - 选项：C#/.NET 8（能复用 SmsatBox.Core）/ Python（和 server 一致）/ Go（最轻量）
   - 影响：决定 M2 起的全部工作量

2. **arm64 是否现在就做** —— 用户说「后续选项」，但 CI 已支持，实际不额外花成本

3. **上报端形态** —— 已定：单独程序
