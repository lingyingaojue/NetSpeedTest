# Changelog

All notable changes to NetSpeedTest will be documented in this file.

---

## V1.4.5 (2026-11-29)

### 新增
- 新增社区规范：`CONTRIBUTING.md`、`SECURITY.md`、`CODE_OF_CONDUCT.md`，以及 GitHub Issue / PR 模板。
- 新增 GitHub Actions CI（`windows-latest` + .NET 8）：restore / build / test 与 `tools/docs/verify-docs.ps1` 文档自检。
- 新增 `.editorconfig`、`.gitattributes` 与 `docs/qa/` 历史 QA 证据归档（由 `qa-results/netspeedtest-coreqa/` 迁移）。

### 修复
- 修复 NAT 类型检测在 STUN 服务器无响应（UDP 被拦截或服务器不可达）时无限等待、界面长期停在「检测中...」的问题：所有 STUN 交互改为带超时与取消的批量探测，检测设有 15 秒总时限，超时或全部不可达时也会输出「无法判断」结论。
- 修复 NAT 映射行为误判：多个 STUN 服务器改为共享同一本地源端口探测，端口一致才判「锥形」、不一致判「对称型」，仅 1 个映射时明确「无法判断」；端口保留直接对比真实源端口，不再固定占用 50901。
- 修复 Hairpin 自返使用新建端口导致必然失败、STUN over TCP 响应解析错位导致恒报不可用的问题；自定义 STUN 服务器现在同时用于 UDP/TCP 探测。
- 默认 STUN 服务器更新为 Google、Cloudflare、芒果TV、哔哩哔哩，提升国内网络下的可达性。

### 优化
- 官网顶栏改用 vendored hyalite v0.5.0 液态玻璃材质：Chromium 下真实折射，Safari / Firefox 与 `?glass=off` 回落霜化玻璃。

### 变更
- 仓库结构按 `src` / `tests` / `docs` / `tools` 重新分类：应用与测试分别迁入 `src/`、`tests/`，官网迁入 `docs/` 并作为 GitHub Pages 根目录，工具脚本按用途分组。
- 仓库展示改版：统一 README / 官网模板、新增社区规范与 CI、整理 docs 目录。
- CHANGELOG 小节标题统一为「新增 / 修复 / 优化 / 变更」，不再使用 emoji 前缀。
