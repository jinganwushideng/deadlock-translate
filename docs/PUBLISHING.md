# 发布到 GitHub 和 CNB

## 生成增补包

先冻结上一版和本版同一发行类型的正式安装器。两个 EXE 旁都应有同名的 `.exe.sha256`，内容为校验值和完整文件名。以下变量分别指向旧 EXE、新 EXE 和本版待上传附件目录。

```powershell
python -B scripts/build_delta.py --base $OldSetup --target $NewSetup --out $Assets
```

Full 用 `DeadlockTranslate-Setup-旧版本-to-新版本.dltpatch`，Lite 用 `DeadlockTranslate-Lite-Setup-旧版本-to-新版本.dltpatch`。将生成的文件及同名 `.sha256` 和完整安装器、安装器校验文件一起发布到 GitHub 与 CNB 对应标签，两个站点使用同一份文件。原有全量附件保留。增补包超过完整包的 80% 时会跳过。没有可信基准时仅发完整包。旧客户端首次升级会下载完整包。

客户端仅在用户确认更新后才请求匹配当前版和目标版的增补包。它会验证基准、增补包和目标 EXE，按版别隔离，在临时文件中还原，完成后再进入原安装流程。完整包校验值冲突时停止更新。增补包失败会回退完整包，用户取消时不会回退。仍需预留完整安装器及安装时解压所需的磁盘空间。

打包运行程序与语音程序时，按文件内容选择压缩重启点以保留未改动的压缩数据。仍为标准 ZIP DEFLATE，完整安装器、便携 ZIP 和现有校验方式均保持兼容。发布前运行 `tests/build-delta.test.py` 核对解压和增补效果。

可用以下命令离线核对增补包。测试会禁止下载完整包，使用本地文件模拟双站响应，校验最终产物，不运行安装器。

```powershell
dotnet run --project tests/ReleaseUpdateTests -c Release -- --replay-delta $OldSetup $NewSetup $Patch
```

## 应上传哪个目录

从项目根目录运行 `python scripts/export_source.py`，命令会输出新建的干净目录与源码 ZIP。上传这个目录里的文件，不要直接上传整个开发工作目录，不要把 ZIP 当成唯一的仓库源码文件。

导出使用明确的文件清单，包含源码、依赖锁文件、许可证、公开文档与 CI；不包含私人配置、API Key、配对密钥、聊天日志、安装备份、工具二进制、原版聊天布局及生成游戏词库。生成资源由构建者自行获取。

## 首次上传

1. 在 GitHub 新建空仓库，例如 `deadlock-translate`，选择 Public。不要让 GitHub 再生成 README、许可证或 gitignore。
2. 在导出的目录打开终端，执行以下命令（用你自己的仓库地址）：

```powershell
git init -b main
git add .
git diff --cached --stat
git diff --cached --check
git commit -m "Initial public source release"
git remote add origin https://github.com/YOUR_ACCOUNT/deadlock-translate.git
git push -u origin main
```

3. 查看 Actions 的 CI 结果。设置仓库简介、主题、启用私密漏洞报告。
4. README 的相对链接可直接工作；不要添加个人服务端点、密钥或私人联系方式。

## 发布版本

同一版本同时保留对应源码提交/标签、许可证和构建说明。GitHub 自动生成的标签源码档案可用于取得对应源码。

公开源码不包含 Valve 生成资源；旧运行 ZIP 也尚未因本次整理而自动变成可直接公开发布的 Release。发布 VPK/自包含 EXE 前，另行核对游戏资源分发条件、收集运行时第三方声明，并在 Release 明确游戏实测与未验证项。不应只发二进制而不给对应源码。

不要运行 `git add -f` 强行上传被忽略的配置、生成游戏资源或工具。发现密钥泄漏应撤销密钥并处理 Git 历史。
