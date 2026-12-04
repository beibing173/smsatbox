# ML307A 驱动与文档

中国移动 ML307A-DSLN 4G 模组的 Windows 驱动和官方技术资料。

> 这些文件由中移物联网（China Mobile OneMO）提供，版权归其所有。
> 此处仅作硬件驱动与技术参考用途分发，**不适用本项目的 MIT 许可证**。

---

## 目录

```
drivers/
├─ windows/          Windows 驱动与安装程序
│   ├─ DrvInstaller_x64.exe     64 位安装程序（推荐）
│   ├─ DrvInstaller.exe         32 位安装程序
│   ├─ Drv/                     驱动文件（Win10 / WinUSB）
│   └─ ML307系列 Windows驱动.zip  原始压缩包
└─ docs/             官方技术文档
    ├─ ML307系列 USB网卡 硬件使用手册 V1.0.pdf
    ├─ ML307A-Linux拨号上网手册.pdf
    ├─ ML307A_Android_RIL_驱动开发手册.pdf
    └─ ML307A通用协议资料.zip
```

---

## Windows 安装

### 方法一：一键安装（推荐）

1. 插好模组
2. 进入 `windows/`，右键 `DrvInstaller_x64.exe` → **以管理员身份运行**
3. 按提示下一步
4. 打开设备管理器，看「端口(COM 和 LPT)」下是否出现 `ASR Modem Device (COMx)`

### 方法二：手动指定 INF

如果一键安装后还有设备带黄色感叹号：

1. 设备管理器 → 找到感叹号设备 → 右键 **更新驱动程序**
2. **浏览我的电脑以查找驱动程序**
3. 指向 `windows/Drv/` 目录
4. 勾选「包括子文件夹」

### 方法三：命令行批量安装

管理员 PowerShell 里：

```powershell
cd drivers\windows\Drv
Get-ChildItem -Recurse -Filter *.inf | ForEach-Object {
    pnputil /add-driver $_.FullName /install
}
```

### 验证

```powershell
# 查看串口设备
Get-PnpDevice -Class Ports | Format-Table FriendlyName, Status

# 应该看到类似：
# ASR Modem Device (COM3)    OK
```

---

## 已知情况

### 会有一个设备始终报错

安装完驱动后，设备管理器里可能显示：

```
ASR Modem Device (COM3)                    OK
ML307A Composite Device (MI_03)            错误 代码 28
```

**这是正常的。** `MI_03` 那个接口是模组的某个复合接口，厂商的 INF 文件里
根本没有声明它，所以装不上驱动。不影响短信、来电、拨号任何功能。

如果你介意，可以在设备管理器里禁用它，不影响使用。

### Linux 不需要装驱动

Linux 内核自带 `option` / `qmi_wwan` 驱动，插上就能看到：

```bash
ls -l /dev/ttyUSB*
# /dev/ttyUSB0  /dev/ttyUSB1  /dev/ttyUSB2
```

短信走 AT 命令，用 `ttyUSB*` 中支持 AT 的那个（通常是第一个）。

**串口权限**：

```bash
sudo usermod -aG dialout $USER
# 重新登录后生效
```

---

## 文档说明

| 文档 | 内容 |
| --- | --- |
| **硬件使用手册** | 引脚定义、供电要求、USB 接口说明 |
| **Linux 拨号上网手册** | PPP / NDIS 拨号配置 |
| **Android RIL 驱动开发手册** | 安卓 RIL 层对接 |
| **通用协议资料** | AT 命令手册、TCP/UDP 透传、MQTT、HTTP 等应用协议 |

### AT 命令手册在哪

在 `docs/ML307A通用协议资料.zip` 里，解压后有：

- 基础 AT 命令手册
- 扩展 AT 命令手册
- TCP/UDP、MQTT、HTTP、FTP 等应用层协议

本项目用到的核心命令：

```
AT                 握手
ATI                模组型号
AT+CGSN            IMEI
AT+CIMI            IMSI
AT+CCID            ICCID
AT+CSQ             信号强度
AT+CREG?           网络注册状态
AT+CMGF=0          PDU 模式
AT+CMGS            发短信
AT+CMGR            读短信
AT+CMGD            删短信
AT+CLCC            当前通话列表
AT+CRSM            读写 SIM 卡文件（eSIM 检测用）
```

---

## 授权提示

这些驱动和文档的版权属于中移物联网。本项目只是把官方公开提供的资料
整理到一起方便用户，**不声称对其拥有任何权利**。

如需最新版本，建议去官方渠道获取：
- 中移物联网开放平台：<https://iot.10086.cn/>
- OneMO 官网

如果版权方要求移除，请联系仓库维护者。
