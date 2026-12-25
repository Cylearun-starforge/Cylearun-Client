# Windows MOD 开发者版

开发者从制作组领取完整的 Windows x64 包，解压后运行 `Client\Cylearun.Launcher.exe`。保留 `Client\Updater` 和 `Client\Game` 目录。启动器内按 F12 可查看对局配置、复制或导出预览、检查按钮命中范围。调试窗口没有更改执行程序或启动命令的入口。

每次启动都会检查 [GitHub 正式发行](https://github.com/Cylearun-starforge/Cylearun-Client/releases/latest)。只有通过签名验证、适用于当前版本的启动器包才会自动下载。下载期间可取消。校验通过后倒计时 5 秒，在客户端独占前台且首页空闲时安装并重启。进入对局、房间、编辑界面或同时打开多个实例会暂停自动安装。可在「设置 → 版本与更新」手动重试。

此渠道只更新启动器及其 F12 模块。游戏本体、独立工具、个人设置、地图、存档和更新器均保留。请不要把发行附件中的 `Developer-win-x64.zip` 当作首次安装包使用，它没有更新器和游戏本体。

## 后续版本规则

按[路线图](../ROADMAP.md#版本规则)，下一次 minor 发布由 Release `0.5.0` 交付公网联测，并占用 GitHub `Latest` 标签；此前 Developer 测试版采用标准 SemVer 目标前置预发布号 `0.5.0-dev.1`、`0.5.0-dev.2` 依次递增，并迁至固定更新清单入口 `v0.0.0-developer-channel`，与 `Launcher`、`Updater`、`Support` 共用平铺单运行时完成全 C# 影子自更新。存量 `0.4.0` 开发者在 `0.5.0-dev.1` 通过一次不含游戏本体的轻量 `Client\` 覆盖包切换后即可全程在线自动升级。下方记录 `0.4.0` 现行构建方式，待影子自更新与分流流水线落地后一并更新。

## RD 构建与发版（现行流程）

1. 本地回归使用 `dotnet build CylearunClient.sln -c Developer` 和 `dotnet test CylearunClient.sln -c Developer --no-build`。日常编译不嵌入更新源。
2. 在 Windows x64 的 PowerShell 7.2 或更高版本中执行下列脚本。输出目录须为全新目录。首次分发使用输出目录中的整个 `Client`，将获准分发的本体放进 `Client\Game`，独立工具放进旁边的 `Tools`。本体和工具不交给公开工作流。

```powershell
./scripts/build_developer.ps1 -Version 0.3.0-dev.1 -Destination dist/Developer-Initial
```

3. 在 GitHub Actions 选择 **Release Launcher**，从 `main` 手动发版。正式版本使用小写 v 开头的三段递增版本号，首次可用 `v0.3.0`。保留草稿选项便于检查附件。草稿发布为正式版后才进入自动更新，预发行版不进入此渠道。
4. 工作流从 `release` 环境读取专用 Secret `DEVELOPER_RELEASE_PKCS8`。它只传给签名步骤。仓库中的 `scripts/developer-channel.txt` 只包含公开地址和公钥，要求无 BOM 的 UTF-8 和 LF 换行。请保留历史正式版 Git 标签，签发清单根据标签列出支持升级的旧版本，并包含 `0.3.0-dev.1`。
5. 工作流构建基线和目标版本，签名后调用 `scripts/test_developer_update.ps1` 验证篡改拒绝、更新安装、调试模块和受保护文件。全部通过后才上传 `Developer-win-x64.signed` 及对应客户端 ZIP。发布前检查草稿内不含游戏本体。更新源、公钥或更新器本身如需更换，应重新提供完整首装包。
