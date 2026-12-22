# ETW 逐进程流量只读 spike（2026-12-22）

> 并行轨道，**只读元数据**，不改 MemPilot 产品代码、不升版本、不发 Release。
> 工具：`tools/etw-traffic-spike.py`（纯标准库；8 个离线单测在 `tools/tests/test_etw_traffic_spike.py`）。
> 目标：验证 Windows ETW `Microsoft-Windows-Kernel-Network` 能否以可接受的开销拿到**逐进程收发字节**，
> 为「v0.81 网络二期是否产品化」提供证据。
>
> English summary: a read-only spike of ETW Kernel-Network over logman/tracerpt. Metadata-only
> (pid, size, addresses, ports; no payload) works with Administrator rights and zero lost events,
> and per-PID attribution is exact for some processes (e.g. a long-lived UDP sender). However,
> loopback traffic is not captured, and 5 MB TCP transfers (scp and a direct socket to
> compute-160) were **not** attributed to the sending PID while the proxy process carried most
> bytes - so per-process byte attribution is unreliable whenever a proxy/VPN/WFP layer is active.
> Recommendation: do not productize a byte ledger without an explicit attribution caveat;
> keep it off by default if it is ever built.

## 1. 环境（实测）

| 项 | 值 |
|---|---|
| 系统 | Windows 11 26200 系（`win32 10.0.26300 x64`），24 逻辑 CPU |
| 权限 | 当前进程 **Administrator = true**（`logman` 的 Kernel-Network 会话需要） |
| 工具 | `C:\WINDOWS\system32\logman.EXE`、`tracerpt.EXE` |
| Provider | `Microsoft-Windows-Kernel-Network` `{7DD42A49-5329-4832-8DFD-43D979153A88}`，Level 4（Informational） |
| Keyword | `KERNEL_NETWORK_KEYWORD_IPV4 0x10`、`KERNEL_NETWORK_KEYWORD_IPV6 0x20`、`.../Analytic 0x8000000000000000` |
| 采集方式 | `logman start <name> -p Microsoft-Windows-Kernel-Network 0x8000000000000030 0xff -o <etl> -ets` → `tracerpt ... -of XML` |

## 2. 事件口径（实测确认）

| Task | Event ID | 含义 | 处理 |
|---|---|---|---|
| TCPIP (10) | 10 | Data sent | 计入 `sentBytes` |
| TCPIP (10) | 11 | Data received | 计入 `receivedBytes` |
| TCPIP (10) | 18 | Protocol copied data on behalf of user | **跳过**：与 10/11 重复（一次 3 秒样本中 62,140 条 18 里 61,866 条有同 PID/size 的 10/11） |
| UDPIP (11) | 42 | transmitted | 计入 `sentBytes` |
| UDPIP (11) | 43 | received | 计入 `receivedBytes` |
| — | 12/13/15/16 | disconnect / reconnect 等 | 无字节，忽略 |

EventData 只含 `PID`、`size`、`saddr`/`daddr`、`sport`/`dport`、`seqnum`、`connid`——**没有载荷**。

## 3. 实测结果

### 3.1 带 5 MB scp + 短 UDP 的 15 秒窗口

- 22,488 条可计数字节事件，19,182 条跳过（18/其它），`sentBytes=74,560,960`、`receivedBytes=129,099,125`，
  **eventsLost=0**，ETL 4,923,392 B，15.19 s。
- 最大的进程是 `FlClashCore.exe`（sent 62.3 MB / recv 62.6 MB）与 `svchost.exe`（recv 62.3 MB）。
- **scp 的 5 MB 没有归到 scp/ssh 的 PID**。

### 3.2 长驻 UDP 发送器（50 × 1000 B）

- 发送器 PID `40580` 在报告中出现：`udpSentBytes=29,000`、29 个事件（窗口内 29 个包）——**逐 PID 归属正确**。
- 同窗口 `FlClashCore.exe` udp 155 B，另有 `vivoesService_x64.exe` 1,089 B 等。

### 3.3 loopback 5 MB HTTP 下载

- 本机 `python -m http.server` + 下载进程：下载进程**完全没有出现在 ETW 报告里**。
- 结论：loopback 流量不被 `Kernel-Network` 记录（或不计入网络接口路径）。

### 3.4 真实网卡 5 MB TCP 到 compute-160（临时 echo 端口）

- compute-160 的 echo 服务端确认收到 `server got 5,242,880` 字节。
- 本机发送进程 PID **没有出现在 ETW 报告里**；同窗口 top 是另一个已退出 PID 的 `recv 53 MB`
  （很可能是本会话自身的 API 流量，未进一步确认）。

## 4. 归属可靠性与边界

- **能拿到**：事件元数据、每事件字节数、PID、方向、协议、地址/端口；无载荷；`eventsLost=0`（本机负载下）。
- **可靠**：长驻、直接使用 socket 的进程（UDP 实测）以及代理/系统进程自身。
- **不可靠**：
  - loopback 不计入；
  - 经代理/VPN/TUN/WFP 重定向的 TCP（scp、直连 socket 都未归到发起 PID），字节被记到代理/系统进程；
  - 本机 FlClash 代理正在运行，这是最可能的解释；未做「关掉代理再测」的对照（会影响本会话的联网）。
- **含义**：ETW 给的是「网络栈视角的字节」，不等于「应用视角的字节」。在代理环境下做逐进程账本会误导用户。

## 5. 开销

- 15 秒窗口 ETL 约 0.9–6.2 MB（取决于负载），事件量数千到十余万，`eventsLost=0`。
- 未做精确 CPU 开销测量；`logman`/`tracerpt` 是系统自带工具，缓冲区默认。产品化若要常开需另行测量
  CPU/PPS 开销。

## 6. 权限与游戏/反作弊

- 需要 **Administrator**（当前 MemPilot 安装是 `asInvoker`，产品化必须显式提权或安装服务）。
- 本次探测时前台不是游戏进程（`abortedForGame=null`），**没有在游戏中采集**。
  「检测到游戏/全屏自动停」目前只是工具内的启发式（前台进程名）+ 单测覆盖，产品化必须接入
  MemPilot 现有的游戏/全屏分类（`ResidentEngine` 的 `GetForegroundWindow` 逻辑）。
- ETW 不是驱动、不注入、不挂钩、不读游戏内存；但反作弊兼容性无法保证，默认关闭是前提。

## 7. 结论与产品化建议

- **技术可行性：是**（元数据可得、无载荷、无丢失、系统自带工具即可）。
- **逐进程归属可信度：不足**（代理/VPN 环境失真、loopback 不计入、需管理员）。
- 建议：**不急于做独立的「逐进程流量账本」**。若产品化，形态应是：
  1. 默认关闭、显式开启并需管理员；
  2. 与现有连接归属结合展示，并明确标注「代理/VPN 下归属不可靠」；
  3. 游戏/全屏时自动停（复用现有分类）；
  4. 独立会话名、只订阅元数据、不落盘载荷；
  5. 先在「无代理」环境复测归属，再决定是否值得做。
- 若用户只想看「谁在占带宽」的近似值，现有连接/端点计数 + 代理进程自身的字节（本 spike 可读到）
  已经能回答一部分问题，且不需要管理员。

## 8. 复现

```powershell
python tools/etw-traffic-spike.py probe
python tools/etw-traffic-spike.py run --seconds 20 --out report.json
python tools/etw-traffic-spike.py stop      # 清理 MemPilotEtwSpike-* 残留
python -m unittest discover -s tools/tests -p "test_etw_traffic_spike.py"
```

## 9. 未验证

- 关掉代理/VPN 后同一 5 MB 传输是否归到发起 PID（会中断本会话联网，未做）。
- 游戏中/反作弊开启时的行为与开销。
- IPv6 真实流量（样本里只有少量 IPv6 UDP 事件）。
- 高 PPS（大流量下载）下的丢事件率与 CPU 占用。
