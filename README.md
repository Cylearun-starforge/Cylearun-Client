# Cylearun YR Launcher（红色警戒2：尤里的复仇 现代原生启动器）

基于纯原生 **C# + WPF（`.NET 6.0` Self-Contained）** 重构的现代组件化客户端（已 100% 移除旧版 Vue / Electron / Node / Tauri 依赖），完整还原桌面 `Cy` 目录下全部 6 份 PSD 设计稿，并兼容 **Windows 7 SP1 ~ Windows 11** 零环境配置一键安装与启动。

## 核心特性
- **纯原生无边框游戏客户端体验（无 Windows 顶部导航栏 / 无 `─ □ ✕` 按钮）**：
  - 使用 `WindowStyle="None"` + `WindowChrome` 硬件加速渲染（绝不启用在 Win7 上卡顿的 `AllowsTransparency`），并提供软件渲染兜底开关。
  - 支持 **`F11` / `Alt+Enter`** 或 **设置页按钮** 随时切换全屏 / 窗口模式，支持设置「启动器默认全屏显示」。
  - 窗口模式下可按住任意非交互背景区域自由拖动窗口；退出客户端请使用主界面 PSD 内的「退出游戏 EXIT」按钮。
- **真实接入 CnCNet 联机后端（`Cylearun.Core.Net.CnCNet`）**：
  - 拉取 `https://cncnet.org/master-list` 实时 V2/V3 中继节点列表（支持本地缓存回退），并发执行真实 **V3 UDP Ping / V2 Ping / ICMP 回退测速**。
  - 接入 GameSurge / CnCNet IRC（`irc.gamesurge.net` / `irc.cncnet.org`），支持 **`#cncnet-yr`**（官方公开频道 key `"ra1-derp"`）、**`#cncnet-yr-games`**（15 字段 `CTCP GAME` 全球尤复实时房间发现）与 **`#cylearun`**（虚幻专属频道）双频道切换。
  - 支持 **实时频道聊天、在线玩家列表、400ms 节流房间刷新、创建公开/密码房间、中继选择、加入密码房弹窗、8 人联机房间覆层（阵营/颜色/出生点/队伍/AI 增删同步）、房间聊天**。
  - 内置 **`V3LocalTunnelBridge`** 本地回环 UDP 桥接器（兼容 V3 8 字节头转发与 V2 HTTP `/request` 端口分配），并生成标准 CnCNet `[Tunnel]` / `[OtherX]` / 颜色序 `MultiX` 联机 `spawn.ini`。
- **为什么用 `.NET 6.0` WPF 而不是 Tauri 或老版 `xna-cncnet-client`？**
  - **Tauri / WebView2**：无法在未手动装运行库的裸机 Windows 7 上开箱即用。
  - **老版 `CnCNet/xna-cncnet-client`**：底层依赖 MonoGame/XNA 与 INI 坐标拼接 UI，对不规则六边形布局、多字重中文字体及现代组件化维护支持较差。
  - **`.NET 6.0` 自包含 WPF**：最后一个原生支持 Windows 7 SP1 的现代 .NET 版本，打包后无需玩家安装任何运行库，且 100% 兼容 CnCNet / Ares / Phobos 启动协议（写入 `spawnmap.ini`、`spawn.ini`、`ra2md.ini [Video]`，优先调用 `Syringe.exe "gamemd.exe" -SPAWN`）。

## 已实现的全部 6 套 PSD 界面与子页面
1. **主界面 (`主界面.psd`)**：三层视差星空/地球背景、资讯轮播与更新日志弹窗、像素级 alpha 命中测试六边形按钮组、当前资料片切换、游戏设置、用户信息档（含收藏：成就 / 勋章 / 个性化 / 皮肤）、退出游戏。
2. **自定义游戏 (`自定义游戏.psd`)**：最多 8 人槽位、15 项对局参数、阵营选择页（11 阵营 + 随机 / 观察者）、战区地图选择器、战场卫星情报（解析 `.map` Waypoint 并支持点选分配出生点）、`spawn.ini` 实时预览与导出器。
3. **战役界面 (`战役界面.psd`)**：主大厅、`《虚幻》剧情战役`、`额外战役` 4 大 DLC、选关档案库、非官方战役与 `.SAV` 载入存档弹窗。
4. **巅峰活动 (`巅峰活动.psd`)**：三大突袭节点与 6 人突袭房间。
5. **联机大厅 (`联机大厅.psd`)**：真实 CnCNet 全球房间与双频道切换、实时频道聊天、在线用户抽屉、中继节点测速与创建/加入密码房间、8 人实时联机房间覆层（含联机 `spawn.ini` 预览与一键开战）。
6. **MOD 联合大厅页 (`MOD联合大厅页.psd`)**：联合客户端主封面与播放集 8-MOD 矩阵，支持独立目录绑定与一键切换激活模组。

## 解决方案结构
```text
CylearunClient.sln
├── src/Cylearun.Core/          # 纯净核心库：INI/spawn.ini、地图/存档、启动器服务、CnCNet 协议/中继/IRC/V3桥接
├── src/Cylearun.Launcher/      # 纯原生 WPF 客户端：Win7-11 清单、动态字体、Alpha 异形按钮、6 套视图与弹窗
├── src/Cylearun.Installer/     # WPF 单文件一键安装向导（内嵌 win-x86 自包含 payload.zip，支持静默安装）
├── tests/Cylearun.Core.Tests/  # MSTest 核心逻辑测试
├── tests/Cylearun.Visual.Tests/ # WPF 布局快照、缩放、资源检查与可选 PNG 验收
├── tools/Cylearun.Render/      # 离线渲染组件，不随启动器发布
└── scripts/
    ├── extract_psd_assets.py   # 纯 Python 16-bit PSD (Lr16) 图层提取脚本
    └── build_release.ps1       # 一键打包脚本
```

## 构建、测试与打包命令
```powershell
# 运行核心逻辑与组件快照测试
dotnet test CylearunClient.sln -c Release

# 组件布局与资源检查
dotnet test tests/Cylearun.Visual.Tests -c Release

# 美术验收时额外比较 PNG
dotnet test tests/Cylearun.Visual.Tests -c Release --environment CYLEARUN_VERIFY_PNG=1

# 生成常规与超宽屏界面自检截图
Start-Process -FilePath src\Cylearun.Launcher\bin\Release\net6.0-windows\Cylearun.Launcher.exe -ArgumentList "--verify-screenshots","<输出目录>" -Wait

# 一键打包 Windows 7-11 发布包（输出至 dist\）
pwsh -File scripts/build_release.ps1
```

玩家槽对照《自定义游戏.psd》校准。参见[快照基准、差异图和更新方法](tests/Cylearun.Visual.Tests/README.md)。

## 后续可选扩展方向
1. **自定义 `spawn.ini` 扩展字段**：如需严格匹配 Cylearun Mod `rulesmd.ini` / Ares 补丁键名，可一键对齐 `[Settings]` 和 `[AIStyles]` 键名。
2. **MOD 下载/更新源**：接入 CDN 清单后可实现 8 个 MOD 的自动校验与增量下载。
3. **字体分发授权确认**：正式公开发布前建议确认 `汉仪细等线简` / `汉仪综艺体简` / `FZQiSTJW` 的商用/分发授权（客户端已内置微软雅黑无痛回退）。
