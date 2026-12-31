<div align="center">

<img src="docs/assets/app-icon.png" width="80" height="80" alt="NetSpeedTest">

# NetSpeedTest

**Windows 多网卡测速工具** · 同时看下载、上传与网络质量

[![CI](https://github.com/lingyingaojue/NetSpeedTest/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/lingyingaojue/NetSpeedTest/actions/workflows/ci.yml)
[![Release](https://img.shields.io/badge/release-v1.4.7-green?style=flat-square)](https://github.com/lingyingaojue/NetSpeedTest/releases)
[![License](https://img.shields.io/badge/license-MIT-blue?style=flat-square)](LICENSE)
[![Platform](https://img.shields.io/badge/platform-Windows-0078D6?style=flat-square&logo=windows)](https://github.com/lingyingaojue/NetSpeedTest)
[![.NET](https://img.shields.io/badge/.NET-8-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com)
[![Downloads](https://img.shields.io/github/downloads/lingyingaojue/NetSpeedTest/total?style=flat-square&color=blue)](https://github.com/lingyingaojue/NetSpeedTest/releases)
[![Stars](https://img.shields.io/github/stars/lingyingaojue/NetSpeedTest?style=flat-square&color=yellow)](https://github.com/lingyingaojue/NetSpeedTest/stargazers)
[![AI-DeepSeek](https://img.shields.io/badge/AI-DeepSeek-4D6BFE?style=flat-square)](https://www.deepseek.com)

**中文** · [English](README.en.md)

**[下载 Windows x64 版](https://github.com/lingyingaojue/NetSpeedTest/releases/latest/download/NetSpeedTest.exe)**　 · 　[官网](https://lingyingaojue.github.io/NetSpeedTest/)　 · 　[快速开始](#-快速开始)　 · 　[校验文件](#-下载)

</div>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/running-zh-dark.png">
  <img src="docs/assets/screenshots/running-zh-light.png" alt="实时测速 · 下载与上传曲线及每张网卡的统计" width="100%">
</picture>

蓝线表示下载，粉线表示上传。在「合计」和单张网卡间切换，就能看出哪条连接在影响总速率。图中数据为示例。

## 🚀 快速开始

1. **运行程序**。下载 `NetSpeedTest.exe` 并[核对 SHA-256](#-下载)。双击运行，确认来源后允许管理员授权，首次启动请阅读许可协议。
2. **选择网卡**。在「配置管理」确认服务允许测速，在「设置」按服务限额调整并发和时长。回到首页，选择下载、上传或双向，勾选一张或多张网卡。
3. **点击「开始测速」**。观察曲线和延迟，按 <kbd>Esc</kbd> 可提前停止。结束后在首页导出本轮 JSON，或在「历史记录」中导出 CSV。

> 测速会消耗流量。多张网卡可能共用一条宽带，建议先分开测，再看合计。高并发测试请只在受控环境中进行。

<details>
<summary>目录与技术资料</summary>

- [🚀 快速开始](#-快速开始)
- [📥 下载](#-下载)
- [✨ 核心特性](#-核心特性)
- [🖼️ 界面预览](#️-界面预览)
- [🧰 网络工具箱](#-网络工具箱)
- [🌐 Web 控制台与 REST API](#-web-控制台与-rest-api)
- [⌨️ 快捷键与参数](#️-快捷键与参数)
- [🗂️ 数据与配置文件](#️-数据与配置文件)
- [🏗️ 技术架构](#️-技术架构)
- [🛠️ 构建与发布](#️-构建与发布)
- [📝 更新日志](#-更新日志)
- [❓ 常见问题](#-常见问题)
- [🤝 参与贡献](#-参与贡献)
- [🤖 开发方式与 AI 协作](#-开发方式与-ai-协作)
- [💬 反馈与联系](#-反馈与联系)
- [📄 许可证](#-许可证)

</details>

## 📥 下载

**Windows 10 / 11 x64** · [自包含单文件版](https://github.com/lingyingaojue/NetSpeedTest/releases/latest/download/NetSpeedTest.exe) · [SHA-256 清单](https://github.com/lingyingaojue/NetSpeedTest/releases/latest/download/NetSpeedTest.exe.sha256) · [使用说明](docs/安装与使用说明.md)

程序自带 .NET 8 和 SQLite，无需安装。把两个文件放在同一目录，在 PowerShell 运行以下命令，比较输出的摘要与清单第一列。若不一致，请勿启动。

```powershell
Get-FileHash .\NetSpeedTest.exe -Algorithm SHA256 | Select-Object -ExpandProperty Hash
Get-Content .\NetSpeedTest.exe.sha256
```

升级前从托盘退出，备份当前数据目录，只替换程序文件。便携模式下请保留 `.portable-data` 和 `data`。

## ✨ 核心特性

| 要了解什么 | 从哪里看 |
|:--|:--|
| **哪张网卡更快** | 多卡同时测速，每张卡单独绑定源地址。某张卡失败时，其他卡继续计量。 |
| **何时出现波动** | 蓝色下载和粉色上传曲线并排显示，切换合计和单卡，查看速率、峰值与流量。 |
| **网络是否稳定** | 同时观察内外网延迟、抖动和丢包率，分清未测得的值与实测零值。 |
| **本次和上次相差多少** | SQLite 按批保存结果。历史页可查看明细并导出 CSV，首页可导出 JSON。 |
| **问题出在哪里** | <b>18 合 1 工具箱</b>涵盖连通性、DNS、MTU、证书、地址和文本处理。 |
| **如何在另一台设备查看** | 启用 Web 服务后，在可信网络中通过浏览器查看实时状态，或调用 12 项 REST 操作。 |

<details>
<summary>如何计算网速、延迟、抖动与丢包率</summary>

网速来自所选网卡收发字节的变化，其他程序同时传输也可能影响读数。比较结果时，请尽量使用同一个节点、相同模式和时长。

- **每张网卡独立探测**，首次并行尝试 ICMP、UDP 和 TCP 443/80
- **延迟按周期采样**，连续 3 次失败后清空实时值并重选探测方式
- **抖动**取同一网卡相邻有效往返时间的平均绝对差
- **丢包探测**每批错开发送 5 包，优先 ICMP，不可测时改用 UDP
- **丢包率按实际收发数计算**，目标从未响应时显示 -- 而非 100%

</details>

## 🖼️ 界面预览

[在官网切换六个页面并放大查看](https://lingyingaojue.github.io/NetSpeedTest/#screenshot)。本页截图跟随 GitHub 的深浅配色，实时测速见页首。

<details>
<summary>测速首页 · 勾选网卡与模式</summary>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/home-zh-dark.png">
  <img src="docs/assets/screenshots/home-zh-light.png" alt="测速首页 · 勾选网卡与模式" width="100%">
</picture>

</details>

<details>
<summary>历史记录 · 查看批次与导出 CSV</summary>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/history-zh-dark.png">
  <img src="docs/assets/screenshots/history-zh-light.png" alt="历史记录 · 查看批次与导出 CSV" width="100%">
</picture>

</details>

<details>
<summary>设置 · 调整线程数和时长</summary>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/settings-zh-dark.png">
  <img src="docs/assets/screenshots/settings-zh-light.png" alt="设置 · 调整线程数和时长" width="100%">
</picture>

</details>

<details>
<summary>网络工具箱 · 查看探测结果</summary>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/tools-zh-dark.png">
  <img src="docs/assets/screenshots/tools-zh-light.png" alt="网络工具箱 · 查看探测结果" width="100%">
</picture>

</details>

<details>
<summary>Web 服务 · 设置端口和访问范围</summary>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/server-zh-dark.png">
  <img src="docs/assets/screenshots/server-zh-light.png" alt="Web 服务 · 设置端口和访问范围" width="100%">
</picture>

</details>

## 🧰 网络工具箱

内置 **18 种专业网络诊断工具**。例如，网页打不开时可先查看 DNS 解析和 HTTP 状态。请仅测试有权访问的目标。

<details>
<summary>查看全部 18 项工具与用途</summary>

| 工具 | 说明 |
|:--|:--|
| **Ping** | ICMP 连通性测试，自定义目标与次数，输出逐包 RTT 与 TTL |
| **DNS 查询** | 域名 A / AAAA 地址解析，含耗时与地址族 |
| **HTTP 请求** | HEAD 请求探测，输出状态码 / 响应时间 / Server / Content-Type / Content-Length |
| **路由追踪** | ICMP TTL 逐跳追踪（最多 30 跳），实时显示跳点 IP / 延迟 / TTL |
| **端口测试** | TCP 端口连通性测试，自定义主机与端口（1 – 65535） |
| **MTU 探测** | 二分法路径 MTU 探测（68 – 1500，禁止分片） |
| **DNS 对比** | 8.8.8.8 / 114.114.114.114 / 1.1.1.1 / 223.5.5.5 四路延迟横向对比 |
| **IP 归属** | IP 地理位置 / 运营商 / AS / 时区查询 |
| **公网 IP** | ipify / ipip / ifconfig.me 三源探测出口 IP，交叉验证减少 CDN 干扰 |
| **SSL 证书** | 证书颁发者 / 主题 / 生效与到期时间 / 剩余天数 / 序列号 / 签名算法 |
| **HTTP Header** | 任意 URL 响应头完整查看 |
| **子网计算** | IP + 掩码 → 网络地址 / 广播地址 / 可用主机数与范围（含 /31、/32） |
| **带宽换算** | Mbps ↔ MB/s · KB/s · Gbps · KBps，并估算 100 MB 文件耗时 |
| **时间戳** | Unix 秒级 / 毫秒级时间戳 ↔ 日期双向转换 |
| **文本哈希** | MD5 / SHA1 / SHA256 计算 |
| **Base64** | Base64 编解码 |
| **UUID 生成** | UUID v4 批量生成（1 – 50 个） |
| **NAT 检测** | 使用 STUN 检测映射行为、端口保留与自返，和 HTTP 出口地址交叉核对。 |

</details>

## 🌐 Web 控制台与 REST API

在「Web 服务器」中启用服务，打开界面显示的本机地址。默认端口为 `8080`，自动模式会避开被占用的端口。要在手机上查看，请在可信网络开启局域网访问，并使用与电脑同网段的地址。

<details>
<summary>12 项 REST 操作与访问要求</summary>

非回环地址发出的写请求需要本次启动生成的 `X-NST-Token`。删除历史前请先备份。

| 方法 | 路径 | 说明 |
|:--|:--|:--|
| `GET` | `/api/status` | 测速状态、实时速率与当前端口 |
| `GET` | `/api/adapters` | 网卡列表与选中状态 |
| `POST` | `/api/adapters/select` | 切换参与测速的网卡 |
| `GET` | `/api/profiles` | 读取测速配置列表 |
| `POST` | `/api/profiles` | 新增或保存测速配置；指定 `id` 和 `"delete": true` 可删除配置 |
| `GET` | `/api/history` | 分页读取历史记录（`?page=&pageSize=`） |
| `DELETE` | `/api/history` | `?id=记录编号` 删除一条，`?all=true` 清空全部；不带参数返回 400 |
| `GET` | `/api/settings` | 读取当前测速参数 |
| `POST` | `/api/settings` | 写入测速参数（原子写入） |
| `POST` | `/api/test/start` | 开始测速（进入运行态后才返回 200，重复调用返回 409） |
| `POST` | `/api/test/stop` | 停止测速（准备阶段同样可取消） |
| `GET` | `/api/server` | 服务器端口、局域网状态与网卡网段绑定 |

</details>

## ⌨️ 快捷键与参数

<details>
<summary>5 个键盘快捷键</summary>

| 快捷键 | 功能 |
|:--|:--|
| <kbd>Enter</kbd> | 在测速首页按当前选中的模式开始测速（默认下载） |
| <kbd>Esc</kbd> | 取消准备或停止正在进行的测速 |
| <kbd>Ctrl</kbd> + <kbd>D</kbd> | 仅下载 |
| <kbd>Ctrl</kbd> + <kbd>U</kbd> | 仅上传 |
| <kbd>Ctrl</kbd> + <kbd>B</kbd> | 全速双向 |

> 模式选择仅在本次会话中保留。编辑文本、展开下拉框或浏览其他页面时，回车不会启动测速。

</details>

<details>
<summary>参数范围、默认值与自适应线程</summary>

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

> **自适应模式**从起始线程数开始，按 128 / 256 / 512 / 1024 阶梯扩容。多网卡按份额分配。若需固定并发数，请先关闭自适应模式。<br>
> **Web 服务器端口**在「Web 服务器」页设置（自动避让或自定义），其余参数在「设置」页调整。<br>
> 导入的自定义配置 URL 会经过与 Web API 相同的 SSRF 校验。

</details>

## 🗂️ 数据与配置文件

<details>
<summary>数据位置、备份和运行库缓存</summary>

默认数据目录为 `%LOCALAPPDATA%\NetSpeedTest\`。若默认目录不可用，程序会尝试保留原目录，将数据复制到程序旁的 `data\`，并写入 `.portable-data` 标记。看见标记时请以该副本为准。备份前请从托盘退出，并复制整个实际数据目录。

| 文件 | 说明 |
|:--|:--|
| `NetSpeedTest.db` | SQLite 测速历史与自定义配置（WAL 模式 + busy_timeout） |
| `appsettings.json` | 设置页保存的参数覆盖层（原子写入） |
| `web.json` | Web 服务器开关、端口模式与局域网访问设置 |
| `theme.json` / `language.json` | 主题与界面语言选择 |

程序在启动时校验原生运行库。缓存优先存入 `%LOCALAPPDATA%\NetSpeedTest.Runtime`，不可用时尝试程序旁的 `.NetSpeedTest.Runtime`。无需手动设置临时解包目录。

> 启动诊断默认写入 `%LOCALAPPDATA%\NetSpeedTest\logs\startup.log`。若无法写入，依次尝试 `%TEMP%\NetSpeedTest\logs` 和程序目录。常规调试日志仍需 `--debug`，优先写入程序旁的 `debug.log`。

</details>

## 🏗️ 技术架构

<details>
<summary>技术栈、项目结构与第三方许可</summary>

| 层级 | 技术 |
|:--|:--|
| 运行时 | .NET 8.0-windows |
| UI 框架 | WPF + WPF UI 4.3.0（Fluent 标题栏与控件、深/浅主题） |
| 架构模式 | MVVM（CommunityToolkit.Mvvm 源生成器 + Microsoft.Extensions.DependencyInjection） |
| 实时图表 | LiveChartsCore.SkiaSharpView.WPF |
| 数据持久化 | Microsoft.Data.Sqlite |
| 配置系统 | Microsoft.Extensions.Configuration（内嵌默认值 + 用户覆盖层） |
| Web 服务器 | `System.Net.HttpListener` / Kestrel + 内嵌 `wwwroot` 静态资源 |
| 测试框架 | xUnit（`NetSpeedTest.Tests`） |
| AI 协作 | **DeepSeek**（AI 辅助编程） |

**项目结构**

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

> 官网顶栏的液态玻璃材质基于 [hyalite](https://github.com/VII-Cae/hyalite--liquid-glass) v0.5.0（MIT，© 2026 VII-Cae）。许可全文见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

</details>

## 🛠️ 构建与发布

<details>
<summary>在 Windows 上构建并运行测试</summary>

安装 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)、PowerShell 7 和 Node.js 20 或更新版本。在仓库根目录执行以下命令。

```powershell
dotnet restore NetSpeedTest.sln
dotnet build NetSpeedTest.sln -c Release
dotnet test tests\NetSpeedTest.Tests\NetSpeedTest.Tests.csproj -c Debug
dotnet test tests\NetSpeedTest.Tests\NetSpeedTest.Tests.csproj -c Release --no-build
node --test tests/web/console.test.cjs
pwsh -File tools/docs/verify-docs.ps1
```

</details>

<details>
<summary>生成 Windows x64 单文件版与新截图</summary>

```powershell
pwsh -File tools/publish/publish-singlefile.ps1 -Output .\artifacts\single
pwsh -File tools/verify/verify-publish.ps1
pwsh -File tools/screenshots/capture-screenshots.ps1
```

截图脚本通过隔离的 WPF 测试渲染中英文、深浅主题与示例数据。文件夹版和安装版的构建工具见 [tools/publish](tools/publish)。

</details>

## 📝 更新日志

当前版本 **v1.4.7** 更新测速页面与图表，修复单文件启动、多网卡历史和导出问题。[双语更新日志](CHANGELOG.md) · [历史版本](https://github.com/lingyingaojue/NetSpeedTest/releases)

## ❓ 常见问题

<details>
<summary>为什么有网速，延迟或丢包率却显示 --？</summary>

测速流量与探测包的目标和协议可能不同。每张网卡只使用自己的源 IPv4 和网关。没有 IPv4 网关时，该卡的内网延迟显示 `--`。延迟收到有效回复就更新。最终结果优先使用预热后的有效样本，没有时使用全程有效样本。多卡合计时，内网和外网延迟分别取有数据网卡的等权平均值，抖动取各卡最大值。

丢包率只统计已确认能收到回复的探测方式。`收 4/5` 表示发出 5 包、收到 4 个回复，丢包率为 `20.0%`。全收到为 `0.0%`。确认可测后，即使某批全部超时也会计入累计值。多卡合计先汇总收发数，不对百分比求平均。本地发送失败和取消时尚未完成的探测不计入。

如果 ICMP 和 UDP 都从未收到回复，丢包率显示 `--`。可在设置中更换「丢包率监测地址」后复测。目标可能限制或过滤探测包，结果只反映到该目标的探测情况，不代表整条线路的实际丢包率。

</details>

<details>
<summary>测速结果和浏览器测速差距大怎么办？</summary>

测速节点、并发数、采样时长和其他应用的流量都会影响结果。请在网络空闲时对同一个节点复测，尽量保持参数一致。

</details>

<details>
<summary>为什么每次启动都会弹出 UAC？</summary>

应用请求管理员权限以支持 Web 服务所需的网络配置。当前版本未签名，请先核对下载来源和校验值。授权后若没有窗口，请检查许可协议窗口、托盘和启动日志。

</details>

<details>
<summary>手机或同网段电脑打不开 Web 控制台？</summary>

检查电脑与手机是否同网段，确认已允许局域网访问，并使用页面所示的实际端口。手机上的 `127.0.0.1` 指向手机本身。

</details>

<details>
<summary>测速历史保存在哪里，如何备份？</summary>

从托盘退出后备份整个 `%LOCALAPPDATA%\NetSpeedTest\`。若已使用便携模式，请备份程序旁的 `data\` 和 `.portable-data`。

</details>

<details>
<summary>支持哪些 Windows 版本，需要预装 .NET 吗？</summary>

支持 Windows 10 / 11 x64。正式版自带 .NET 8，仅自行编译时需要 SDK。

</details>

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

## 💬 反馈与联系

| 渠道 | 地址 |
|:--|:--|
| 🐛 Issue | <https://github.com/lingyingaojue/NetSpeedTest/issues> |
| 📧 邮箱 | mashuo2010az@163.com |
| 💬 微信 / QQ | Smailboy2010 |
| 👥 QQ 交流群 | 见[官网「反馈与联系」](https://lingyingaojue.github.io/NetSpeedTest/#contact)二维码 |

## 📄 许可证

[MIT License](LICENSE) · © 2026 lingyingaojue
