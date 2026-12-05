# Changelog

All notable changes to NetSpeedTest will be documented in this file.

---

## V1.4.6 (2026-12-05)

### 新增
- 新增单文件发布脚本 `tools/publish/publish-singlefile.ps1`：自动完成自包含单文件发布、大小/版本/SHA256 校验，并生成中文使用说明。
- 新增免解压的自包含文件夹版发布方式，供单文件解压受系统限制的机器使用。

### 变更
- 架构重构：`SpeedTestService` 按下载、上传、双向、多网卡、监控等职责拆分；Web 服务切换为 `WebApiDispatcher` + `IAppHost`；移除 `MainViewModel` 服务定位器；测速模式改为枚举；设置写入统一到 `SettingsStore`。
- Web 静态资源、安全校验、依赖注入容器与 API 契约补齐回归测试，自动化测试总数达到 446 个。
- 仓库文档、验收记录与发布流程整理；版本号升至 1.4.6。

### 优化
- 服务层不再直接依赖界面，启动装配路径更清晰，后续维护和扩展成本更低。
