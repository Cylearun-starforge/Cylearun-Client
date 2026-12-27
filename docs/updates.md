# 《虚幻》游戏本体和启动器更新

## 玩家看到的流程

1. 在「游戏设置 → 版本与更新」查看本体和启动器的版本。带签名源的发行版本启动时会自动检查，也可手动检查。未配置签名源时，仅显示版本和发行通知。
2. 两个组件分别显示是否需要更新。可选项目可以推迟。若任一组件需要更新，开始对局前会先打开更新中心。离线时仍执行本机上次验证通过的要求。未知版本不会单独触发强制更新。
3. 退出游戏、离开联机房间，关闭其他客户端。选中一个组件的「下载并重启」。可以取消下载。验证通过后启动器关闭，更新程序替换文件并重新打开启动器。两个组件都要更新时可分两次操作。
4. 安装过程中请保持供电并留足空间。更新程序会同时保留下载包、解压文件和替换所需的备份。若遇到写入失败，会尝试还原原文件。若提示还原不完整，请保留提示中的备份目录并联系程序员。

## 安装被中断时

如果已经开始替换文件，上次更新中断后，客户端会先打开「版本与更新」。请退出游戏和其他启动器窗口，点 **继续安装并重启**。更新程序会重新验证本机的清单和更新包，不需要联网。即使原更新可选，中断后也要先完成安装才能开始游戏。

如果启动器打不开，请双击根目录中的 `Client\Cylearun.Updater.exe`（不带参数），核对组件和目标版本后选择继续。直接运行更新程序只可恢复中断的安装。若提示文件损坏、版本不符或缺少更新包，请保留安装目录、`.updates` 和 `.update-*` 备份目录，使用可信的完整安装包修复。

恢复时仍需空间重新解压和备份。中断产生的旧备份会保留。此前若只在下载或解压准备阶段退出，安装文件还没有改变，可以重新检查更新。

## 客户端发行包

首次参与联测请使用测试组发放的完整游戏整合包，公开附件供已装整合包在线自动更新客户端使用。见[联测指南](playtest.md)和[旧版开发者迁移说明](developer-release.md)。

- `Player-win-x64.zip`、`Player-win-x86.zip` 和 `Developer-win-x64.zip` 的根目录都对应 `Client\`。三个可执行程序 `Cylearun.Launcher.exe`、`Cylearun.Updater.exe` 和 `Cylearun.Support.exe` 并排，共用一套 .NET 6 与 WPF 运行时。只有 Developer 包含 `Cylearun.Diagnostics.dll`。
- 玩家便携包与同架构的更新 ZIP 内容相同。`CylearunSetup-Win7-11.exe` 安装 x86 客户端。公开安装向导、便携包和更新包均不含 `Game\`、用户数据和独立工具。
- 根据 [ADR 0005](adr/0005-independent-launcher-and-game-releases.md)，本体和启动器独立更新。本体版本来自 `Game\version` 内 `[DTA]` 的 `Version`，按完整字符串匹配。玩家协议允许单独的 `[Game]` 条目，包根目录对应 `Game\`，必须带版本文件。此发布流程只签发 `[Launcher]`，Developer 禁止本体更新。

## 固定更新源与清单

发行构建将清单地址和 RSA 公钥嵌入 `Cylearun.Core.dll` 的 `Cylearun.UpdateChannel`。两个渠道共用一把签名密钥。普通日常构建不内嵌发行源。通知地址和个人设置无法授予安装权限。

| 渠道 | 固定清单入口 | 版本包文件名 |
| --- | --- | --- |
| player x64 | [Latest x64](https://github.com/Cylearun-starforge/Cylearun-Client/releases/latest/download/Player-win-x64.signed) | `Player-win-x64.zip` |
| player x86 | [Latest x86](https://github.com/Cylearun-starforge/Cylearun-Client/releases/latest/download/Player-win-x86.signed) | `Player-win-x86.zip` |
| developer x64 | [固定开发者渠道](https://github.com/Cylearun-starforge/Cylearun-Client/releases/download/v0.0.0-developer-channel/Developer-win-x64.signed) | `Developer-win-x64.zip` |

三个[渠道配置](../scripts/)均为无 BOM、LF 结尾的两行 UTF-8 文本。第一行是表中对应的 HTTPS 地址，第二行是至少 2048 位的 RSA 公钥（SubjectPublicKeyInfo DER 的 Base64）。更换公钥或入口需安排一次可信的客户端迁移。

以下为本地演练的清单正文示例。每次构建须重新计算长度和摘要，并使用递增的 `Revision`。`Channel`、`Platform` 和 `From` 都必须和客户端匹配。

```toml
Channel = "player"
Revision = 1798223130461
Platform = "win-x64"

[Launcher]
Version = "0.5.1"
From = ["0.5.0"]
Required = false
Url = "https://github.com/Cylearun-starforge/Cylearun-Client/releases/download/v0.5.1/Player-win-x64.zip"
Bytes = 114006783
Sha256 = "9dd62b786928db4d8923df7ea5359b35802f02955c08dfb94176cd556df198a4"
```

- `From` 只列允许更新的旧版。玩家仅接收正式版本。Developer 可以从 `0.5.0-dev.9` 升至 `0.5.0-dev.10`，再升级至 `0.5.0` 和 `0.6.0-dev.1`。排序按 SemVer 预发布段的整数值计算。
- [签名脚本](../scripts/sign_developer.ps1)对无 BOM 的 UTF-8 TOML 原始字节使用 RSA PKCS#1 v1.5 和 SHA-256 签名。第一行写签名的 Base64，后接一个 LF 和正文。签名后不要修改换行或编码。文件总长上限为 128 KiB。
- 启动器包地址固定为本仓库目标版本标签下对应的 ZIP。每次 HTTPS 重定向单独校验，最多四次。仅允许清单入口转到本仓库匹配版本的同名清单，或转到 `release-assets.githubusercontent.com`、`objects.githubusercontent.com`。安装前再次核对本机版本、清单、长度和 SHA-256。

## 安装与恢复原理

启动器把更新程序及其依赖暂存于 `Client\.updates\runner\`。影子进程等待父进程退出，再独占安装会话。这样连根目录更新程序本身、支持工具和运行时都能一起更换。旧 `Updater\` 下可识别的更新器文件会尝试清理，未知文件可能保留。

[安装程序](../src/Cylearun.Core/Services/ComponentInstaller.cs)拒绝越界路径和受保护文件，包括另一组件、`userdata`、个人设置、存档、日志、`Maps\Custom` 和 `.intel.toml`。解压校验后，它先写入 `.updates\install.pending`，记录组件、清单序号、源版本和包摘要。备份旧文件后按文件在同一卷上原子替换，最后才提交启动器版本标记 `Cylearun.Launcher.dll`。常规写入错误会触发回滚。

中断后，若版本仍旧，更新程序会从已验证的原包重新安装。若版本已提交，它只逐项比对，全部符合才清除中断记录。恢复失败时保留中断记录。请保留旧备份，文件系统受损时可能仍需完整安装包。

## 本地验证

在 Windows x64 的桌面会话中安装 .NET 6 SDK 和 PowerShell 7.2 或更新版本。退出游戏，等解决方案测试结束后，从仓库根目录依次执行。核心测试会短暂运行名为 `Syringe.exe` 的测试程序，更新器检测到它时会拒绝安装。每个脚本都会运行正常升级和中断恢复两条路径。

```powershell
pwsh -NoProfile -File scripts/test_developer_update.ps1
pwsh -NoProfile -File scripts/test_update_client.ps1 -Runtime win-x64
pwsh -NoProfile -File scripts/test_update_client.ps1 -Runtime win-x86
```

脚本用一次性内存密钥编译、签名并在 `.scratch` 中安装本地包。Developer 演练 `0.5.0-dev.1 → 0.5.0-dev.2 → 0.5.0`，玩家演练 `0.5.0 → 0.5.1`。控制程序通过已发布的 Core 调用实际更新接口，验证篡改拒绝、父进程退出等待、运行时替换和启动器重新启动。正常安装时，脚本核对旧 `Updater\` 中已知程序被清除、个人文件仍在。中断场景在写入运行时后终止本次演练的影子进程，无参数启动根目录更新器，自动确认本次恢复对话框。恢复完成后，脚本用原包和中断记录再次执行恢复，确认已提交的启动器文件没有被重写。最后核对全部文件摘要、版本、本体、设置、地图及存档。失败时保留演练目录。

本地缓存演练不覆盖公网下载、真实断电、旧客户端手工迁移或实机对局。核心测试另用临时密钥和模拟 HTTP 响应验证下载及验签逻辑。
