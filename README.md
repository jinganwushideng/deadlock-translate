# 同频 · Deadlock 聊天翻译

[发送翻译与 Codex CLI 设置](docs/CHAT-TRANSLATION.md) 适用于完整版和精简版。Codex CLI 默认关闭，升级后可继续使用原来的快捷键。

**Deadlock翻译（死锁翻译）**：面向 Windows 的 Deadlock Chat Translator，支持游戏聊天翻译、队伍/全体双语发送和死锁术语适配。

技术结构：Panorama 游戏界面＋本地 .NET 后台＋TypeScript 设置页。翻译调用云端服务，本地不运行翻译模型。

当前开发树包含本地测试版 Full 0.7.9.1 和 Lite 0.1.5.1。系统发现新版后，退出游戏才会询问。游戏内已点过更新的，退出后直接在后台安装。详见[安装与更新流程](docs/GUI-INSTALLER.md)。

当前正式版为完整版 **0.7.9** 和精简版 **0.1.5**。QQ 反馈群 **923443423**。 [完整版更新说明](docs/UPDATE-0.7.9.md) · [精简版更新说明](docs/LITE-CHANGELOG.md)

翻译服务推荐、费用参考和模型 ID 填写要求见[使用说明](docs/USER-GUIDE.md)。

## 游戏内效果

作者提供的实际游戏截图：双语发送与聊天气泡译文。截图包含其他已安装的外观/UI Mod，其英雄头像等效果不是本翻译 Mod 提供的功能；截图中的帧率也不是本项目性能测试结果。

![双语发送：原文与英文出现在队伍聊天中](docs/images/chat-bilingual.png)

![游戏内聊天气泡下方显示中文译文](docs/images/chat-bubbles.png)

## 下载与安装

- **完整版 0.7.9** · `DeadlockTranslate-Setup-0.7.9.exe` · [夸克网盘](https://pan.quark.cn/s/c1607fa70d06) · [百度网盘](https://pan.baidu.com/s/57AtWQ03EihtRa28UXVheCA) · [GitHub](https://github.com/jinganwushideng/deadlock-translate/releases/tag/v0.7.9) · [CNB](https://cnb.cool/jinganwushideng/deadlock-translate/-/releases/tag/v0.7.9)
- **精简版 0.1.5** · `DeadlockTranslate-Lite-Setup-0.1.5.exe` · [夸克网盘](https://pan.quark.cn/s/117199cfb0ee) · [百度网盘](https://pan.baidu.com/s/5bt0tbzCMjH1QTmMHX27YUw) · [GitHub](https://github.com/jinganwushideng/deadlock-translate/releases/tag/lite-v0.1.5) · [CNB](https://cnb.cool/jinganwushideng/deadlock-translate/-/releases/tag/lite-v0.1.5) · [使用说明](docs/LITE.md)

GitHub 与 CNB 提供本版安装器和校验文件。网盘可能稍晚更新，请核对版本号和文件名。完整版旧分享仅供手动备用。 [旧夸克](https://pan.quark.cn/s/edde8867941a) · [旧百度](https://pan.baidu.com/s/5vlaAkKuSSR2eTMtVUgCWdQ)

1. 退出 Deadlock，运行安装器；第 1 步先处理本机证书，请本人在电脑前确认 Windows 弹窗。已有有效证书自动跳过重复安装。
2. 选择“安装 / 覆盖更新”。自动检测游戏、原程序目录和 Steam 账号；找不到时可手动选择或限时深层扫描。
3. 检查资源冲突和操作预览，再执行。已有安装会成套更新后台、设置页和游戏 VPK，保留个人设置、密钥和证书。
4. 首次信任证书后完整重启 Steam，从 Steam 启动游戏，在设置页配置自己的服务；包内没有 API 额度。

安装器另有修复、卸载、安装日志导出、可选管理员兼容及安装记录恢复。完整步骤和限制见 [GUI 安装器说明](docs/GUI-INSTALLER.md)。

原 ZIP + 外置 `覆盖更新.cmd` 方式仍可使用，两个文件放在一起运行更新器。手动安装方法见 [使用说明](docs/USER-GUIDE.md)；不要把 GitHub 自动提供的 Source code 当成运行包，也不要只复制运行包里的后台 EXE。

## 功能

- 聊天记录和顶部聊天气泡追加中文译文，支持所有玩家消息及自身消息开关。
- 快译、精翻、先快后精；Bing 网页通道、Azure Translator、Chat Completions 兼容接口。
- 死锁术语、中英俄外号及新旧译名适配，可选旧译名显示，可编辑、导入和导出词库。
- 左 Alt＋空格提交翻译发送，支持英文或原文＋英文、队伍和全体频道。
- 快译与精翻分别排队，共享服务并发上限；发送按频道保持顺序。
- Steam 启动选项联动后台，无需常驻监视程序或开机自启。
- 游戏内设置窗口及浏览器设置入口，密钥使用当前 Windows 用户的 DPAPI 保存。

0.5.0 新增发送预留名额、精翻请求合并/缓存、双语回显复用和连接自检。首次使用 HTTPS 需按使用说明信任本机证书并重启 Steam。

0.6.0 加入可选的接收/发送目标语言：18 个预设及自定义语言，默认仍为简体中文接收、英语发送。详见使用说明。

## 使用与开发

- [详细使用说明](docs/USER-GUIDE.md)：安装、启动选项、API 配置、快捷键及卸载。
- [给 AI 的安装说明](docs/AI-INSTALL-GUIDE.md)：证书优先、已有证书跳过、定点修改 Steam 启动项和分项验收。
- [从源码构建](docs/BUILDING.md)：工具、资源生成和打包。
- [来源与许可证范围](THIRD-PARTY-NOTICES.md)、[来源核对记录](docs/SOURCE-AUDIT.md)。
- [验证范围](docs/VALIDATION.md)、[发布到 GitHub](docs/PUBLISHING.md)。
- [参与贡献](CONTRIBUTING.md)、[隐私与安全](SECURITY.md)。

源码目录：`src/Installer` GUI 安装器，`src/Bridge` 后台，`src/Settings` 设置页，`mod` Panorama 脚本与样式，`scripts` 构建安装工具，`tests` 测试。

工作区中的正式交付统一放在 `release/版本号/`：GUI 安装器、完整运行 ZIP、外置更新器、安装说明和已解压运行目录集中在一起。`dist/` 是内部构建输出，`artifacts/` 是验证与备份，不作为用户查找最新版的入口。

## 当前限制

游戏更新可能改变 Panorama 控件和接口。自动化模拟测试不代表游戏实测通过；聊天发送、输入焦点、游戏内 HTML 点击、不同分辨率显示仍需在当前游戏版本中验证。高并发不能消除服务商限流或网络延迟，也不构成 FPS 保证。

Bing 网页通道不是稳定性有保障的正式 API，失效时不会静默改用付费服务。聊天内容会发送给你配置的翻译服务；精翻可能携带最近 6 条、60 秒内的上下文。不要把个人密钥或完整状态目录提交到仓库。

## 贡献者

感谢 [niiicrain](https://github.com/niiicrain) 通过 [PR #1](https://github.com/jinganwushideng/deadlock-translate/pull/1) 提供出装浏览器、商店配装及装备注释翻译的初始实现。当前版本在这项贡献的基础上继续开发，并保留原始提交与作者署名。

[查看全部 GitHub 贡献者](https://github.com/jinganwushideng/deadlock-translate/graphs/contributors)。

## 授权

本项目可授权的代码和文档使用 **GPL-3.0-only**，见 [LICENSE](LICENSE)。保留第三方署名，详见 [NOTICE](NOTICE)。主要游戏接入参考 BabelTower，Steam 启动方式参考 SteamWrap。

Valve 游戏资源不受本项目许可证授权：公开源码不包含反编译的原版聊天布局、生成的游戏本地化词库、游戏图标或工具二进制；构建时从使用者自己的游戏安装生成所需资源。

0.6.5 增加有界异步日志、一键导出、自定义发送快捷键/检测/监听重建，以及手动路径和限时深层安装定位。故障包不含聊天正文、译文或密钥。
