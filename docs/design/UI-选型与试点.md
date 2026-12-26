# 界面选型与 WPF UI 主界面试点

> 调研日期：2026-12-26。状态：原生桌面试点已落地（`ce0508d` 主题底座、`3c8d73f` 主窗口、`ec970a8` 按钮文字前景修复）；内置网页端仅完成选型。自动化验证与真实桌面验收边界见文末。

## 1. 先看结论

- **原生桌面首选 [WPF UI](https://github.com/lepoco/wpfui) 4.3.0**：与项目同为 WPF，正式包直接提供 `.NET 8` 版本，Windows 11 Fluent 观感与现有深/浅主题方向一致，MIT 许可可随 MIT 项目再分发。
- **内置网页控制台以后首选 [Tabler](https://github.com/tabler/tabler)**：现成的 Bootstrap 5 HTML/CSS/JS 后台模板，无需引入 React/Vue 构建链，适合替换手机/电脑浏览器远程控制页。
- 这些是界面零件库或页面模板，**不是可直接替换的完整测速软件**。业务逻辑、页面排布和 NST 品牌色仍需适配；本次只实装桌面主界面试点，网页端与其余页面不动。

## 2. 查证口径

- 星标数、最近推送日期来自 GitHub 公开仓库元数据，是 **2026-12-26 的当日快照**，会继续变化。
- `.NET 8` 适配结论来自下载 NuGet **正式稳定包**后检查包内 `lib/` 程序集目录与依赖，不只看 README；表中“含 `net8.0-windows7.0`”表示包直接带对应资产。
- 适配结论是工程判断：技术能编译/引用，不等于无需改动即可套用；除 WPF UI 外，其余候选本轮未实装、未做运行验证。

## 3. 原生 WPF 候选

| 项目 | 星标 / 最近更新 | 许可 | 正式包与适配面 | 判断、适合用法与主要风险 |
|:--|:--|:--|:--|:--|
| [WPF UI](https://github.com/lepoco/wpfui)（`lepoco/wpfui`） | 9,825 / 2026-11-17 | MIT | NuGet `WPF-UI` 4.3.0 含 `net8.0-windows7.0`，另还原传递依赖 `WPF-UI.Abstractions` 4.3.0。提供 Fluent 窗口/标题栏、导航、图标、按钮、卡片、提示条等。 | **入选并试用。** 成熟度、原生 WPF 支持、MIT 与现有 Fluent 设计方向综合最佳。风险：会改应用级控件资源并与自绘标题栏/隐式样式冲突，需要隔离迁移、保留 NST 样式优先级；不是换包即完成。 |
| [WPFDevelopers](https://github.com/WPFDevelopersOrg/WPFDevelopers) | 1,928 / 2026-12-16 | MIT | NuGet `WPFDevelopers` 0.6.0 含 `net8.0-windows7.0`。国产活跃项目，覆盖基础控件、自定义控件、主题与示例，中文文档。 | **第二选择/按需取用。** 适合补充现成控件或截图类工具；整套观感与当前外壳不同，完整换肤工程量可能大于只取所需控件。 |
| [HandyControl](https://github.com/HandyOrg/HandyControl) | 7,253 / 2026-10-15 | MIT | NuGet `HandyControl` 3.5.1 含 `net8.0`。控件齐全、社区大、资料多，适合表单、列表、对话框类工具界面。 | **稳妥的对照组。** 若重点在设置/历史/大量表单控件可优先评估；整体设计语言偏通用工具库，要改成当前 Fluent 品牌观感仍需额外样式工作。 |
| [MaterialDesignInXamlToolkit](https://github.com/MaterialDesignInXaml/MaterialDesignInXamlToolkit) | 16,315 / 2026-12-18 | MIT | NuGet `MaterialDesignThemes` 5.4.0 含 `net8.0-windows7.0`。主题、图标、控件成熟，更新活跃。 | **仅在想换 Material 风格时考虑。** 技术适配成立，但 Material 视觉身份强，容易与 NST 的 Fluent 方向、绿色主操作和蓝色强调冲突，不作为本次首选。 |
| [MahApps.Metro](https://github.com/MahApps/MahApps.Metro) | 9,844 / 2026-12-15 | MIT | NuGet `MahApps.Metro` 3.0.0 含 `net8.0-windows7.0`。窗口外壳、汉堡菜单、弹窗等成熟稳定。 | **保守备选。** 若主要诉求是成熟窗口基础功能可考虑；观感偏经典 Metro，焕新效果和与当前色板的一致性不如 WPF UI。 |
| [Panuon.WPF.UI](https://github.com/Panuon/Panuon.WPF.UI) | 1,286 / 2026-06-16 | Apache-2.0 | NuGet `Panuon.WPF.UI` 1.3.0.2 含 `net8.0-windows`。强调用附加属性做细致外观定制，有中文 Wiki。 | **小众定制备选。** 许可宽松、可定制性强；更新活跃度和生态规模小于前几项，遇到控件边界问题时可参考的资料较少。 |

### 明确不优先的候选

| 项目 | 查证事实 | 不优先原因 |
|:--|:--|:--|
| [iNKORE.UI.WPF.Modern](https://github.com/iNKORE-NET/UI.WPF.Modern) | 1,052 星、2026-11-06 仍有推送；Fluent 2 风格；最新正式包 0.11.0 提供 `net6.0-windows` / `.NET Framework` 资产，无 `net8` 专用资产。 | 许可为自定义条款而非标准 MIT：未经书面许可不得商用，分发要求开源并强制署名；与 MIT 项目的宽松再分发不匹配。 |
| [AduSkin](https://github.com/aduskin/AduSkin) | 2,222 星、2026-10-16 有推送；NuGet `AduSkin` 2.0.5 提供 `net6.0-windows7.0`/`net9`/`net10`，无 `net8` 专用资产。 | GPL-3.0 有整体开源传染义务，并入会改变 MIT 项目的分发条件；且正式包不直接面向本项目目标框架。 |
| [ModernWpf](https://github.com/Kinnara/ModernWpf) | 4,977 星、MIT、源码仍有更新；NuGet `ModernWpfUI` 最新正式包仍是 0.9.6，只有到 `net5.0-windows7.0` 的旧资产。 | 已有原生支持 `.NET 8`、更新和发布更完整的 WPF UI，不必用旧编译资产承担兼容风险。 |

## 4. 内置网页控制台候选

当前网页端是随程序内嵌的静态单页（`wwwroot/index.html`、`assets/web.css`、`assets/web.js`），无前端构建链；远程用户可能只连局域网、没有公网。若以后重做，优先无构建依赖、资源可全部本地化的模板。

| 项目 | 星标 / 最近更新 | 许可 | 特点与适配判断 |
|:--|:--|:--|:--|
| [Tabler](https://github.com/tabler/tabler) | 42,317 / 2026-12-26 | MIT | Bootstrap 5 的 HTML 仪表盘套件，README 标明 100+ 页面、7000+ 图标、深色模式、RTL，更新活跃。**首选**：布局现代、组件够多，可直接取现成 CSS/JS 与所需页面重排五个视图。风险是模板示范脚本多，需要只保留所需资源并重接现有接口。 |
| [AdminLTE](https://github.com/ColorLibHQ/AdminLTE) | 45,719 / 2026-12-10 | MIT | Bootstrap 5.3、原生 JavaScript（无 jQuery）、响应式、深浅主题。**稳妥替代**：经典后台布局和文档多；观感较传统，需按 NST 色板重做视觉。 |
| [CoreUI Free Bootstrap Admin Template](https://github.com/coreui/coreui-free-bootstrap-admin-template) | 12,277 / 2026-12-17 | MIT | Bootstrap 后台与仪表盘模板，组件齐全，更新活跃。**第三选择**：生态更偏整套商业产品线，做轻量内嵌单页时需注意只取必要文件。 |

网页端以后接入的硬约束：① 模板字体、图标、CSS、JS 全部随程序本地打包，不依赖公网 CDN；② 保留 `%%NST_TOKEN%%` / `%%NST_VERSION%%` 占位符或等价的 `nst-token`/`nst-version` meta，保留九条 API 契约、写操作会话令牌与同网段限制；③ 颜色映射到 `docs/design/DESIGN.md` 的 NST 色板；④ 本轮不改 `wwwroot`、不改接口、不新增 npm/Node 构建链。

## 5. 已实现的桌面试点

- **依赖与许可**：仅在 `src/NetSpeedTest/NetSpeedTest.csproj` 固定 `WPF-UI [4.3.0]`；NuGet 同时还原 `WPF-UI.Abstractions 4.3.0`，两者均为 MIT，已在根目录 `THIRD-PARTY-NOTICES.md` 登记。其他 NuGet、.NET、版本号不变。
- **主题与样式优先级**：`App.xaml` 依次合并 WPF UI 主题 → 控件资源 → NST `Resources/Styles.xaml`（最后优先），旧原生控件的隐式样式不删除。`ThemeService` 仍唯一驱动深/浅主题：同步 WPF UI 官方主题与品牌蓝色强调（Dark `#4CC2FF` / Light `#0067B8`），再替换 NST 色板并触发 `ThemeChanged`；`theme.json` 路径、格式和写入时机不变。
- **主窗口**：根改为 `ui:FluentWindow`（`ExtendsContentIntoTitleBar=True`、`WindowBackdropType=None` + 实色背景）；横跨全窗的 `ui:TitleBar` 只放标题与官方窗口三键。旧 `WindowStyle=None`、手写 `WindowChrome`、自绘三键及旧 `WindowHelper.ApplyWindowChrome` 主窗订阅删除。配置下拉/状态文字移到标题栏下方的原生 NST 工具行，绑定不变。
- **首页迁移范围**：侧栏 8 项改显式 `ui:Button` + `ui:SymbolIcon`，保留原顺序、命令和测速中禁用规则；空闲态三个主测速按钮改显式 `ui:Button`，用主题新增绿色语义画刷驱动正常/悬停/按下态（Dark `#238636/#2EA043/#1E7A33`；Light `#1F883D/#166B2E/#145F27`），不依赖 WPF UI 蓝色 accent；两个空闲态容器改 `ui:Card`，保留 NST 底色/描边/圆角与原绑定。测速态指标、双 LiveCharts 图表、分割线、动画、网卡详情、其他内嵌页与弹窗本轮保持原样。

## 6. 验证状态与边界

- 主题自动化测试（独立 STA 线程真实加载 WPF UI 资源）：反复 Dark→Light→Dark 时官方主题唯一、NST 色板唯一、颜色与 24 个旧样式键解析正确；临时目录保存/读回及缺失、未知、损坏文件回退；不写真实 `%LOCALAPPDATA%`。
- 主窗口结构测试只读源码锁定根类型、官方标题栏、11 个迁移按钮、2 个 Card、命令/绑定/关键 `x:Name` 及绿色主题值。独立验收第一轮发现：NST 旧隐式 `TextBlock` 样式会盖住 WPF UI 按钮模板的文字前景，造成浅色主按钮不是白字、选中项文字非品牌蓝、禁用文字未变暗；修复为 11 个按钮使用显式文本并把本地前景绑定到所属按钮实际前景，未改旧全局样式。随后新增 4 个实际 WPF 模板/视觉树断言：浅/深主题主按钮渲染纯白、选中“测速”渲染品牌蓝、禁用标签实际变淡、裸字符串阴性对照仍证明旧样式生效。
- Release 构建 0 警告 0 错误；全量自动化测试 **483 通过 / 0 失败 / 0 跳过**（基线 446 + 主题/视觉 27 + 主窗结构 10）；文档自检 23/23；现有脚本重新产出单文件 `dist\NetSpeedTest.exe`（v1.4.6 本地试点，约 176.1 MB）。
- **真实桌面边界**：本执行环境对 .NET 子进程写入用户目录/临时目录有限制，真实 exe 无法进入主窗。最终单文件包默认启动先因 .NET 单文件运行时无法创建临时解包目录而退出；把标准解包目录环境变量指向受控可写目录后能解包，但随即被既有 SQLite Error 14 启动错误挡住（故障在未改的数据库初始化路径，改动前历史基线同样存在）。因此完整真实窗口的托盘、拖动/最大化、快捷键、测速按钮、设置页保存/重启与旧页面弹窗交互未获实机确认，需在正常 Windows 桌面复核。独立测试员另用一次性隔离宿主加载真实生产 `MainWindow` 与资源，在两套主题下得到空闲态/合成测速态截图用于视觉与文字颜色检查；它不等于完整应用启动。详细结论与证据见本地交付摘要及 `.dsh-dev/qa/`（过程目录可删）。
- **既有缺陷未混入本轮**：合成测速态顶部实时指标在较大速率值时横向重叠；独立测试员用相同内存桩对比改动前基线确认同样存在，不是本次 WPF UI 迁移引入，未在本轮指标范围外顺手改动，建议另开修复。
