<div align="center">

<img src="docs/assets/app-icon.png" width="80" height="80" alt="NetSpeedTest">

# NetSpeedTest

**Speed tests for Windows** · Compare adapters, track transfers and check network quality

[![CI](https://github.com/lingyingaojue/NetSpeedTest/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/lingyingaojue/NetSpeedTest/actions/workflows/ci.yml)
[![Release](https://img.shields.io/badge/release-v1.4.7-green?style=flat-square)](https://github.com/lingyingaojue/NetSpeedTest/releases)
[![License](https://img.shields.io/badge/license-MIT-blue?style=flat-square)](LICENSE)
[![Platform](https://img.shields.io/badge/platform-Windows-0078D6?style=flat-square&logo=windows)](https://github.com/lingyingaojue/NetSpeedTest)
[![.NET](https://img.shields.io/badge/.NET-8-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com)
[![Downloads](https://img.shields.io/github/downloads/lingyingaojue/NetSpeedTest/total?style=flat-square&color=blue)](https://github.com/lingyingaojue/NetSpeedTest/releases)
[![Stars](https://img.shields.io/github/stars/lingyingaojue/NetSpeedTest?style=flat-square&color=yellow)](https://github.com/lingyingaojue/NetSpeedTest/stargazers)
[![AI-DeepSeek](https://img.shields.io/badge/AI-DeepSeek-4D6BFE?style=flat-square)](https://www.deepseek.com)

[中文](README.md) · **English**

**[Download for Windows x64](https://github.com/lingyingaojue/NetSpeedTest/releases/latest/download/NetSpeedTest.exe)** · [Website](https://lingyingaojue.github.io/NetSpeedTest/?lang=en) · [Quick start](#-quick-start) · [Verify the file](#-download)

</div>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/running-en-dark.png">
  <img src="docs/assets/screenshots/running-en-light.png" alt="Live speed · Download, upload and per-adapter readings" width="100%">
</picture>

Blue tracks downloads and pink tracks uploads. Switch from the combined view to one adapter to see how it contributes to the total. The screenshots use sample data.

## 🚀 Quick Start

1. **Launch the app.** Download `NetSpeedTest.exe` and [verify its SHA-256](#-download). Double-click the file, confirm the source before approving the administrator prompt and review the license on first launch.
2. **Choose adapters.** In Profiles, use a service that permits speed tests. Set the thread count and duration within its limits in Settings. On the Speed Test page, choose Download, Upload or Full and select one or more adapters.
3. **Select Start test.** Watch the charts and latency. Press <kbd>Esc</kbd> to stop early. Export the latest result as JSON on the home page or export CSV from History.

> Tests use data. Adapters can share an uplink, so test them separately before comparing totals. Reserve high concurrency for controlled environments.

<details>
<summary>Contents and technical reference</summary>

- [🚀 Quick Start](#-quick-start)
- [📥 Download](#-download)
- [✨ Core Features](#-core-features)
- [🖼️ Screenshots](#️-screenshots)
- [🧰 Network Toolbox](#-network-toolbox)
- [🌐 Web Console & REST API](#-web-console--rest-api)
- [⌨️ Shortcuts & Parameters](#️-shortcuts--parameters)
- [🗂️ Data & Configuration Files](#️-data--configuration-files)
- [🏗️ Tech Stack](#️-tech-stack)
- [🛠️ Build and Publish](#️-build-and-publish)
- [📝 Changelog](#-changelog)
- [❓ FAQ](#-faq)
- [🤝 Contributing](#-contributing)
- [🤖 How This Project Is Built & AI Collaboration](#-how-this-project-is-built--ai-collaboration)
- [💬 Feedback & Contact](#-feedback--contact)
- [📄 License](#-license)

</details>

## 📥 Download

**Windows 10 / 11 x64** · [Self-contained executable](https://github.com/lingyingaojue/NetSpeedTest/releases/latest/download/NetSpeedTest.exe) · [SHA-256 checksum](https://github.com/lingyingaojue/NetSpeedTest/releases/latest/download/NetSpeedTest.exe.sha256) · [User guide (Chinese)](docs/安装与使用说明.md)

.NET 8 and SQLite are included. Place both files in one folder, open PowerShell there and compare the hash with the first field in the checksum file. Do not run the app if they differ.

```powershell
Get-FileHash .\NetSpeedTest.exe -Algorithm SHA256 | Select-Object -ExpandProperty Hash
Get-Content .\NetSpeedTest.exe.sha256
```

Before upgrading, exit from the system tray and back up your data. Replace only the executable. Keep `.portable-data` and `data` together in portable mode.

## ✨ Core Features

| Question | Where to look |
|:--|:--|
| **Which adapter is faster?** | Test multiple source addresses in parallel. If one adapter fails, the others keep measuring. |
| **When did the rate change?** | Check blue download and pink upload charts side by side. Switch between totals and individual adapters for rates, peaks and traffic. |
| **Is the connection stable?** | Compare LAN and Internet latency, jitter and loss. Missing measurements stay distinct from zeroes. |
| **What changed since last time?** | SQLite stores results in batches. Inspect records and export CSV from History or JSON from the home page. |
| **Where is the problem?** | The <b>18-in-1 Toolbox</b> covers connectivity, DNS, MTU, certificates, addresses and text conversions. |
| **Can I use a second device?** | On a trusted network, enable the web server to view results in a browser or use the 12 REST operations. |

<details>
<summary>How speed, latency, jitter and loss are measured</summary>

Rates come from changes in the selected adapters’ byte counters. Other traffic may affect the readings. To compare runs, use the same server, mode and duration.

- **Each adapter** initially tries ICMP, UDP and TCP 443/80 in parallel
- **Latency is sampled periodically**. Three consecutive failures clear the live value and trigger reselection
- **Jitter** is the mean absolute difference between consecutive valid round trips on the same adapter
- **Loss probes** are staggered in batches of 5, using ICMP first and UDP if ICMP is unavailable
- **Loss uses actual packet counts**. A target that never replies shows -- instead of 100%

</details>

## 🖼️ Screenshots

[Browse and enlarge all six views](https://lingyingaojue.github.io/NetSpeedTest/?lang=en#screenshot). Images follow the GitHub color scheme. The live view is at the top.

<details>
<summary>Speed test · Choose adapters and test mode</summary>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/home-en-dark.png">
  <img src="docs/assets/screenshots/home-en-light.png" alt="Speed test · Choose adapters and test mode" width="100%">
</picture>

</details>

<details>
<summary>History · Review results and export CSV</summary>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/history-en-dark.png">
  <img src="docs/assets/screenshots/history-en-light.png" alt="History · Review results and export CSV" width="100%">
</picture>

</details>

<details>
<summary>Settings · Set thread count and duration</summary>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/settings-en-dark.png">
  <img src="docs/assets/screenshots/settings-en-light.png" alt="Settings · Set thread count and duration" width="100%">
</picture>

</details>

<details>
<summary>Network tools · Check probe results</summary>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/tools-en-dark.png">
  <img src="docs/assets/screenshots/tools-en-light.png" alt="Network tools · Check probe results" width="100%">
</picture>

</details>

<details>
<summary>Web server · Set the port and access scope</summary>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/server-en-dark.png">
  <img src="docs/assets/screenshots/server-en-light.png" alt="Web server · Set the port and access scope" width="100%">
</picture>

</details>

## 🧰 Network Toolbox

The 18 tools cover everyday checks. If a page fails to load, start with its DNS records and HTTP status. Only test destinations you are authorized to access.

<details>
<summary>Explore all 18 tools</summary>

| Tool | Description |
|:--|:--|
| **Ping** | ICMP connectivity test with a custom target and count, reporting per-packet RTT and TTL |
| **DNS Query** | A / AAAA resolution with elapsed time and address family |
| **HTTP Request** | HEAD probe reporting status code / response time / Server / Content-Type / Content-Length |
| **Traceroute** | ICMP TTL hop-by-hop trace (up to 30 hops) showing hop IP / latency / TTL live |
| **Port Test** | TCP port connectivity test with a custom host and port (1 – 65535) |
| **MTU Probe** | Binary-search path MTU discovery (68 – 1500, don't-fragment) |
| **DNS Compare** | Side-by-side latency for 8.8.8.8 / 114.114.114.114 / 1.1.1.1 / 223.5.5.5 |
| **IP Geo** | IP geolocation / ISP / AS / time zone lookup |
| **Public IP** | Three-source egress IP probe via ipify / ipip / ifconfig.me, cross-checked to reduce CDN bias |
| **SSL Certificate** | Certificate issuer / subject / validity dates / days remaining / serial number / signature algorithm |
| **HTTP Header** | Full response header dump for any URL |
| **Subnet Calculator** | IP + mask → network address / broadcast address / usable host count and range (including /31 and /32) |
| **Bandwidth** | Mbps ↔ MB/s · KB/s · Gbps · KBps conversion, plus the estimated time for a 100 MB file |
| **Timestamp** | Unix seconds / milliseconds ↔ date, both directions |
| **Hash** | MD5 / SHA1 / SHA256 hashing |
| **Base64** | Base64 encode and decode |
| **UUID** | Batch UUID v4 generation (1 – 50) |
| **NAT Detection** | Compare STUN mapping, port preservation and hairpin behavior with the HTTP egress address. |

</details>

## 🌐 Web Console & REST API

Enable Web Server and open the local URL it shows. The default port is `8080`. Automatic mode skips occupied ports. To view results on a phone, allow LAN access on a trusted network and use an address on the same subnet.

<details>
<summary>12 REST operations and access requirements</summary>

Write requests from outside loopback need the current session’s `X-NST-Token`. Back up your data before clearing history.

| Method | Path | Description |
|:--|:--|:--|
| `GET` | `/api/status` | Test state, live rate and current port |
| `GET` | `/api/adapters` | Adapter list and selection state |
| `POST` | `/api/adapters/select` | Choose which adapters take part in the test |
| `GET` | `/api/profiles` | Read the list of speed test profiles |
| `POST` | `/api/profiles` | Create or save a profile, or supply `id` and `"delete": true` to delete it |
| `GET` | `/api/history` | Page through history records (`?page=&pageSize=`) |
| `DELETE` | `/api/history` | Delete one record with `?id=recordId` or clear all with `?all=true`. A request without parameters returns 400. |
| `GET` | `/api/settings` | Read the current test parameters |
| `POST` | `/api/settings` | Write test parameters (concurrent-write safe, atomic persist) |
| `POST` | `/api/test/start` | Start a test (returns 200 once running, 409 for a duplicate start) |
| `POST` | `/api/test/stop` | Stop a test (also cancels during the preparation phase) |
| `GET` | `/api/server` | Server port, LAN state and adapter-subnet bindings |

</details>

## ⌨️ Shortcuts & Parameters

<details>
<summary>5 keyboard shortcuts</summary>

| Shortcut | Action |
|:--|:--|
| <kbd>Enter</kbd> | Start a test on the speed test page using the selected mode (download by default) |
| <kbd>Esc</kbd> | Cancel preparation or stop the running test |
| <kbd>Ctrl</kbd> + <kbd>D</kbd> | Download only |
| <kbd>Ctrl</kbd> + <kbd>U</kbd> | Upload only |
| <kbd>Ctrl</kbd> + <kbd>B</kbd> | Full-speed bidirectional |

> The selected mode lasts only for the current session. Enter does not start a test when editing text, using an open drop-down list, or viewing another page.

</details>

<details>
<summary>Parameter ranges, defaults and adaptive threads</summary>

"Range" is the slider span on the Settings page. "Default" is the factory value in the built-in `appsettings.json`.

| Parameter | Range | Default |
|:--|:--:|:--:|
| Concurrent threads | 2 – 1024 | **128** |
| Test duration | 10 – 600 s | **60 s** |
| Thread ramp-up interval | 0 – 2000 ms | **50 ms** |
| Average measurement delay | 1 – 30 s | **10 s** |
| Rate smoothing window | 0.5 – 10 s | **3.0 s** |
| NIC poll interval | 200 – 5000 ms | **1000 ms** |
| Latency poll interval | 500 – 10000 ms | **1000 ms** |
| Jitter sample interval | 500 – 5000 ms | **1000 ms** |
| Jitter target host | — | **8.8.8.8** |
| Packet loss target host | — | **8.8.8.8** |
| Packet loss poll interval | 500 – 5000 ms | **1000 ms** |
| Compensation threshold | 0.3 – 0.8 | **0.5** |
| Compensation confirm window | 1 – 10 s | **3 s** |
| Adaptive start threads | 1 – adaptive ceiling | **2** |
| Adaptive thread ceiling *(derived)* | 128 / 256 / 512 / 1024 steps | **1024** |
| Web server port | 1024 – 65535 | **8080** |

> **Adaptive threads** start at the configured minimum and can scale through 128, 256, 512 and 1024. Multiple adapters share the budget. To set a fixed thread count, turn off adaptive mode.<br>
> **Web server port** is configured on the Web Server page (automatic fallback or custom). Every other parameter lives on the Settings page.<br>
> URLs in imported custom profiles go through the same SSRF validation as the Web API.

</details>

## 🗂️ Data & Configuration Files

<details>
<summary>Data location, backups and native library cache</summary>

The default data folder is `%LOCALAPPDATA%\NetSpeedTest\`. If unavailable, the app tries to copy your data to `data\` beside the executable and creates a `.portable-data` marker, leaving the original directory intact. When the marker exists, use the adjacent copy. Exit from the tray before backing up the entire active data folder.

| File | Description |
|:--|:--|
| `NetSpeedTest.db` | SQLite history and custom profiles (WAL mode + busy_timeout) |
| `appsettings.json` | The parameter override layer saved from the Settings page (atomic writes) |
| `web.json` | Web server switch, port mode and LAN access settings |
| `theme.json` / `language.json` | Theme and UI language selection |

Native libraries are verified at startup. The app tries `%LOCALAPPDATA%\NetSpeedTest.Runtime` first, then `.NetSpeedTest.Runtime` beside the executable. No temporary extraction path needs to be configured.

> Startup diagnostics go to `%LOCALAPPDATA%\NetSpeedTest\logs\startup.log`, falling back to `%TEMP%\NetSpeedTest\logs` and then the application directory. Regular debug logging still requires `--debug` and prefers `debug.log` next to the executable.

</details>

## 🏗️ Tech Stack

<details>
<summary>Dependencies, repository layout and third-party licenses</summary>

| Layer | Technology |
|:--|:--|
| Runtime | .NET 8.0-windows |
| UI framework | WPF + WPF UI 4.3.0 (Fluent title bar and controls, dark/light themes) |
| Architecture | MVVM (CommunityToolkit.Mvvm source generators + Microsoft.Extensions.DependencyInjection) |
| Real-time charts | LiveChartsCore.SkiaSharpView.WPF |
| Data persistence | Microsoft.Data.Sqlite |
| Configuration | Microsoft.Extensions.Configuration (embedded defaults + user override layer) |
| Web server | `System.Net.HttpListener` / Kestrel + embedded `wwwroot` static assets |
| Test framework | xUnit (`NetSpeedTest.Tests`) |
| AI collaboration | **DeepSeek** (AI-assisted programming) |

**Project layout**

```text
NetSpeedTest/
├─ .github/                  # CI, issue / PR templates
├─ docs/                     # GitHub Pages site, design spec and QA archive
├─ src/NetSpeedTest/         # WPF application (MVVM, services, themes)
├─ tests/NetSpeedTest.Tests/ # xUnit tests (incl. README and site contract tests)
├─ tools/                    # Docs, QA, verification and screenshot scripts
├─ NetSpeedTest.sln
└─ README.md / CHANGELOG.md
```

> The website navigation glass is powered by [hyalite](https://github.com/VII-Cae/hyalite--liquid-glass) v0.5.0 (MIT, © 2026 VII-Cae); see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for the license.

</details>

## 🛠️ Build and Publish

<details>
<summary>Build and run tests on Windows</summary>

Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0), PowerShell 7 and Node.js 20 or later. Run these commands from the repository root.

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
<summary>Publish for Windows x64 and refresh the screenshots</summary>

```powershell
pwsh -File tools/publish/publish-singlefile.ps1 -Output .\artifacts\single
pwsh -File tools/verify/verify-publish.ps1
pwsh -File tools/screenshots/capture-screenshots.ps1
```

The screenshot script renders both languages and themes with sample data in isolated WPF tests. See [tools/publish](tools/publish) for folder builds and installers.

</details>

## 📝 Changelog

**v1.4.7** updates the test screen and charts and fixes single-file startup, multi-adapter history and exports. [Bilingual changelog](CHANGELOG.md) · [All releases](https://github.com/lingyingaojue/NetSpeedTest/releases)

## ❓ FAQ

<details>
<summary>Why does latency or packet loss show -- even when the speed test works?</summary>

Speed tests and probes may use different targets and protocols. Each adapter uses its own source IPv4 address and gateway. Without an IPv4 gateway, that adapter shows `--` for LAN latency. A valid reply updates live latency immediately. Final results use valid samples after warm-up if available, or valid samples from the whole test otherwise. Across adapters, LAN and Internet latency are each averaged equally over adapters with data. Overall jitter is the highest per-adapter value.

Only a probe method that has received a reply counts toward packet loss. `Recv 4/5` means 4 replies to 5 probes, or `20.0%` loss. If every probe gets a reply, loss is `0.0%`. Once a method has worked, even a batch of timeouts counts toward the running total. Combined loss uses the sums of packets sent and received, not an average of percentages. Local send failures and probes still pending at cancellation do not count.

If neither ICMP nor UDP ever gets a reply, loss shows `--`. Try another packet loss target in Settings. The target may rate-limit or filter probes, so the result describes probes to that target, not packet loss across the entire link.

</details>

<details>
<summary>Why do the results differ from browser speed tests?</summary>

Results can vary with the server, concurrency, test length and background traffic. Run another test on an idle connection with the same server and settings.

</details>

<details>
<summary>Why does the app ask for UAC every time?</summary>

The app requests administrator rights for the web server’s network configuration. The binary is unsigned. Check the download source and checksum first. If the window does not appear, check the license dialog, system tray and startup log.

</details>

<details>
<summary>Why can't my phone reach the web console?</summary>

Check the subnet, LAN setting and displayed port. Use the computer’s LAN address. On a phone, `127.0.0.1` refers to the phone itself.

</details>

<details>
<summary>Where is the measurement history stored, and how do I back it up?</summary>

Exit from the tray and back up `%LOCALAPPDATA%\NetSpeedTest\`. In portable mode, back up `data\` and `.portable-data` beside the app.

</details>

<details>
<summary>Which Windows versions are supported, and is .NET required?</summary>

The release targets Windows 10 / 11 x64 and bundles .NET 8. Only source builds require the SDK.

</details>

## 🤝 Contributing

Code, documentation and translation contributions are welcome — please read [CONTRIBUTING.md](CONTRIBUTING.md) first.

The palette, section templates and copy rules live in [docs/design/DESIGN.md](docs/design/DESIGN.md).

- Use [Issues](https://github.com/lingyingaojue/NetSpeedTest/issues) for feature requests and bug reports
- Report security problems privately via [SECURITY.md](SECURITY.md), not in a public issue
- Follow [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) when taking part in the community

## 🤖 How This Project Is Built & AI Collaboration

**This project is made with DeepSeek AI.** **凌影傲爵 (LingYingAoJue)** led requirements design, architecture decisions and final acceptance, while **DeepSeek AI** collaborated on the implementation and documentation.

| Role | Credit |
|:--|:--|
| Design & development | 凌影傲爵 |
| AI collaboration | DeepSeek |

## 💬 Feedback & Contact

| Channel | Address |
|:--|:--|
| 🐛 Issue | <https://github.com/lingyingaojue/NetSpeedTest/issues> |
| 📧 Email | mashuo2010az@163.com |
| 💬 WeChat / QQ | Smailboy2010 |
| 👥 QQ group | See the QR code under ["Feedback & Contact"](https://lingyingaojue.github.io/NetSpeedTest/#contact) on the website |

## 📄 License

[MIT License](LICENSE) · © 2026 lingyingaojue
