# 界面选型与 WPF UI 主界面试点

> 状态：主题底座已落地；主窗口迁移与真实桌面视觉验收尚未开始。本文件只记录选型结论与边界，不把自动化资源测试当作 GUI 验收。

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

- 下一批才迁移 `MainWindow` 到 `ui:FluentWindow`、官方标题栏/图标与主操作绿色品牌按钮；本轮未改 `MainWindow.xaml` / `MainWindow.xaml.cs`。
- 自动化测试用独立 STA 线程加载真实 WPF UI 资源字典并验证映射、切换、回退与 NST 样式优先级；它不启动真实应用窗口、数据库或托盘。
- 真实窗口截图、交互与重启恢复需在后续由独立测试人员按计划验收；受环境限制无法启动真实成品时应如实记为 BLOCKED，而不是由构建成功推断界面已验收。
