# NetSpeedTest 仓库视觉规范（NST Design System）

README（中/英）、GitHub Pages 官网和应用截图共用同一套产品事实。首页优先回答「能测什么、怎么看结果、怎样下载」，完整参数、接口与发版信息按需展开。改版或发版时先核对本文，再同步页面和测试。

## 1. 品牌与色板

延续桌面应用的绿色操作按钮、蓝色下载曲线、粉色上传曲线。以下是官网 `docs/assets/site.css` 中的主题值；桌面截图以 WPF 实际渲染为准，不做调色。

| 语义 | 浅色 | 深色 | CSS 变量 |
|:--|:--|:--|:--|
| 背景 | `#fafbfe` | `#10141c` | `--bg` |
| 卡片 | `#fff` | `#1b212c` | `--surface` |
| 分区 | `#f0f4fb` | `#161c27` | `--tint` |
| 描边 | `#dce2eb` | `#303b4d` | `--line` |
| 正文 | `#141c2c` | `#f5f7ff` | `--text` |
| 次要文字 | `#516078` | `#b3bfd2` | `--muted` |
| 强调、链接、焦点 | `#0067b8` | `#61c5ff` | `--accent` |
| 下载 | `#0078d4` | `#4cc2ff` | `--download` |
| 上传 | `#c2397f` | `#ff7ac3` | `--upload` |
| 主操作 | `#177839` | `#21823f` | `--primary` |
| 主操作悬停 | `#10622d` | `#1b7136` | `--primary-hover` |

README 的 8 枚徽章依次为 CI、Release、License、Platform、.NET 8、Downloads、Stars、AI（DeepSeek）。CI 用工作流原生徽章，其余用 `flat-square`。

## 2. 字体与排版

- 正文 `16px/1.7`，优先 Segoe UI Variable Text、Segoe UI、Microsoft YaHei UI、PingFang SC 和系统字体；代码使用 Cascadia Code、Consolas 或等宽回退，不加载远程字体。
- 首页产品名 `clamp(2.3rem, 10.3vw, 5.4rem)/1.1`，二级标题 `clamp(1.75rem, 3.4vw, 2.65rem)`，三级标题 `clamp(1.2rem, 2.2vw, 1.55rem)`。中英文均须在 320px 宽度可读。
- 中英文之间留空格，使用 `128 线程`、`.NET 8`、`60 s`、`1000 ms`、`Mbps` 等统一写法。

## 3. 页面布局与动效

- 正文宽度上限 1160px，截图上限 1000px，边距 `clamp(16px, 5vw, 64px)`，区块间距 `clamp(64px, 8vw, 104px)`。
- 首屏放版本、产品名、一句话定位、Windows 下载和预览入口，以及一张 16:9 的真实测速窗口。注明样例数据，不以虚构动画或计数器代替应用截图。
- ≤850px 时图文改为单列、图库切为三列按钮；≤380px 时按钮改为两列。表格与命令行可在本区横向滚动，页面本身不能横向溢出。
- 只有在用户未要求减少动态效果且未指定 `?motion=off` 时才启用平滑滚动和短过渡。交互控件必须有键盘焦点样式。

### 3.1 顶栏液态玻璃（hyalite）

- `.site-header` 顶部吸附，宽度上限 1184px，最小高度 58px，距顶 10px；≤560px 时改为 52px 和 8px。装饰层 `.nav-glass#navGlass` 不接受输入，不占用导航焦点。
- 使用本地 [hyalite](https://github.com/VII-Cae/hyalite--liquid-glass) v0.5.0（MIT，固定提交 `b9f2719…`）。仅在支持引擎、未禁用玻璃、未要求减少透明度时挂载。无法使用时保留 CSS 霜化背景；强制颜色模式隐藏装饰层。
- `.is-scrolled` 只增强背景，不改变尺寸。≤1000px 且脚本可用时菜单折叠。Esc 逐级关闭「技术资料」和主菜单，并恢复焦点；未启用脚本时保留可用的普通导航。
- 上游版本和许可见 `docs/assets/vendor/hyalite.js`、`docs/assets/vendor/hyalite.LICENSE` 与 [THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md)。

## 4. 章节模板

官网以下表为序，`id` 与 `data-section` 同名。导航覆盖前八项，快捷键、接口和技术架构收在「技术资料」下。中英文 README 覆盖同名章节，但快速开始、下载靠前，另设数据与配置文件、构建与发布、常见问题、参与贡献、AI 协作和许可证。

| key | 中文 H2 | English H2 |
|:--|:--|:--|
| features | 核心特性 | Core Features |
| screenshot | 界面预览 | Screenshots |
| toolbox | 网络工具箱 | Network Toolbox |
| reference | 快捷键与参数 | Shortcuts & Parameters |
| api | Web 控制台与 REST API | Web Console & REST API |
| architecture | 技术架构 | Tech Stack |
| changelog | 更新日志 | Changelog |
| download | 下载 | Download |
| contact | 反馈与联系 | Feedback & Contact |

## 5. 功能介绍

README 用六个用户问题说明场景，官网用三组图文，每组两个标题，不重复堆叠相同的功能清单。

| 场景 | 中文 | English |
|:--|:--|:--|
| 选择连接 | 多网卡并行测速 | Test adapters together |
| 选择连接 | 自适应线程 | Adaptive threads |
| 测速进行中 | 实时速率曲线 | Live transfer rates |
| 测速进行中 | 网络质量监测 | Network quality |
| 保存结果 | 历史记录与导出 | Review and export results |
| 保存结果 | Web 控制台 | Web console |

### 网络质量的计算方式

以下五条须与官网折叠说明、两份 README 逐条对应：

- 每张网卡独立探测，首次并行尝试 ICMP、UDP 和 TCP 443/80
- 延迟按周期采样，连续 3 次失败后清空实时值并重选探测方式
- 抖动取同一网卡相邻有效往返时间的平均绝对差
- 丢包探测每批错开发送 5 包，优先 ICMP，不可测时改用 UDP
- 丢包率按实际收发数计算，目标从未响应时显示 -- 而非 100%

英文对照：

- Each adapter initially tries ICMP, UDP and TCP 443/80 in parallel
- Latency is sampled periodically. Three consecutive failures clear the live value and trigger reselection
- Jitter is the mean absolute difference between consecutive valid round trips on the same adapter
- Loss probes are staggered in batches of 5, using ICMP first and UDP if ICMP is unavailable
- Loss uses actual packet counts. A target that never replies shows -- instead of 100%

## 6. 应用截图与分享图

- `docs/assets/screenshots/{view}-{lang}-{theme}.png`：视图依次是 `home`、`running`、`history`、`settings`、`tools`、`server`，语言 `zh` / `en`，主题 `light` / `dark`，共 24 张 1280×720 图片。
- 用隔离的 WPF 渲染宿主生成，禁止使用真实用户的网卡信息、历史或个人路径。示例中的两张网卡合计下载 286.4 Mbps、上传 42.7 Mbps，实时图须包含两条有效曲线。
- 首图用 `running`，标记 `fetchpriority="high"`；非首屏图片按需加载。切换语言或主题时同步首图、图文、图库原图链接与替代文本。
- 分享图 `docs/assets/og-cover.png` 为 1200×630，取中文浅色首页和实时测速窗口。Open Graph、Twitter 共用版本化 URL，生成方式见 §11。

## 7. 事实表（必须与源码一致，测试会校验）

### 7.1 可调参数（README 主文档与官网 `#paramTable` 共用）

范围来自 `src/NetSpeedTest/Views/SettingsWindow.xaml` 滑块，默认值来自 `src/NetSpeedTest/appsettings.json`。

| data-param | 中文标签 | English label | 范围 | 默认 |
|:--|:--|:--|:--|:--|
| ThreadCount | 并发线程数 | Concurrent threads | 2 – 1024 | 128 |
| TestTimeoutSec | 测速时长 | Test duration | 10 – 600 s | 60 s |
| ThreadRampUpMs | 线程启动间隔 | Thread ramp-up interval | 0 – 2000 ms | 50 ms |
| AverageDelaySec | 平均计量延迟 | Average measurement delay | 1 – 30 s | 10 s |
| RateWindowSec | 速率平滑窗口 | Rate smoothing window | 0.5 – 10 s | 3.0 s |
| NicPollIntervalMs | 网卡轮询间隔 | NIC poll interval | 200 – 5000 ms | 1000 ms |
| LatencyPollIntervalMs | 延迟轮询间隔 | Latency poll interval | 500 – 10000 ms | 1000 ms |
| JitterPollIntervalMs | 抖动采样间隔 | Jitter sample interval | 500 – 5000 ms | 1000 ms |
| JitterTargetHost | 抖动探测主机 | Jitter target host | — | 8.8.8.8 |
| PacketLossTargetHost | 丢包率监测地址 | Packet loss target host | — | 8.8.8.8 |
| PacketLossPollIntervalMs | 丢包率轮询间隔 | Packet loss poll interval | 500 – 5000 ms | 1000 ms |
| CompensationThreshold | 补偿阈值 | Compensation threshold | 0.3 – 0.8 | 0.5 |
| CompensationConfirmSec | 确认时长 | Compensation confirm window | 1 – 10 s | 3 s |
| AdaptiveStartThreads | 自适应起始线程数 | Adaptive start threads | 1 – 自适应上限 | 2 |
| (derived) | 自适应线程上限 *(派生)* | Adaptive thread ceiling *(derived)* | 128 / 256 / 512 / 1024 阶梯 | 1024 |
| (port) | Web 服务器端口 | Web server port | 1024 – 65535 | 8080 |

> 官网参数表把「自适应起始线程数」的范围写作 `1 – 1024`（派生上限的默认值），中英文一致；README 保留「1 – 自适应上限」的语义写法。派生上限和端口不算入 14 项 `data-param`。

### 7.2 网络工具箱（18 项，名称以程序本地化资源为准）

Ping · DNS 查询 · HTTP 请求 · 路由追踪 · 端口测试 · MTU 探测 · DNS 对比 · IP 归属 · 公网 IP ·
SSL 证书 · HTTP Header · 子网计算 · 带宽换算 · 时间戳 · 文本哈希 · Base64 · UUID 生成 · NAT 检测

英文：Ping · DNS Query · HTTP Request · Traceroute · Port Test · MTU Probe · DNS Compare · IP Geo ·
Public IP · SSL Certificate · HTTP Header · Subnet Calculator · Bandwidth · Timestamp · Hash ·
Base64 · UUID · NAT Detection

### 7.3 REST API（12 项操作、9 条路由）

`GET /api/status` · `GET /api/adapters` · `POST /api/adapters/select` · `GET /api/profiles` ·
`POST /api/profiles` · `GET /api/history` · `DELETE /api/history` · `GET /api/settings` ·
`POST /api/settings` · `POST /api/test/start` · `POST /api/test/stop` · `GET /api/server`

`DELETE /api/history` 必须明确指定 `?id=记录编号` 或 `?all=true`，不带参数返回 400。删除配置时向 `POST /api/profiles` 提交 `id` 和 `"delete": true`。非回环写请求需要当前会话的 `X-NST-Token`。

## 8. 官网 DOM 契约

- 静态 HTML 使用中文和浅色图片。`assets/preferences.js` 在样式前读取网址参数、保存偏好、浏览器语言和系统主题；无存储权限时切换仍须生效。`?lang=zh|en`、`?theme=light|dark`、`?motion=off`、`?glass=off` 可单独使用。
- 中文直接写在 HTML 中；英文放入 `#i18n-data` 的 `en` 字典，使用 `data-i18n`、`data-i18n-alt` 和 `data-i18n-aria`，避免向翻译文本注入 HTML。标题与描述也随语言切换。
- `#siteVersion`、`hero.badge`、`.version-tag` 共用项目版本号。更新日志只展示当前版，与中英文发布说明一致。
- 标题用 `section.{key}.title`。工具箱、快捷键与参数、接口、技术架构、更新日志使用原生 `details` / `summary`，锚点直达时自动展开。`#paramTable` 每行用 `data-param`，`#toolboxGrid` 每项用 `data-tool`，接口行用 `data-method`。
- `#views` 的 `data-view` 链接在脚本可用时增强为键盘可操作的标签页；`data-screen` 图片链接可唤起 `#viewer`，支持切图、缩放、查看原图和 Esc 关闭。没有脚本或原生对话框支持时保留原图链接。
- 下载按钮与 `.sha256` 指向同一发布渠道。中文使用说明链接到仓库文档，英文使用说明链接到英文 README。页脚保留 `.footer-credit` 署名。
- 图片、样式、字体和脚本不依赖远程资源。`404.html` 用 `/NetSpeedTest/` 作为基址，嵌套路径也能加载本地资源和返回首页；禁止索引错误页。

## 9. README 契约（`README.md` / `README.en.md`）

1. 居中头部用 80×80 图标、产品名、定位、徽章、语言和下载入口。紧接 `picture` 实时图、三步快速开始和流量提示。其余五个视图按语言匹配主题。
2. 目录、技术明细使用原生折叠，`summary` 保持简短，不隐藏快速开始。目录标题与实际标题完全一致；锚点遵循 GitHub 规则。
3. 两种语言的标题、表格、列表、代码围栏、图片与折叠块一一对应。所有相对链接和图片必须存在，不能引入个人路径。
4. 徽章含 `release-v{版本}`，更新日志含 `当前版本 **v{版本}**` / `Current version: **v{版本}**`。保留 DeepSeek AI 制作说明、项目署名和许可证。
5. 工具箱、参数和 REST 操作以 §7 为准，方法和路径分别用反引号包裹。同步更新官网、英文版及相关测试。
6. README 和官网的 HTML、CSS、业务 JS 采用 UTF-8 无 BOM，CRLF、单个结尾换行。第三方脚本遵循上游格式。

## 10. 文案规范

- 中文为主、英文镜像，术语与程序一致（「下载测速 / 上传测速 / 双向测速」「网卡」「节点」）。仅承诺可验证的事实，不把演示数据写作实测值。
- 首次运行说明须区分授权、许可协议、托盘退出和便携模式。明确测速流量成本、服务限额与共享线路对多卡结果的影响。
- 未收到有效探测回复时显示 `--`，不写作 100% 丢包；收到全部回复才显示 `0.0%`。局域网访问说明须标明可信网络、同网段及写请求限制。

## 11. 发版检查清单

1. 对齐 `src/NetSpeedTest/NetSpeedTest.csproj` 版本、关于页、更新日志、双语 README、官网和校验清单链接。
2. 若桌面界面变更，运行 `powershell -NoProfile -ExecutionPolicy Bypass -File tools/screenshots/capture-screenshots.ps1`，复核 24 张截图及曲线。若更新 hyalite，按第三方声明同步许可与测试。
3. 运行 `dotnet test -c Release` 和 `powershell -NoProfile -ExecutionPolicy Bypass -File tools/docs/verify-docs.ps1`。
4. 浏览器回归需要 Node.js、`playwright-core` 和本机 Edge。以下命令将测试依赖装入忽略目录，不改变产品依赖。可用 `BROWSER_CHANNEL=chrome` 选择已安装的 Chrome。

```powershell
npm install --prefix .dsh-dev/site-check --no-save --ignore-scripts playwright-core@1.57.0
$env:NODE_PATH = (Resolve-Path .dsh-dev/site-check/node_modules).Path
node tools/docs/verify-site.cjs
# 只有在需要更新分享图时才执行：
node tools/docs/verify-site.cjs --update-cover
```

浏览器脚本在本机拦截请求并读取 `docs/`，无需启动服务器。覆盖 320–1440px、24 张图库图片、键盘交互、偏好、禁用存储、嵌套 404 和无脚本访问。常规验证不改写图片。

5. 运行 `powershell -NoProfile -ExecutionPolicy Bypass -File tools/verify/verify-publish.ps1`，验证单文件和文件夹版、SHA-256、升级保护、ZIP 内容与候选附件隔离。测试包随验证结束清理。
6. 用 `tools/publish/publish-singlefile.ps1` 生成单文件版并验收。运行 `powershell -NoProfile -ExecutionPolicy Bypass -File tools/publish/stage-release.ps1 -Source dist`，将已验收的构建整理到 `dist/release/v<版本>/`。如果验收目录不是 `dist`，请传入实际目录。脚本不覆盖已有候选；复验另一构建时用 `-ReleaseRoot` 指定仓库内的新目录。
7. 仅在获准发布后，将该版本目录内的 `NetSpeedTest.exe`、`NetSpeedTest.exe.sha256`、`USAGE.txt` 加入同一份 Release 草稿。不要上传整个运行目录或备用 ZIP。核对版本与摘要后再发布并设为 Latest，验证 `releases/latest/download/` 的三个附件，最后上线指向新版的下载页并复查链接。

## 12. 仓库结构

```text
src/NetSpeedTest/           # WPF 主程序
tests/NetSpeedTest.Tests/   # xUnit 测试
docs/                       # GitHub Pages 官网（发布根）、设计规范与 QA 归档
tools/                      # docs / qa / verify / screenshots / publish 脚本
```

官网相对资源路径 `assets/...` 对应仓库中的 `docs/assets/...`。移动路径时同步 README 项目树、解决方案、CI、工具脚本与 `RepositoryLayoutTests`。
