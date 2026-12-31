# Changelog

## V1.4.7 (2026-12-31)

### 中文

- 单文件版启动时校验并修复运行库，解决临时解包目录不可用时的闪退。
- 重做测速首页与实时图表，可折叠侧栏，支持中英文和深浅主题。
- 改进多网卡调度与延迟、抖动和丢包统计，区分未测与实测零值。
- 整批保存多网卡历史，导出 JSON 或 CSV 时保留所选批次，写入失败时保护原文件。
- 修复 Web 状态更新顺序、无效配置恢复，以及路由追踪、MTU、时间戳和 Base64 输入处理。
- 官网和中英文 README 改用新版桌面截图，增加六页预览、快速上手与 SHA-256 校验说明。

**升级前**请从托盘退出程序，备份实际数据目录。使用便携模式时，保留同目录的 `.portable-data` 和 `data`。本版继续使用现有数据库格式和 12 项 REST 操作。

### English

- The single-file app verifies and repairs its native libraries and starts even when the temporary extraction folder is unavailable.
- The new test screen and live charts support a collapsible sidebar, English and Chinese, and light and dark themes.
- Improved multi-adapter scheduling and latency, jitter and packet loss measurements. Missing readings stay distinct from measured zeroes.
- History saves each multi-adapter batch together. JSON and CSV exports keep the selected results and protect existing files if a write fails.
- Fixed out-of-order web updates, recovery from invalid settings, and issues with traceroute, MTU, timestamp and Base64 tools.
- The website and both READMEs now show six real desktop views and include quick-start and SHA-256 verification instructions.

**Before upgrading**, exit from the system tray and back up the active data directory. For portable setups, keep `.portable-data` and `data` together. The database format and all 12 REST operations remain compatible.

[历史版本 · Previous releases](https://github.com/lingyingaojue/NetSpeedTest/releases)
