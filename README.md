# 《虚幻》客户端

《虚幻》客户端使用原生 C# 和 WPF，仅面向 Windows 7 SP1 至 Windows 11。支持同一 MOD 的 CY 版与光锥 LC 版。游戏整合包将本体放在启动器旁的 `Game\` 目录里，源码仓库和常规客户端构建均不提供游戏本体。

[开发路线图与版本规则](ROADMAP.md) · 下一次正式版 Release `0.5.0` 面向公网联机测试；本轮 Developer 测试版采用标准 SemVer 预发布号 `0.5.0-dev.1`、`0.5.0-dev.2` 依次递增。

| 谁在使用 | 从哪里开始 |
| --- | --- |
| 联测玩家 | 先按 [0.5.0 联测指南](docs/playtest.md)领取测试组完整整合包，核对本体版本、建房、处理准备提示并反馈结果。公开更新包、便携包和安装向导均不含游戏本体。 |
| 玩家 | 进入「自定义游戏」选图、选阵营、设置电脑，打开「战场情报」查看地图并选择出生点。可在「游戏设置」中[预览并保存故障日志](docs/diagnostics.md)。启动器打不开时可单独运行 `Cylearun.Support.exe`。 |
| 开发者 | 用[资源打包工具](docs/cypak.md)整理素材，用[战场情报编辑器](docs/map-editor.md)给地图添加说明和标记。两款工具分别提供带运行库的独立压缩包。 |
| 程序员（RD） | 查看[项目术语](GLOSSARY.md)、[架构决策](docs/adr/)、[单机试玩记录](docs/0.3.0-skirmish.md)和[独立更新说明](docs/updates.md)。 |

## 设计稿与实现进展

| 设计稿 | 当前可用 | 仍需补充或验证 |
| --- | --- | --- |
| 主界面 | 资讯轮播、用户信息档、本机战绩与收藏分类、设置、故障日志、版本与更新 | 本机记录最多保留 100 条。账户、赛季、永久成就、可装备皮肤仍缺少对应数据或服务。 |
| 自定义游戏 | [按模式选图、随机选图、规则预设、观战](docs/0.4.0-xna.md)、电脑席位、地图收藏和战场情报 | 可用模式随游戏目录变化。没有完整内嵌预览时可按编号选出生点，无法在图上标注。 |
| 战役界面 | 按本体 `INI\BattleCY.ini` 读取主线、资料片与选关档案库，支持三档难度、自定义战役和读档 | 自定义战役按内置目录列出。缺文件、误用多人地图、目录指向演示地图时禁止启动。实际游戏仍需逐关验证。 |
| 巅峰活动 | 三个任务入口、任务简报、指定地图、本地笔记和演练席位 | 本地演练采用传统遭遇战规则。正式任务脚本和多人协作尚未接入。 |
| 联机大厅 | 频道、玩家与房间搜索、聊天、建房、快速匹配、房间规则与席位同步、地图和规则核验、中继选择 | 双方需使用同版本体和同一版 R2 客户端。`0.5.0-dev.1` 起席位增加预检状态，请勿混用旧版。V2、V3 中继已做本机双端测试，公网实战待验证。 |

默认使用公共 CnCNet 网络。使用[自建大厅或中继](docs/cncnet-self-hosting.md#启动器如何接入自建大厅)时，在 `settings.toml` 旁配置 `cncnet.toml` 并重启启动器。支持固定 V3 节点、HTTPS 中继目录和可选的 TLS 账号登录。密码只在登录框输入。

战场情报从地图读取预览、出生点、可玩范围、地形和中立设施。开发者提供的同名 `.intel.toml` 可以补充作者、战术说明和位置标记。非官方对战地图放在 `Game\Maps\Custom\`，在「非官方地图」点击「刷新地图」即可重新扫描。联机时双方都要提前安装同一份地图并手动进房。只改说明和标记时，在「战场情报」点击「刷新情报」即可。

窗口模式支持拖动背景、按 F11 或 Alt+Enter 切换全屏。首页提供退出按钮。三个版本均支持手动导出本机故障记录。

| 构建 | 使用者 | 诊断和更新 |
| --- | --- | --- |
| Debug | 程序员（RD） | 带调试符号，支持外部游戏目录与完整 F12 调试工作台（目录与启动协议、规则 INI 叠加、来源查询、`spawn.ini` / `spawnmap.ini` 预览、外部存档与 IRC 监控） |
| [Developer](docs/developer-release.md) | MOD 开发者 | Windows x64，无调试符号，与 Debug 共用完整 F12 交互调试工作台与测试关卡入口，发行包使用独立签名更新渠道 |
| Release | 玩家 | 只使用随包本体并保留固定对局控件，物理排除调试程序集。发行包只接收对应架构的玩家渠道更新 |

在 Debug 与 Developer 版按 F12 可以打开交互式调试工作台，切换外部目录或启动协议、动态勾选 `INI\Game Options\**\*.ini` 及根目录内规则叠加、查询任意键值在各规则层的覆盖前后值，并实时预览或导出 `spawn.ini` 与 `spawnmap.ini`。切换战役难度或打开「载入存档」选择存档时，预览会跟随选择变化且不会写入游戏目录。存档预览只检查文件属性，实际载入时才会重新扫描并核对选中存档的内容。

## 构建与验收

```powershell
dotnet build CylearunClient.sln -c Release
dotnet test CylearunClient.sln -c Release --no-build
dotnet test tests/Cylearun.Visual.Tests -c Release --no-build --environment CYLEARUN_VERIFY_PNG=1

# Debug 和 Developer 优先使用 CYLEARUN_GAME_DIR 指向的现有目录
dotnet build CylearunClient.sln -c Debug
$env:CYLEARUN_GAME_DIR = 'D:\CY-Playtest\Game'
Start-Process -FilePath src\Cylearun.Launcher\bin\Debug\net6.0-windows\Cylearun.Launcher.exe -ArgumentList '--verify-screenshots','dist\ui-check' -Wait
```

[界面验收说明](tests/Cylearun.Visual.Tests/README.md)涵盖截图基准与差异核对。自动截图以离线模式运行，不能替代实际游戏与联机验收。

## 本地打包

```powershell
pwsh -NoProfile -File scripts/build_tools.ps1 -Runtime win-x64
pwsh -NoProfile -File scripts/build_tools.ps1 -Runtime win-x86
pwsh -NoProfile -File scripts/build_tools.ps1 -Runtime win-x86 -SupportOnly
pwsh -NoProfile -File scripts/build_release.ps1
```

工具脚本使用本机 NuGet 缓存，需预先还原对应架构的自包含依赖。开发者工具输出在 `dist\Cylearun-Tools-*`。使用 `-SupportOnly` 时只生成玩家故障日志工具，输出在 `dist\Cylearun-Support-*`。玩家版打包脚本按架构嵌入更新源，生成 `Player-win-x64.zip`、`Player-win-x86.zip`、便携包、安装向导及校验文件。平铺的启动器、更新器和故障日志工具共用一份运行时。

`scripts/check_distribution.ps1` 检查发行包的更新源、调试符号、本机编译路径及程序集引用。签名清单和中断恢复见[独立更新说明](docs/updates.md)，按标签发版与旧 Developer 迁移见[开发者发版说明](docs/developer-release.md)。

公开分发前需确认字体、美术与游戏数据的授权范围，并完成目标系统实机测试。
