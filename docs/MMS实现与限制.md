# MMS 彩信实现说明与已知限制

> 实现时间：2026-12-05
> 状态：协议栈完成，85/85 单元测试通过，**未对真实 MMSC 联调**

---

## 一、为什么自己实现

实测确认 ML307A **没有** MMS 专用 AT 命令：
```
AT+MMSCFG?   → ERROR
AT+MMSSEND?  → ERROR
```

但它有完整的 HTTP 栈（`AT+MHTTP*`），实测成功请求百度。
所以彩信只能自己做协议栈：

```
WAP PUSH 通知（短信）
    ↓ 解析
MMSC URL
    ↓ AT+MHTTP 下载
WAP binary multipart / 标准 MIME
    ↓ 解析
文本 + 图片 + 音视频
```

---

## 二、代码结构

```
src/SmsatBox.Core/Mms/   （约 6000 行）
├─ WapTokens.cs        字段 token 表（0x83 = X-Mms-Content-Location 等）
├─ MmsPdu.cs           WSP 原语读写（Uint / Value-length / Text-string / Content-Type）
├─ MhttpClient.cs      AT+MHTTP* 封装 + 异步 URC 状态机
├─ WapPushParser.cs    从 UDH 2948 端口提取通知，解析 m-notification-ind
├─ MimeParser.cs       WAP 二进制 multipart 和标准 MIME 两种都支持
├─ SmilParser.cs       SMIL 布局（用正则而非 XML 解析器，因为真实 SMIL 常不合法）
├─ JpegCodec.cs        JPEG 解码 + 双线性缩放
├─ JpegEncoder.cs      JPEG 重编码
├─ JpegPrimitives.cs   JPEG 基础结构
├─ MmsComposer.cs      组装发送用的 PDU（含 SelfCheck 往返验证）
└─ MmsService.cs       编排：DownloadAsync / SendAsync
```

---

## 三、⚠ 三个必须知道的限制

### 限制 1：从未对真实 MMSC 联调

**所有验证都是往返测试（自己组包 → 自己解包）。**

这意味着：
- 字段编码在内部是自洽的
- 但**是否符合运营商网关的实际要求，未经验证**

首次真机测试如果发送被拒绝，**优先怀疑**：
1. part-level `Content-ID=0xC0` 的格式
2. part-level 复用 `0x83`（Content-Location）是否被网关接受

### 限制 2：发送体积上限 8192 字节

`AT+MHTTPCONTENT` 是逐次累积写入的，模组有单次命令长度限制。
实测找不到绕过方法。

**实际影响**：
- 只能发纯文本彩信
- 或一张压缩后的缩略图（JPEG 质量 85，最长边 1024）
- 超过 8192 字节直接返回错误，**不截断**

接收方向不受此限制（走 `AT+MHTTPREAD` 分段读）。

### 限制 3：数据必须走 HEX 传输

**这是最容易被后续开发者忽略的一点。**

`AtChannel` 按 `\n` 分割响应行。如果彩信二进制体按 ASCII 直接传，
任何包含 `0x0A` 的字节都会把消息切断，数据彻底损坏。

所以 `MhttpClient` 里所有二进制数据**一律转成 HEX 字符串**再走 AT 命令。
带来的代价：传输体积翻倍（8192 字节上限实际只能传 4096 字节原始数据）。

---

## 四、未实现的功能

| 功能 | 说明 |
| --- | --- |
| 音视频转码 | 只做附件存盘，不转码不播放 |
| 送达报告 | m-delivery-ind 未处理 |
| m-retrieve-conf | 接收确认回执未发 |
| 已读回执 | m-read-orig-ind 未实现 |

这些不影响基本收发，属于增强功能。

---

## 五、配置要求

### MMSC 地址（必须用户配置）

三网网关完全不同，不能猜：

```
中国移动   http://mmsc.monternet.com
中国联通   http://mmsc.myuni.com.cn
中国电信   http://mmsc.vnet.mobi
```

配置位置：`AppSettings.MmscUrl`

### APN

彩信通常走**独立 APN**，和上网 APN 不同：

```
移动  cmwap
联通  3gwap
电信  ctwap
```

这部分属于网络侧配置，当前版本的 `ApnManager` 可以写 APN，
但**尚未实现「上网 APN + 彩信 APN 双上下文并存」的逻辑**。

真机联调前需要补这块。

---

## 六、测试方法

```bash
# 协议栈单元测试（不需要硬件）
cd runs/jpegtest
dotnet run -c Release
```

85 项断言覆盖：
- WSP 原语编解码
- WAP PUSH 解析
- MIME multipart 解析
- SMIL 解析
- JPEG 编解码（与 Pillow 对比验证）
- PDU 组装与 SelfCheck

---

## 七、真机联调清单

已知硬件条件（见 `阶段0-硬件探测报告.md`）：
- HTTP 栈可用 ✓
- 网络已激活（IP 10.173.5.127）✓
- 需要配置 MMSC 和彩信 APN

联调步骤建议：

1. 先用 `AT+MHTTPCREATE` + `AT+MHTTPREQUEST` 手动访问一个普通 HTTP 网站，
   确认网络路径通（已实测可行）
2. 配置彩信 APN（`AT+CGDCONT` 写入 cid=3 之类）
3. 发一条彩信给自己，观察 MMSC 返回的 HTTP 状态码
4. 如果 4xx，抓取完整响应体，对比运营商 MMSC 的规范

**第 3 步是整个联调的关键**，目前完全未验证。
