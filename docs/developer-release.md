# Windows MOD 开发者版

## 领取和迁移

首次使用请向制作组领取 Windows x64 整合包。解压后运行 `Client\Cylearun.Launcher.exe`。`Client\Game\` 放获准分发的本体，独立工具放在与 `Client\` 并列的 `Tools\`。开发者可用 `CYLEARUN_GAME_DIR`、`settings.toml` 的 `GameDirectory` 或 F12 调试工作台切换已有游戏目录。F12 同时提供启动协议与参数调试、规则 INI 动态叠加、键值来源查询、外部 `.SAV` 载入、IRC 报文监控、`spawn.ini` / `spawnmap.ini` 预览导出和按钮命中轮廓。

已有 `0.4.0` 开发者版需要一次手动迁移。

1. 完成未结束的安装，退出客户端和游戏，备份 `Client\`，尤其是 `Game\`、`userdata\`、设置、地图和存档。
2. 领取制作组核验过的 `v0.5.0-dev.1` 客户端覆盖包 `Developer-win-x64.zip`。将 ZIP 内所有文件直接解压到原 `Client\`，允许覆盖同名程序及依赖。保留本体和个人文件。不要额外嵌套一层 `Client\`。
3. 确认 `Cylearun.Launcher.exe`、`Cylearun.Updater.exe`、`Cylearun.Support.exe` 和 `Cylearun.Diagnostics.dll` 同级。打开启动器，检查版本、F12、游戏路径和地图。旧 `Updater\` 不再作为恢复入口。
4. 下一次发版后，在「设置 → 版本与更新」核对目标版本。开发者从[固定清单入口](https://github.com/Cylearun-starforge/Cylearun-Client/releases/download/v0.0.0-developer-channel/Developer-win-x64.signed)获取后续 `dev.N`、正式版及下一轮开发版，始终保留开发者功能。玩家使用 GitHub `Latest`。遇到中断按[更新与恢复](updates.md)操作。

启动时自动检查。只有签名通过、适用于当前版本的包才会下载。下载可取消，倒计时 5 秒后仅在首页空闲、单实例且位于前台时重启安装。进入对局、房间、编辑界面或打开多个实例会暂停自动安装。公开附件只包含客户端，游戏本体和工具单独交付。

新版支持[按需更新](updates.md#按需更新)。首次从旧更新器迁移仍下载一次完整 ZIP。之后更新会跳过摘要一致的运行时，断网或取消后可继续下载同一发布包。版本旁显示完整包大小，核对本机文件后会显示本次下载量。

## 构建和检查

在 Windows x64 上使用 .NET 6 SDK 和 PowerShell 7.2 以上版本。以下目录须为新目录。日常 `dotnet build` 不嵌入发行源。

```powershell
./scripts/test_release_version.ps1
./scripts/build_developer.ps1 -Version 0.5.0-dev.1 -Destination dist/Developer
./scripts/build_release.ps1 -Version 0.5.0 -Destination dist/Player
./scripts/test_distribution.ps1 -Player dist/Player/Cylearun-Portable-Win7-11-x64 -Developer dist/Developer/Client
```

[共用发布脚本](../scripts/build_update_client.ps1)把同一架构的三个程序发布到平铺的 `Client\`，共用一套 .NET 6 和 WPF 运行时。玩家脚本把该目录移到对应的 `Cylearun-Portable-Win7-11-<arch>`。打包和签名前均运行[发行检查](../scripts/check_distribution.ps1)，校验内嵌渠道、公钥、架构、版本和产物布局。各版本禁止 PDB 和本机编译路径。发行检查按依赖清单核对文件布局和程序集名称，并检查应用及其非框架依赖是否引用 WinForms。玩家版还禁止 Diagnostics 文件和引用。微软 Windows Desktop 运行时自身的框架文件保留完整。独立安装向导与客户端分开构建。

本地回归在 Release 和 Developer 两种配置分别执行 `dotnet build CylearunClient.sln -c <配置>` 和 `dotnet test CylearunClient.sln -c <配置> --no-build`，再按[本地验证](updates.md#本地验证)演练。无需读取生产签名密钥。

## 手动触发发布

在 GitHub Actions 的 [Release Launcher](../.github/workflows/release.yml) 选择已审阅的提交所在分支，输入含小写 `v` 的新标签。工作流按标签分流。不要提前创建标签或同名草稿。发版串行执行，两个分支都会推进同一份开发者清单，版本必须比之前的正式版和开发版都新。

| 输入 | 验证与发布 |
| --- | --- |
| `v0.5.0-dev.1`、`v0.5.0-dev.2` 等 | 每个新目标首个标签只能用 `dev.1`。`N` 无前导零，须高于同目标已有最大值。执行 Developer 测试、构建、签名和演练，只发布 `Developer-win-x64.zip` 和 `Developer-win-x64.signed` 到 Pre-release，使用 `--latest=false`。 |
| `v0.5.0` 等 | 仅限 `main`。执行 Release 和 Developer 测试，构建并演练同版本的开发者包和两个架构的玩家包。发布为 `Latest`，附带开发者 ZIP 和签名清单、两套 `Player-win-<arch>.zip` 和 `.signed`、便携 ZIP、`CylearunSetup-Win7-11.exe` 与玩家附件 `SHA256SUMS.txt`。 |

首次参与联测请使用测试组发放的完整游戏整合包，公开附件供已装整合包在线自动更新客户端使用。

- 正式发版时，按[联测指南](playtest.md)在发布说明中记录 V2、V3 的公网实测结果。若另一协议没有在线节点，注明未覆盖的公网协议并附上[本机双端回环证据](0.3.0-multiplayer.md#程序员回归)。自动生成说明后，由发版人补充相应实测记录。
- 保留完整 Git 标签历史。签名脚本由旧正式版标签生成玩家 `From`，开发者另包含旧 `-dev.N` 标签和早期 `0.3.0-dev.1`。`0.4.0` 出现在清单不代表旧版已经具备新更新器与新入口。
- `release` 环境的 `DEVELOPER_RELEASE_PKCS8` 只传给签名步骤。两个渠道共用此密钥。脚本逐项核对 ZIP 与已检查的发布树，分别写入 `Channel = "developer"` 或 `Channel = "player"`。不要把私钥放入工作区、附件或日志。
- 工作流对本次实际签名的附件运行正常安装和中断恢复。`-Baseline` 指向由本次源码以 `0.4.0` 版本号重新构建的平铺客户端，`-Release` 指向待发附件目录。此基线用于验证新更新器，旧版迁移须另验。
- 发布成功后用 `--clobber` 将同一份 `Developer-win-x64.signed` 上传至 `v0.0.0-developer-channel`。若该步骤失败，先核实已发布标签及附件，再补传该版的原签名清单。确认没有更新的版本已接管固定入口，避免回退。最终核对固定入口、玩家 `Latest`、下载与真实客户端升级结果。
