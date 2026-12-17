# 仓库工作指引

## 按任务查阅

- 工程结构、数据迁移、备份契约、检查命令及发布格式见[开发说明](docs/DEVELOPMENT.md)。Web 和 Windows 分别有[Web 工程说明](docs/web/DEVELOPMENT.md)与[Windows 工程说明](docs/windows/DEVELOPMENT.md)。
- 修改界面时，先读[公共设计准则](docs/DESIGN.md)及对应平台的 [Android](docs/design/ANDROID.md)、[iOS](docs/design/IOS.md)、[Web](docs/design/WEB.md) 或 [Windows](docs/design/WINDOWS.md) 准则。
- 插件字段、方法和权限见[插件协议](docs/SOURCE_API.md)。新增或大改插件使用[新增站点技能](.agents/skills/add-source/SKILL.md)，实测使用[验证技能](.agents/skills/verify-source/SKILL.md)，发布前使用[发布检查技能](.agents/skills/release-check/SKILL.md)。

## 修改边界

- 修改前检查工作区，保留已有改动。迁移应保全账号、站点会话、书库、进度、配置和下载；备份范围以开发说明为准。
- 站点业务规则放在 `assets/sources/`，通用网络、缓存、图片处理与隔离能力放在框架。保留 TLS 校验、源隔离、跨域重定向限制及 Cookie 分区。
- 自动诊断只记录各端诊断实现（[Android](clients/android/app/src/main/kotlin/com/hentaipark/hentai_park/RuntimeJournal.kt)、[Windows](clients/windows/src/Park.Core/Diagnostics/AppLog.cs)、[Web](clients/web/apps/api/src/diagnostics-log.ts)）允许的字段和文案。仅使用演示数据编写示例。测试、复现脚本、抓包和验证产物使用被 Git 忽略的根目录 `test/`。凭据、会话、备份和原始日志不得进入仓库或发布附件。
- 修改插件时同步脚本和清单版本，核对共享模板影响的所有插件。界面文案使用目标端的本地化接口并同步八语言键和占位符。站点内容与用户输入保留原文。

## 文档与验证

- README 服务于下载、上手和了解风险；平台限制、部署和站点能力写入对应专题。契约和构建流程写入工程文档，agent 的操作顺序写入技能。已有译本同步受影响的事实和链接。
- 根据改动选择验证。报告复现条件、改动后的结果和未验证范围。文档变更检查相对链接、锚点、表格、代码块及 `git diff --check`。提交、打标签、推送和发布遵守当前任务的授权范围。
