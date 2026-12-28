# 第三方组件声明 · Third-Party Notices

本文件登记需要单独声明许可的第三方组件：官网顶栏使用的液态玻璃引擎 **hyalite**、WPF 应用界面库 **WPF UI 4.3.0** 及其传递依赖 **WPF-UI.Abstractions 4.3.0**，以及主窗口布局与控件样式复用来源 **Tidewrench**。
WPF 应用的其他 NuGet 依赖与内置 Web 控制台的依赖见 `src/NetSpeedTest/NetSpeedTest.csproj` 与 NuGet 包清单，不在此文件重复。

This file lists the third-party components with dedicated license notices: **hyalite**, the liquid-glass
engine used by the website navigation bar, the WPF app's UI library **WPF UI 4.3.0** together with
its transitive dependency **WPF-UI.Abstractions 4.3.0**, and **Tidewrench**, whose layout and control styles
are reused by the main window. Other NuGet dependencies of the WPF app and the
dependencies of the embedded web console are declared in `src/NetSpeedTest/NetSpeedTest.csproj` and the
NuGet package manifest, and are not repeated here.

---

## hyalite

| 项 | 值 |
|:--|:--|
| 上游仓库 | <https://github.com/VII-Cae/hyalite--liquid-glass> |
| 版本 | v0.5.0 |
| 固定 commit | `b9f27192a7256bf5295bf027b582b86864f9b59d` |
| 文件 blob | `f0159b111a8d2132463480cdc8adb8f4d347603a`（`hyalite.js`，51,559 B） |
| 本仓库路径 | `docs/assets/vendor/hyalite.js` |
| 许可证全文 | [docs/assets/vendor/hyalite.LICENSE](docs/assets/vendor/hyalite.LICENSE) |
| 用途 | 官网 `#navGlass` 顶栏玻璃的折射滤镜（Chromium 生效，其余浏览器走 CSS 兜底） |
| 许可 | MIT © 2026 VII-Cae (VII) |

### 升级步骤

1. 按新的上游 commit 重新取回 `hyalite.js` 与 `LICENSE`，保持字节级一致（不要手改）；
2. 更新本文件的版本、commit、blob 与 `docs/assets/vendor/hyalite.LICENSE`；
3. 如 API 有变化，同步 `docs/assets/site.js` 的挂载参数与 `docs/design/DESIGN.md` §3.1；
4. 跑 `dotnet test tests\NetSpeedTest.Tests\NetSpeedTest.Tests.csproj --filter "FullyQualifiedName~SiteTemplateTests"` 与 `tools/docs/verify-docs.ps1`；
5. 用 headless Edge 复核置顶 / 滚动 / 浅色 / 移动端 / `?glass=off` 五种状态。

---

## MIT License（hyalite）

Copyright (c) 2026 VII-Cae (VII)

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

---

## WPF UI

| 项 | 值 |
|:--|:--|
| 上游仓库 | <https://github.com/lepoco/wpfui> |
| 版本 | 4.3.0（本仓库固定为 `[4.3.0]`） |
| NuGet 包 | `WPF-UI` 4.3.0（本应用使用 `lib/net8.0-windows7.0`） |
| 固定 commit | `153baadeaf475875a81a4605881ca5c2dbe53972`（NuGet nuspec 的 repository commit） |
| 本仓库引用 | `src/NetSpeedTest/NetSpeedTest.csproj` 的 `<PackageReference Include="WPF-UI" Version="[4.3.0]" />` |
| 用途 | WPF 主界面 Fluent 试点：官方主题字典与控件资源字典（`ThemesDictionary` / `ControlsDictionary`），深/浅色由 `ThemeService` 驱动 |
| 许可 | MIT © 2021-2025 Leszek Pomianowski and WPF UI Contributors. <https://lepo.co/> |

## WPF-UI.Abstractions

| 项 | 值 |
|:--|:--|
| 上游仓库 | <https://github.com/lepoco/wpfui> |
| 版本 | 4.3.0（`WPF-UI 4.3.0` 的传递依赖，随主包同版本还原） |
| NuGet 包 | `WPF-UI.Abstractions` 4.3.0（本应用使用 `lib/net8.0`） |
| 固定 commit | `153baadeaf475875a81a4605881ca5c2dbe53972`（与 `WPF-UI` 4.3.0 同源） |
| 本仓库引用 | 无直接 `PackageReference`；由 `WPF-UI` 4.3.0 传递引入 |
| 用途 | WPF UI 的抽象接口程序集，随主包一同分发 |
| 许可 | MIT © 2021-2025 Leszek Pomianowski and WPF UI Contributors. <https://lepo.co/> |

> 上游 `WPF-UI 4.3.0` 包内另附 `ThirdPartyNotices.txt`，列出其包含的第三方组件（VirtualizingWrapPanel、Fluent UI System Icons、.NET WPF、Microsoft UI XAML、Segoe Fluent Icons 字体）的版权与许可；这些组件不直接出现在本仓库源码中，再分发二进制时应保留上游声明。

## MIT License（WPF UI 与 WPF-UI.Abstractions）

以下为 `WPF-UI 4.3.0` 与 `WPF-UI.Abstractions 4.3.0` NuGet 包内 `LICENSE.md` 的许可全文（两包相同）。

MIT License

Copyright (c) 2021-2025 Leszek Pomianowski and WPF UI Contributors. https://lepo.co/

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

---

## Tidewrench

| 项 | 值 |
|:--|:--|
| 上游仓库 | <https://github.com/OlegChe77/tidewrench> |
| 用途 | NetSpeedTest 主窗口 68 DIP 图标栏、顶部页头、卡片/指标布局、深/浅色调色板与 NavButton / Card / Button 等控件样式的复用与适配来源 |
| 本仓库对应文件 | `src/NetSpeedTest/Views/MainWindow.xaml`、`src/NetSpeedTest/Themes/Dark.xaml`、`src/NetSpeedTest/Themes/Light.xaml`、`src/NetSpeedTest/Resources/Styles.xaml` |
| 应用内声明 | 「开源许可」页面（`Views/OpenSourceLicensesPage.xaml`） |
| 许可 | MIT © 2026 OlegChe77 |

## MIT License（Tidewrench）

Copyright (c) 2026 OlegChe77

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
