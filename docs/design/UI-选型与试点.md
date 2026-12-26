# 界面选型与 WPF UI 主界面试点

> 状态：主题底座（UI-1）与主窗口外壳/测速首页迁移（UI-2）已在源码落地并通过 Release 构建、结构与资源级自动化测试；真实桌面视觉/交互验收尚未完成，由后续独立 QA 记录。本文件只记录选型结论与边界，不把自动化测试当作 GUI 验收。

## 选型结论

| 范围 | 首选 | 理由与边界 |
|:--|:--|:--|
| WPF 桌面端 | **WPF UI 4.3.0**（`lepoco/wpfui`） | 原生的 WPF Fluent 主题与控件资源（`ThemesDictionary` / `ControlsDictionary`），适配现有 WPF + .NET 8，MIT 许可；以 NuGet 固定版本 `[4.3.0]` 引入，可整体回退。 |
| 内置网页端（以后） | **Tabler** | 仅在后续重做内置 Web 控制台时评估；本轮不引入，也不改 `wwwroot` 或前端构建链。 |
| 不采用 | iNKORE、AduSkin 等 | 许可条款与再分发条件存在风险，不作为本项目的默认依赖。 |

## 本轮（主题底座）已实现

- `src/NetSpeedTest/NetSpeedTest.csproj` 仅新增固定版本 `WPF-UI [4.3.0]`；NuGet 同时还原其传递依赖 `WPF-UI.Abstractions 4.3.0`，许可登记见仓库根目录 `THIRD-PARTY-NOTICES.md`。
- `App.xaml` 按官方方式合并 `ui:ThemesDictionary Theme="Dark"`、`ui:ControlsDictionary`，最后合并现有 `Resources/Styles.xaml`；NST 旧隐式样式保持优先，不删除旧样式让 WPF UI 全局接管。保留 `ShutdownMode="OnExplicitShutdown"`。
- `ThemeService` 仍是唯一主题入口与持久化入口：`Apply` 先更新 WPF UI 官方主题（`updateAccent:false`），再以品牌蓝同步 WPF UI 强调色（深色 `#4CC2FF`、浅色 `#0067B8`），随后按原逻辑替换 NST 深/浅色板，最后触发 `ThemeChanged`。`theme.json` 格式、保存路径与事件签名不变。
- `Themes/Light.xaml` 仅将 `AccentBrush` 对齐为品牌浅色蓝 `#0067B8`，使旧 NST 控件与新 WPF UI 控件的强调色一致；其他旧色板值暂不改动。

## 后续与未验证项

- UI-2 已将 `MainWindow.xaml` 根改为 `ui:FluentWindow`（`ExtendsContentIntoTitleBar="True"`、`WindowBackdropType="None"` + 实色 `BackgroundBrush`），用横跨全窗的 `ui:TitleBar` 承担标题与官方三键；旧 `WindowStyle="None"`、手写 `WindowChrome`、自绘三键和旧的 `WindowHelper.ApplyWindowChrome` 订阅均已删除。原配置标签/ComboBox/状态文字移到标题栏下方的原生 NST 工具行，绑定不变。
- 侧栏 8 项改为显式 `ui:Button` + `ui:SymbolIcon`，顺序、原命令、`IsEnabled={Binding IsTesting, Converter={StaticResource BoolInverter}}` 与蓝色选中项观感保留；空闲态三个主测速按钮改为显式 `ui:Button`，使用 `Themes/*.xaml` 新增的绿色语义画刷（深色 `#238636/#2EA043/#1E7A33`，浅色 `#1F883D/#166B2E/#145F27`），WPF UI accent 仍是品牌蓝。空闲态网卡选择与最近结果容器改为 `ui:Card`，保留 NST 底色/描边/圆角/内边距与全部子元素绑定；最近结果导出按钮保留原生 NST `Button`。测速态指标、双 LiveCharts 图表、拖拽分割线、动画、网卡速率/详情与取消按钮未迁移，仍用现有 NST 样式/绑定。
- 自动化测试中，`ThemeIntegrationTests` 的独立 STA 用例加载真实 WPF UI 资源字典并验证映射、切换、回退与 NST 样式优先级；新增 `MainWindowUiStructureTests` 只读源码，锁定主窗口结构、迁移控件、命令/绑定、绿色画刷与旧样式未被删除。它们不启动真实应用窗口、数据库或托盘。
- 真实窗口截图、交互与重启恢复需在后续由独立测试人员按计划验收；受环境限制无法启动真实成品时应如实记为 BLOCKED，而不是由构建成功推断界面已验收。
