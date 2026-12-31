<div align="center">

<img src="docs/assets/app-icon.png" width="96" />

**中文** · [English](README.en.md)

# 🚀 NetSpeedTest

**Windows 桌面端网络测速工具 · 专业级 · 开源免费**

[![CI](https://github.com/lingyingaojue/NetSpeedTest/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/lingyingaojue/NetSpeedTest/actions/workflows/ci.yml)
[![Release](https://img.shields.io/badge/release-v1.4.6-green?style=flat-square)](https://github.com/lingyingaojue/NetSpeedTest/releases)
[![License](https://img.shields.io/badge/license-MIT-blue?style=flat-square)](LICENSE)
[![Platform](https://img.shields.io/badge/platform-Windows-0078D6?style=flat-square&logo=windows)](https://github.com/lingyingaojue/NetSpeedTest)
[![.NET](https://img.shields.io/badge/.NET-8-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com)
[![Downloads](https://img.shields.io/github/downloads/lingyingaojue/NetSpeedTest/total?style=flat-square&color=blue)](https://github.com/lingyingaojue/NetSpeedTest/releases)
[![Stars](https://img.shields.io/github/stars/lingyingaojue/NetSpeedTest?style=flat-square&color=yellow)](https://github.com/lingyingaojue/NetSpeedTest/stargazers)
[![AI-DeepSeek](https://img.shields.io/badge/AI-DeepSeek-4D6BFE?style=flat-square)](https://www.deepseek.com)

[下载](#-下载) · [官网](https://lingyingaojue.github.io/NetSpeedTest/) · [工具箱](#-网络工具箱) · [更新日志](#-更新日志)

</div>

![主界面](docs/assets/screenshot.png)

> 界面预览（v1.4.6 正式版截图）：左侧内嵌页导航、旧版自绘标题栏与实时速率曲线。WPF UI 主界面焕新仍是试点，尚未替换此图。

## 📖 目录

- [✨ 核心特性](#-核心特性)
- [🖼️ 界面预览](#️-界面预览)
- [🌐 Web 控制台与 REST API](#-web-控制台与-rest-api)
- [🧰 网络工具箱](#-网络工具箱)
- [⌨️ 快捷键与参数](#️-快捷键与参数)
- [🗂️ 数据与配置文件](#️-数据与配置文件)
- [🏗️ 技术架构](#️-技术架构)
- [🚀 快速开始](#-快速开始)
- [📥 下载](#-下载)
- [📝 更新日志](#-更新日志)
- [❓ 常见问题](#-常见问题)
- [🤝 参与贡献](#-参与贡献)
- [🤖 开发方式与 AI 协作](#-开发方式与-ai-协作)
- [💬 反馈与联系](#-反馈与联系)
- [📄 许可证](#-许可证)

## ✨ 核心特性

### 智能测速引擎

- **128 线程并发 HTTP GET / POST**，自适应模式最高 1024
- **URL 轮转调度 + 健康度评分**，失败节点自动冷却降权
- **掉速紧急补偿**：自动加线程并修正结果
- **跳过爬坡取均值 + 3 秒滑动窗口去毛刺**
- **渐变启动**，避免瞬间占满带宽

### 多网卡并行测速

- **勾选多张网卡同时测速**，各自绑定源 IP
- **默认优先选中带默认网关的网卡**
- **下载 / 上传曲线支持「合计 / 单网卡」切换**
- **单卡失败不影响其余网卡出结果**
- **虚拟网卡默认过滤**，可在设置中放行

### 全链路延迟探测

- **每张网卡独立探测**，首次并行尝试 ICMP、UDP 和 TCP 443/80
- **延迟按周期采样**，连续 3 次失败后清空实时值并重选探测方式
- **抖动**：同一网卡相邻有效往返时间的平均绝对差
- **丢包探测**每批错开发送 5 包，优先 ICMP，不可测时改用 UDP
- **丢包率按实际收发数计算**，目标从未响应时显示 -- 而非 100%

### NIC 级精准计量

- **基于 IPv4Statistics 差分计算**，排除 HTTP 协议开销
- **Kbps / Mbps / Gbps 自动切换**
- **LiveCharts2 双折线图**，200 ms 采样、500 点滑动窗口
- **每网卡 9 项详情信息卡 + 活跃线程计数**
- **下载 / 上传图表可拖拽分割线**，模式切换带过渡动画

### 专业交互体验

- **WPF UI Fluent 标题栏 + 侧边栏内嵌页**，测速中禁用页面切换（主界面为试点）
- **深 / 浅主题与中英双语即时切换并持久化**
- **系统托盘驻留**、状态联动与气泡通知
- **GitHub OTA 在线升级**，启动自动检查
- **快捷键** Enter / Esc / Ctrl+D / Ctrl+U / Ctrl+B

### 历史与配置管理

- **SQLite 持久化历史**，分页、统计栏与 CSV 导出
- **8 个内置 CDN 节点**，自定义配置导入 / 导出（兼容 HBCS）
- **设置原子写入**，异常中断不丢配置
- **内置 Web 服务器 + REST API 远程控制**
- **多网卡导出**包含聚合结果、每卡明细与 BatchId

## 🖼️ 界面预览

![设置页](docs/assets/screenshots/settings.png)

> 设置页：并发线程、测速时长与补偿参数逐项可调；浅色主题、内嵌页与 Web 控制台沿用同一套设计语言。

- 深色 / 浅色主题即时切换并持久化，配色与官网同源
- 历史、配置、设置、Web 服务器、更多、协议、关于均为侧边栏内嵌页
- Web 控制台适配桌面与手机浏览器，实时查看速率曲线与历史记录

## 🌐 Web 控制台与 REST API

开启内置 Web 服务后，手机或同网段电脑可以通过浏览器查看和控制测速。系统无法初始化 HTTP.sys 时，程序会自动改用 Kestrel，仍遵循原有的局域网访问设置。自包含版无需另装运行时。

| 能力 | 说明 |
|:--|:--|
| 🖥️ **Web 控制台** | 访问 `http://<本机IP>:8080` 实时查看速率曲线、网卡状态与历史记录 |
| 🔀 **端口自动避让** | 默认端口被占用时自动顺延探测可用端口，实际端口持久化并在界面回显 |
| ⚙️ **自定义端口** | 支持在 Web 服务器页指定固定端口（1024 – 65535） |
| 🔐 **会话令牌** | 非回环写操作必须携带启动时随机生成的 `X-NST-Token`（256 位），回环访问免令牌 |
| 🛡️ **同网段访问控制（ACL）** | 按本机网卡网段生成访问清单，仅允许同网段设备访问，其他来源返回 403 |
| 🔒 **安全响应头** | 全量响应附带 `X-Content-Type-Options: nosniff`、`X-Frame-Options: DENY` 与 `Referrer-Policy: no-referrer` |
| 🚫 **SSRF 防护** | 关闭自动重定向并逐跳校验（最多 3 跳），拦截回环 / 私网 / 保留网段 / CGNAT / 组播 / IPv6 私有地址，目标端口限定 80 / 443 |
| 📄 **可改页面** | 页面位于 exe 同目录 `wwwroot\index.html`，可直接修改无需重新编译，发布版内嵌兜底副本 |

### REST API

| 方法 | 路径 | 说明 |
|:--|:--|:--|
| `GET` | `/api/status` | 测速状态、实时速率与当前端口 |
| `GET` | `/api/adapters` | 网卡列表与选中状态 |
| `POST` | `/api/adapters/select` | 切换参与测速的网卡 |
| `GET` | `/api/profiles` | 读取测速配置列表 |
| `POST` | `/api/profiles` | 新增或保存测速配置 |
| `GET` | `/api/history` | 分页读取历史记录（`?page=&pageSize=`） |
| `DELETE` | `/api/history` | 清除历史记录 |
| `GET` | `/api/settings` | 读取当前测速参数 |
| `POST` | `/api/settings` | 写入测速参数（并发写安全、原子落盘） |
| `POST` | `/api/test/start` | 开始测速（进入运行态后才返回 200，重复调用返回 409） |
| `POST` | `/api/test/stop` | 停止测速（准备阶段同样可取消） |
| `GET` | `/api/server` | 服务器端口、局域网状态与网卡网段绑定 |

> 所有接口对 UI 线程等待统一带 **2 秒超时**（超时返回 503 而不是一直挂起），单请求另带 30 秒请求级超时；错误信息对外脱敏，请求体上限 256 KB。

## 🧰 网络工具箱

内置 **18 种专业网络诊断工具**，一个窗口覆盖日常排查——程序里的 <b>18 合 1 工具箱</b>。

| 工具 | 说明 |
|:--|:--|
| 🏓 **Ping** | ICMP 连通性测试，自定义目标与次数，输出逐包 RTT 与 TTL |
| 🌐 **DNS 查询** | 域名 A / AAAA 地址解析，含耗时与地址族 |
| 📡 **HTTP 请求** | HEAD 请求探测，输出状态码 / 响应时间 / Server / Content-Type / Content-Length |
| 🗺️ **路由追踪** | ICMP TTL 逐跳追踪（最多 30 跳），实时显示跳点 IP / 延迟 / TTL |
| 🔌 **端口测试** | TCP 端口连通性测试，自定义主机与端口（1 – 65535） |
| 📏 **MTU 探测** | 二分法路径 MTU 探测（68 – 1500，禁止分片） |
| 🔄 **DNS 对比** | 8.8.8.8 / 114.114.114.114 / 1.1.1.1 / 223.5.5.5 四路延迟横向对比 |
| 🌍 **IP 归属** | IP 地理位置 / 运营商 / AS / 时区查询 |
| 🌐 **公网 IP** | ipify / ipip / ifconfig.me 三源探测出口 IP，交叉验证减少 CDN 干扰 |
| 🔒 **SSL 证书** | 证书颁发者 / 主题 / 生效与到期时间 / 剩余天数 / 序列号 / 签名算法 |
| 📨 **HTTP Header** | 任意 URL 响应头完整查看 |
| 🧮 **子网计算** | IP + 掩码 → 网络地址 / 广播地址 / 可用主机数与范围（含 /31、/32） |
| 📊 **带宽换算** | Mbps ↔ MB/s · KB/s · Gbps · KBps，并估算 100 MB 文件耗时 |
| 🕐 **时间戳** | Unix 秒级 / 毫秒级时间戳 ↔ 日期双向转换 |
| #️⃣ **文本哈希** | MD5 / SHA1 / SHA256 计算 |
| 🔤 **Base64** | Base64 编解码 |
| 🆔 **UUID 生成** | UUID v4 批量生成（1 – 50 个） |
| 🔍 **NAT 检测** | STUN（RFC 5389）判定映射行为（锥形 / 对称）、端口保留、Hairpin 自返与 STUN/TCP 可用性；Google + Cloudflare + 芒果TV + 哔哩哔哩多服务器并行探测（15 秒总时限），并与 HTTP 出口 IP 交叉验证 |

## ⌨️ 快捷键与参数

### 快捷键

| 快捷键 | 功能 |
|:--|:--|
| <kbd>Enter</kbd> | 在测速首页按当前选中的模式开始测速（默认下载） |
| <kbd>Esc</kbd> | 取消准备或停止正在进行的测速 |
| <kbd>Ctrl</kbd> + <kbd>D</kbd> | 仅下载 |
| <kbd>Ctrl</kbd> + <kbd>U</kbd> | 仅上传 |
| <kbd>Ctrl</kbd> + <kbd>B</kbd> | 全速双向 |

> 模式选择仅在本次会话中保留。编辑文本、展开下拉框或浏览其他页面时，回车不会启动测速。

### 可调参数

「范围」为设置页滑块的可调区间，「默认」为内置 `appsettings.json` 的出厂值。

| 参数 | 范围 | 默认 |
|:--|:--:|:--:|
| 并发线程数 | 2 – 1024 | **128** |
| 测速时长 | 10 – 600 s | **60 s** |
| 线程启动间隔 | 0 – 2000 ms | **50 ms** |
| 平均计量延迟 | 1 – 30 s | **10 s** |
| 速率平滑窗口 | 0.5 – 10 s | **3.0 s** |
| 网卡轮询间隔 | 200 – 5000 ms | **1000 ms** |
| 延迟轮询间隔 | 500 – 10000 ms | **1000 ms** |
| 抖动采样间隔 | 500 – 5000 ms | **1000 ms** |
| 抖动探测主机 | — | **8.8.8.8** |
| 丢包率监测地址 | — | **8.8.8.8** |
| 丢包率轮询间隔 | 500 – 5000 ms | **1000 ms** |
| 补偿阈值 | 0.3 – 0.8 | **0.5** |
| 确认时长 | 1 – 10 s | **3 s** |
| 自适应起始线程数 | 1 – 自适应上限 | **2** |
| 自适应线程上限 *(派生)* | 128 / 256 / 512 / 1024 阶梯 | **1024** |
| Web 服务器端口 | 1024 – 65535 | **8080** |

> **自适应线程上限**由引擎派生：单网卡为 1024，多网卡按网卡份额折算；开启自适应后「并发线程数」不生效，线程从起始线程数按 128 / 256 / 512 / 1024 阶梯扩容。<br>
> **Web 服务器端口**在「Web 服务器」页设置（自动避让或自定义），其余参数在「设置」页调整。<br>
> 导入的自定义配置 URL 会经过与 Web API 相同的 SSRF 校验。

## 🗂️ 数据与配置文件

全部用户数据位于 `%LOCALAPPDATA%\NetSpeedTest\`：

| 文件 | 说明 |
|:--|:--|
| `NetSpeedTest.db` | SQLite 数据库：测速历史与自定义配置（WAL 模式 + busy_timeout） |
| `appsettings.json` | 设置页保存的参数覆盖层（原子写入） |
| `web.json` | Web 服务器开关、端口模式与局域网访问设置 |
| `theme.json` / `language.json` | 主题与界面语言选择 |

> 程序内嵌一份默认 `appsettings.json`，与用户覆盖层合并生效，删除用户目录即恢复出厂设置。<br>
> 启动诊断默认写入 `%LOCALAPPDATA%\NetSpeedTest\logs\startup.log`；若无法写入，依次尝试 `%TEMP%\NetSpeedTest\logs` 和程序目录。常规调试日志仍需 `--debug`，优先写入程序旁的 `debug.log`。

> **安装版与便携回退：** 正常情况使用上面的 `%LOCALAPPDATA%\NetSpeedTest\`。如果启动时默认数据目录不可读写，程序会保持原目录不动，把数据复制到 exe 旁边的 `data\`，并写入 `.portable-data` 标记；此后固定使用该副本。安装版的这个位置是 `%ProgramFiles%\NetSpeedTest\data\`。备份前请以程序提示/实际使用的数据目录为准。安装、覆盖升级和卸载都不会删除 `data\` 或 `.portable-data`。

## 🏗️ 技术架构

| 层级 | 技术 |
|:--|:--|
| 运行时 | .NET 8.0-windows |
| UI 框架 | WPF + WPF UI 4.3.0（Fluent 标题栏与控件、深/浅主题；主窗口为试点） |
| 架构模式 | MVVM（CommunityToolkit.Mvvm 源生成器 + Microsoft.Extensions.DependencyInjection） |
| 实时图表 | LiveChartsCore.SkiaSharpView.WPF |
| 数据持久化 | Microsoft.Data.Sqlite |
| 配置系统 | Microsoft.Extensions.Configuration（内嵌默认值 + 用户覆盖层） |
| Web 服务器 | `System.Net.HttpListener` / Kestrel + 内嵌 `wwwroot` 静态资源 |
| 测试框架 | xUnit（`NetSpeedTest.Tests`） |
| AI 协作 | **DeepSeek**（AI 辅助编程） |

项目结构：

```text
NetSpeedTest/
├─ .github/                  # CI、Issue / PR 模板
├─ docs/                     # GitHub Pages 官网、设计规范与 QA 归档
├─ src/NetSpeedTest/         # WPF 主程序（MVVM、服务、主题）
├─ tests/NetSpeedTest.Tests/ # xUnit 测试（含 README 与站点契约测试）
├─ tools/                    # 文档、QA、验证与截图脚本
├─ NetSpeedTest.sln
└─ README.md / CHANGELOG.md
```

> 官网顶栏的液态玻璃材质基于 [hyalite](https://github.com/VII-Cae/hyalite--liquid-glass) v0.5.0（MIT，© 2026 VII-Cae）；许可全文见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

## 🚀 快速开始

### 环境要求

Windows 10 / 11 · [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

### 构建与运行

```powershell
git clone https://github.com/lingyingaojue/NetSpeedTest.git
cd NetSpeedTest
dotnet restore
dotnet build
dotnet run --project src\NetSpeedTest\NetSpeedTest.csproj
```

### 运行测试

```powershell
dotnet test tests\NetSpeedTest.Tests\NetSpeedTest.Tests.csproj
```

### 制作安装版（推荐）

在 Windows 10/11 x64 上准备 .NET 8 SDK 与 [NSIS 3](https://nsis.sourceforge.io/)，然后从仓库根目录运行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\publish\build-installer.ps1
```

脚本会先发布一份全新的自包含运行目录，核对其中没有个人数据或日志，再按构建时的运行文件清单生成 `dist\NetSpeedTest-1.4.6-Setup.exe` 与 SHA-256 清单。安装版申请管理员权限，安装到受保护的 `%ProgramFiles%\NetSpeedTest`，提供中文向导、公共开始菜单和桌面快捷方式、卸载登记。安装包本身没有购买代码签名证书，Windows 可能显示“未知发布者”，请先核对 SHA-256。详细使用、备份与卸载说明见 [安装与使用说明](docs/安装与使用说明.md)。

### 发布单文件版

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\publish\publish-singlefile.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools\publish\publish-folder.ps1 -Archive
```

第一条命令生成 `dist\NetSpeedTest.exe` 和使用说明。第二条生成完整文件夹及 `程序\NetSpeedTest-win-x64-folder.zip`，压缩包由干净的暂存目录生成，不含本机用户数据。两个版本都无需预装 .NET。

单文件版在启动时校验内嵌运行库，自动恢复缺失或损坏的文件，无需设置临时解包目录。缓存优先放在 `%LOCALAPPDATA%\NetSpeedTest.Runtime`，无法使用时会尝试程序旁的 `.NetSpeedTest.Runtime`。

**双击后没有窗口？** 先检查管理员授权提示和系统托盘，再查看 `startup.log`。若提示“无法准备运行库”，请检查缓存目录的写入权限和磁盘空间。两个版本共用默认数据目录。若原程序旁有 `.portable-data`，请先从托盘退出并备份，再将标记与 `data` 一起迁移，避免覆盖已有数据。

### 端到端脚本

`tools\qa` / `tools\verify` / `tools\docs` / `tools\screenshots` 提供针对真实 Release 构建的联调脚本（需要管理员权限以放行 HTTP.sys 端口）：

| 脚本 | 用途 |
|:--|:--|
| `tools\qa\smoke-test.ps1` | 驱动 Web API：令牌校验、安全响应头、输入校验、测速生命周期、并发设置写入与日志 FATAL 扫描 |
| `tools\verify\verify-version.ps1` | 校验版本号贯穿 csproj → exe 文件属性 → Web 控制台 → 静态资源 |
| `tools\verify\verify-publish.ps1` | 检查单文件版无需宿主解包、内嵌运行库校验值、文件夹版压缩包与便携数据保护 |
| `tools\verify\verify-token.ps1` | 校验会话令牌在真实局域网 HTTP 请求下的强制生效 |
| `tools\verify\verify-extra.ps1` | 补充场景验证 |
| `tools\docs\verify-docs.ps1` | 校验 README 中英、官网页面与社区文件的模板一致性 |
| `tools\screenshots\capture-screenshots.ps1` | 启动真实程序，按统一尺寸重拍 README / 官网截图 |

## 📥 下载

推荐使用原版 WPF 程序的安装版（由上面的 `tools\publish\build-installer.ps1` 制作）。历史上 [Releases](https://github.com/lingyingaojue/NetSpeedTest/releases) 里的单文件包在部分受限环境下会因临时解压失败而无法启动，不再作为推荐交付；需要免安装时请使用 `tools\publish\publish-folder.ps1` 生成的完整文件夹版。

官网与在线体验：<https://lingyingaojue.github.io/NetSpeedTest/>

## 📝 更新日志

当前版本 **v1.4.6** 的变更记录见 [CHANGELOG.md](CHANGELOG.md)：本版完成测速引擎与 Web 服务的架构重构、补齐 446 个自动化测试，并新增单文件发布脚本与免解压文件夹版。

## ❓ 常见问题

### 为什么有网速，延迟或丢包率却显示 --？

测速流量与探测包的目标和协议可能不同。每张网卡只使用自己的源 IPv4 和网关；没有 IPv4 网关时，该卡的内网延迟显示 `--`。延迟收到有效回复就更新；最终结果优先使用预热后的有效样本，没有时使用全程有效样本。多卡合计时，内网和外网延迟分别取有数据网卡的等权平均值，抖动取各卡最大值。

丢包率只统计已确认能收到回复的探测方式。`收 4/5` 表示发出 5 包、收到 4 个回复，丢包率为 `20.0%`；全收到为 `0.0%`。确认可测后，即使某批全部超时也会计入累计值。多卡合计先汇总收发数，不对百分比求平均。本地发送失败和取消时尚未完成的探测不计入。

如果 ICMP 和 UDP 都从未收到回复，丢包率显示 `--`。可在设置中更换「丢包率监测地址」后复测。目标可能限制或过滤探测包，结果只反映到该目标的探测情况，不代表整条线路的实际丢包率。

### 测速结果和浏览器测速差距大怎么办？

浏览器测速多为单连接或少量连接的短时采样，NetSpeedTest 默认 128 线程并发压测并跳过爬坡段取均值，更接近链路真实带宽。若差距明显，请确认网络空闲、更换节点并 30 秒后复测。

### 为什么每次启动都会弹出 UAC？

程序清单请求管理员权限，用于自动创建 / 清理防火墙入站规则。标准账户拒绝提权时将无法启动，可在系统策略中允许该程序提权。

### 手机或同网段电脑打不开 Web 控制台？

确认访问地址是本机局域网 IP 与界面回显的实际端口（默认 8080，被占用时自动顺延）；ACL 仅放行同网段设备，跨网段与匿名来源会收到 403。

### 测速历史保存在哪里，如何备份？

历史与配置通常保存在 `%LOCALAPPDATA%\NetSpeedTest\`，其中 `NetSpeedTest.db` 为 SQLite 数据库；可直接复制整个目录备份，或在历史页导出 CSV。若程序启动时提示默认目录不可用并启用了程序旁 `data\` 副本，请备份那个 `data\` 文件夹（安装版位于 `%ProgramFiles%\NetSpeedTest\data\`）。备份前请从托盘菜单完全退出程序。

### 支持哪些 Windows 版本，需要预装 .NET 吗？

支持 Windows 10 / 11 x64。安装版和文件夹版都是 .NET 8 自包含发布，目标机器无需安装 .NET 运行时；自行构建则需要 .NET 8 SDK。

## 🤝 参与贡献

欢迎贡献代码、文档与翻译，提交前请先阅读 [CONTRIBUTING.md](CONTRIBUTING.md)。

仓库的色板、章节模板与文案规范见 [docs/design/DESIGN.md](docs/design/DESIGN.md)。

- 功能建议与缺陷反馈请使用 [Issues](https://github.com/lingyingaojue/NetSpeedTest/issues)
- 安全问题请按 [SECURITY.md](SECURITY.md) 私下报告，不要公开提交 Issue
- 参与社区与讨论请遵守 [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md)

## 🤖 开发方式与 AI 协作

**本项目使用 DeepSeek AI 制作。** 由 **凌影傲爵** 主导需求设计、架构决策与最终验收，**DeepSeek AI** 协作完成实现与文档。

| 角色 | 署名 |
|:--|:--|
| 设计与开发 | 凌影傲爵 |
| AI 协作 | DeepSeek |

> 该署名与程序内「关于 → AI 协作」卡片、[官网](https://lingyingaojue.github.io/NetSpeedTest/)页面保持一致。

## 💬 反馈与联系

| 渠道 | 地址 |
|:--|:--|
| 🐛 Issue | <https://github.com/lingyingaojue/NetSpeedTest/issues> |
| 📧 邮箱 | mashuo2010az@163.com |
| 💬 微信 / QQ | Smailboy2010 |
| 👥 QQ 交流群 | 见[官网「反馈与联系」](https://lingyingaojue.github.io/NetSpeedTest/#contact)二维码 |

> 应用内「关于」页的联系方式支持一键复制到剪贴板。

## 📄 许可证

[MIT License](LICENSE) · © 2026 lingyingaojue

<div align="center">

**NetSpeedTest** · © 2026 凌影傲爵 · 使用 DeepSeek AI 协作开发

</div>
