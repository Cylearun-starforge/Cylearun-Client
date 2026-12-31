# 《虚幻》游戏本体和启动器更新

## 玩家看到的流程

1. 在「游戏设置 → 版本与更新」查看本体和启动器的版本。带签名源的发行版本启动时会自动检查，也可手动检查。未配置签名源时，仅显示版本和发行通知。
2. 两个组件分别显示是否需要更新。可选项目可以推迟。若任一组件需要更新，开始对局前会先打开更新中心。离线时仍执行本机上次验证通过的要求。未知版本不会单独触发强制更新。
3. 退出游戏、离开联机房间，关闭其他客户端。选中一个组件的「下载并重启」。可以取消下载。验证通过后启动器关闭，更新程序替换文件并重新打开启动器。两个组件都要更新时可分两次操作。
4. 启动器显示「按需下载」时，版本旁的数字是完整包大小。点击下载后会核对本机文件，显示这次需要传输的压缩数据量。取消或断网后，再次下载同一个版本包会续传。请勿清理 `.updates`。整包回退时取消需要重新下载完整包。
5. 安装时请保持供电并留足空间。下载分片、影子更新器、解压文件和旧文件备份都需要空间。若遇到写入失败，会尝试还原原文件。若提示还原不完整，请保留提示中的备份目录并联系程序员。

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

## 按需更新

Developer x64 和玩家 x64、x86 使用原有的签名入口和版本 ZIP。旧客户端忽略新增的 TOML 注释，仍可下载完整包。升级到支持按需下载的客户端后，下一次收到带文件索引的清单才会节省流量。没有索引的历史清单和独立游戏本体更新仍走完整包。首次安装、独立工具和私人游戏资源不在这次更新范围内。

1. [签名脚本](../scripts/sign_developer.ps1)核对发布目录与 ZIP 中每个文件，读取[文件数据位置](../scripts/zip_file_index.ps1)，把以下格式的行加入签名正文。索引和整包摘要由同一次 RSA 签名覆盖，无需额外上传分片。签发器只接受当前发布脚本生成的单卷、顺序排列、无注释 ZIP32，压缩方式为存储或 Deflate。清单超过 128 KiB 会停止签发。

```text
# CYFILE1 <数据偏移> <压缩字节数> <方法0或8> <原始字节数> <原文件SHA256> <UTF8相对路径的Base64>
```

2. [客户端](../src/Cylearun.Core/Services/ComponentUpdateService.Files.cs)验签后检查文件路径、重复项、压缩范围和长度。它对本机文件逐一比较长度和 SHA-256。缺失、损坏或变化的文件按 ZIP 中的压缩区间请求，最多同时下载四个文件。分片按整包摘要和偏移隔离。重试时从已收到的字节继续，校验完整分片，清单切换到新包后清理旧索引列出的分片。
3. HTTP 206 必须精确匹配请求起止位置和整包大小。遇到 HTTP 200 时复用一次整包响应，并核对原有整包长度和 SHA-256。范围错误、验签或内容校验失败时停止安装。损坏的下载分片可再次下载。安装检查只修复目标版本列出的文件，当前版本相同不会单独触发修复。
4. [安装程序](../src/Cylearun.Core/Services/ComponentInstaller.cs)独占安装会话后，重新比对已安装文件，解压并验证其余文件，按完整目标文件集检查版本、运行时依赖和渠道。已匹配文件保持原位，只对变更文件执行备份和替换。更新器本身仍需复制一份本机运行时到影子目录，这部分不产生下载流量。

### 本地演练数据

以下为本机重新构建的相邻版本，通过一次性测试密钥签名，由模拟 HTTP 从真实发布 ZIP 读取数据。数字只统计压缩载荷，另需下载约 65 KB 签名清单。构建版本、资源或运行时变化都会影响结果。

| 渠道与版本 | 按需下载字节 | 完整 ZIP 字节 | 下载占比 |
| --- | ---: | ---: | ---: |
| Developer x64 dev.1 → dev.2 | 891,458 | 116,147,826 | 0.77% |
| Developer x64 dev.2 → 0.5.0 | 891,354 | 116,147,722 | 0.77% |
| 玩家 x64 0.5.0 → 0.5.1 | 854,739 | 116,110,983 | 0.74% |
| 玩家 x86 0.5.0 → 0.5.1 | 810,434 | 109,717,701 | 0.74% |

第一行只有 11 个文件发生变化，加上 65,787 字节的签名清单共 957,245 字节。演练在收到首个变更文件的 129,435 字节后断开，重建服务后从 ZIP 偏移 4,031,687 继续。完成后的每个文件都与目标发布目录核对一致。

## 安装与恢复原理

启动器把更新程序及其依赖暂存于 `Client\.updates\runner\`。影子进程等待父进程退出，再独占安装会话。这样连根目录更新程序本身、支持工具和运行时都能一起更换。旧 `Updater\` 下可识别的更新器文件会尝试清理，未知文件可能保留。

[安装程序](../src/Cylearun.Core/Services/ComponentInstaller.cs)拒绝越界路径和受保护文件，包括另一组件、`userdata`、个人设置、存档、日志、`Maps\Custom` 和 `.intel.toml`。解压校验后，它先写入 `.updates\install.pending`，记录组件、清单序号、源版本和包摘要。备份旧文件后按文件在同一卷上原子替换，最后才提交启动器版本标记 `Cylearun.Launcher.dll`。常规写入错误会触发回滚。

中断后，若版本仍旧，更新程序使用已验证的分片或原包继续安装。若版本已提交，它只逐项比对，全部符合才清除中断记录。恢复失败时保留中断记录。请保留旧备份，文件系统受损时可能仍需完整安装包。

## 本地验证

在 Windows x64 的桌面会话中安装 .NET 6 SDK 和 PowerShell 7.2 或更新版本。退出游戏，等解决方案测试结束后，从仓库根目录依次执行。核心测试会短暂运行名为 `Syringe.exe` 的测试程序，更新器检测到它时会拒绝安装。每个脚本都会运行正常升级和中断恢复两条路径。

```powershell
pwsh -NoProfile -File scripts/test_file_index.ps1
pwsh -NoProfile -File scripts/test_developer_update.ps1
pwsh -NoProfile -File scripts/test_update_client.ps1 -Runtime win-x64
pwsh -NoProfile -File scripts/test_update_client.ps1 -Runtime win-x86
```

脚本使用一次性内存密钥编译、签名并在 `.scratch` 中安装本地包。Developer 演练 `0.5.0-dev.1 → 0.5.0-dev.2 → 0.5.0`，玩家演练 `0.5.0 → 0.5.1`。控制程序用两个发布目录和 ZIP 中央目录独立计算预期字节数，然后分别执行正常按需安装、中断恢复和服务器返回整包三种流程。新增发布必须含索引。若需复测无索引历史清单，可显式向 `test_update_client.ps1` 传入 `-Baseline`、`-Release` 和 `-AllowLegacyCatalog`。

中断场景先截断文件下载，重建更新服务并验证下一次请求的起始字节。安装阶段等待父程序退出，在首批文件被替换后终止演练的影子进程，使用根目录更新器离线恢复。最后重放中断记录，确认提交后不会重写启动器，并核对全部目标文件摘要、本体、设置、地图、存档和旧更新器清理结果。失败时保留演练目录。

本地缓存演练不覆盖公网下载、真实断电、旧客户端手工迁移或实机对局。核心测试另用临时密钥和模拟 HTTP 响应验证下载及验签逻辑。
