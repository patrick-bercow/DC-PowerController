# 1.5 WiFi 无线控制模块

## 结论：不能直接连接模块，要让模块来连接我们

部分 RD60xx 包装型号（带 **W** 后缀，或自行加装原厂 WiFi 小板）支持 WiFi。原厂模块是一个 **TCP 客户端**，不是服务器：配网后，它主动连接它被配置的“Server IP”的 **TCP 8080** 端口，然后在 TCP 连接上透明传输与 USB/串口相同的 **Modbus RTU 字节帧**（没有 MBAP、没有长度前缀）。

因此电脑不能像普通网络设备那样直接 `connect` 到电源的 IP。正确流程：

1. 电脑运行一个 TCP 8080 监听器；
2. 模块启动后连入这个监听器；
3. 电脑在同一 socket 上发收原来的 Modbus RTU 请求/响应。

1.5 在 `Riden.Core` 新增 `WifiServerTransport`：监听 `0.0.0.0:8080`，接受第一个模块连接，实现与 `SerialPortTransport` 相同的 `ISerialTransport` 接口。之后连接、身份识别、轮询、设定、输出、安全护栏、会话、分析、电池体检都复用 1.2–1.4 的同一套代码，没有第二条控制逻辑。

## 使用方法

### 一次性准备（设备与 WiFi）

1. 确认电源是 W 版或确实装有原厂 WiFi 小板。模块只支持 **2.4GHz WiFi**，不要用 5GHz / 11AC。
2. 用原厂工具/设备流程完成一次 WiFi 配网，把模块的 **Server IP** 指向运行本程序的电脑的局域网 IPv4。原厂 `WifiNetWorkWindow` 使用 ESP-Touch；本版本没有重做 WiFi 配网。
3. 在电源面板进入 **Communication Interface**，选择 **WiFi**，退出保存。通信接口一次只能选一种：**选 WiFi 后 USB 串口不再通信，反之亦然**。切换后需要重启设备；启动时屏幕会显示 Server IP / WiFi 状态。

### 用本软件连接

1. 关闭原厂软件或至少断开它的 WiFi 连接（同一个 8080 端口不能被两个监听器占用）。
2. 打开 DC Power Controller，在“运行总览”的连接卡片点击 **连接 WiFi 模块**。程序会监听本机 TCP 8080，最多等待 **30 秒**。
3. 按需要重启 / 上电 RD6012P。模块应自动连入；成功后顶部显示 **WiFi 设备在线**，左下状态显示 `WiFi · RD6012P`。
4. 连接成功后与 USB 模式完全一样：运行总览、输出程序、配置库、安全护栏、会话、分析和电池体检都可用。超过 30 秒没有连接时会显示排查清单，重新点击即可再次监听。

```
设备菜单 Communication Interface = WiFi（保存） → 重启设备
        │
        └── 原厂 WiFi 模块作为 TCP client ──→ 本机 0.0.0.0:8080
                                                    │
                                      WifiServerTransport（原始 Modbus RTU）
                                                    │
                                             现有 RidenClient / 安全护栏 / …
```

## 排查清单

点击“连接 WiFi 模块”后一直超时，按顺序确认：

- **机型/模块**：非 W 版且没有加装 WiFi 小板时没有 WiFi 功能。需要单独购买/安装兼容小板，确认接触和供电；不要在通电时插拔 WiFi 模块。
- **设备菜单**：`Communication Interface` 必须是 **WiFi**，退出保存后重启。USB 模式下模块不会建立控制连接，USB 串口仍可正常通信。
- **同网段**：设备与电脑在同一局域网、没有 AP isolation/访客隔离；模块只支持 2.4GHz，路由器 WMM 可尝试关闭。
- **Server IP**：设备屏幕显示的 Server IP 必须指向运行本程序的电脑的局域网 IPv4。本软件连接卡片会列出候选本机 IPv4。若此前指向手机/其他电脑，需要先重新配网，或在设备菜单修改 Server IP。
- **防火墙**：Windows Defender 防火墙必须允许本程序 TCP 8080 入站；当前网络配置若为“公用”而规则只允许“专用”，连接会被静默丢弃。可将对应 Wi-Fi 网络设为“专用”或新增允许的入站规则（需要管理员权限；本软件不会绕过防火墙）。
- **端口占用**：8080 被原厂工具或其它程序监听时，本软件会提示无法监听；关闭占用者后再试。`Get-NetTCPConnection -LocalPort 8080` 可查看占用。
- **模块何时发起连接**：WiFi 模块可能只在启动时尝试连接 Server IP。先点“连接 WiFi 模块”开始监听，再重启设备，通常更容易成功。
- **失败后重试**：若连接中断，本软件会关闭监听 socket；设备可能需要重新上电或重试。再次点连接即可。

当前开发机验证时，设备使用 USB 通信，直接被动监听 18266/UDP 与 8080/TCP 25 秒没有收到 WiFi 模块数据；同时本机 Wi-Fi 网络配置为 Public 且未发现 8080 的入站防火墙放行规则。因此本次 **无法确认 WiFi 模块已经完成配网并处于 WiFi 模式**。需要按上面步骤切换设备接口、允许防火墙后再做真机 WiFi 验证。

## 协议与实现细节

- `WifiServerTransport.Open()` 在 `0.0.0.0:8080` 监听并等待模块连入；接受后关闭 listener，保留已连接的 socket。`RemoteAddress` 记录模块来源 IP（显示在日志/状态栏）。
- `Read()` 把无数据（Socket ReceiveTimeout）转换成返回 0，供 `RidenClient.ReadFrame` 按原有超时/重试逻辑处理；TCP 断开转换成 `IOException`，进入 3 次轮询失败流程并尝试看门狗关闭输出（若无法送达会明确提示）。
- `Write()` 保证整帧发送；`DiscardBuffers()` 清空已到达的残留字节；`Close()` 同时关闭连接和监听 socket，端口立即释放。
- 传输层不解析字节，不做二次封装。`RidenClient.Connect` 原有的文本探测 `queryd\r\n` 在该字节流上保留，正常固件会忽略；随后沿用原握手、亮度读取和 1Hz 轮询。
- 无线链路的 baud 参数没有实际意义；UI 仍以 115200 传入以复用原日志接口。
- 这是**局域网明文协议**，没有认证或加密；IPC/上位机协议本身只依赖地址与功能码。请只在可信的隔离局域网内使用，绝对不要把 8080 映射到公网。接受来自局域网任意主机的 TCP 连接后，只有通过正确的设备地址与 CRC 握手才会进入控制状态。

## 证据来源与验证边界

- 原厂 `RidenPowerSupply v1.0.0.19`：`MainWindow` 的 `JoO6JXP4Zy` 在本地监听 TCP 8080、`ClientAccepted` 接收设备连接并把连接加入 `DDR26NPpc9`；`SendPortData` 在 WiFi 模式把同一 Modbus 帧发送到连接 socket（没有额外封装）。原程序 `WifiNetWorkWindow` 负责 ESP-Touch 配网。
- 社区文档：[wildekek/rdtech-firmware-unisoft wiki — How to Connect with WiFi](https://github.com/wildekek/rdtech-firmware-unisoft/wiki/19-how-to-connect-with-wifi)；[acc15/riden — WiFi](https://pypi.org/project/riden/)（说明原厂 WiFi 模块是 TCP client、连接 server 8080、使用原始 Modbus RTU）。
- 本版本的自动验证：`WifiTransportTests` 3 项——回环 `SimulatedWifiModule` 连入真实 TCP 监听，完成握手、身份、批量写入和状态读取；8080 被占用时给出明确错误；没有模块时按超时给出排查提示。核心测试总数 **40**。
- 离屏 WPF harness 用真实的 `MainViewModel.ConnectWifiAsync()` + 本地回环模块验证页面显示 `WiFi 设备在线` / `WiFi · RD6012P`，并生成 `docs/screenshots/wifi-connected.png`。
- **未完成**：真实 WiFi 模块/电源的 WiFi 真机连接。需要用户将设备 `Communication Interface` 切换为 WiFi、重启、让模块的 Server IP 指向本机并允许 Windows 防火墙入站。首次实机验证前，请不要把本模块宣传为“已在 WiFi 上验证”。

## 仍未实现

- ESP-Touch / 原厂智能配网流程（`WifiNetWorkWindow`、UDP 18266 接收设备 IP、UDP 7001 等编码细节）没有重做；1.5 只实现已完成配网模块的 TCP 控制接入。
- 同一 PC 同时桥接多个模块、按来源 IP 路由到多个电源：当前一次只接受一个模块连接；重新连接需要关掉已有连接。原厂程序支持多 socket，本版本不声称多机 WiFi 管理。
- BLE / RS485 无线变体未在此功能内实现。
