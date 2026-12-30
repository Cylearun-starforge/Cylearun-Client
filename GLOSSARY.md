# Cylearun-Client

Desktop launcher for *Cylearun (`虚幻`)*, a Red Alert 2: Yuri's Revenge modification. It manages player preferences, multiplayer lobbies, match preparation, and engine handoff on Windows 7 SP1 through Windows 11.

项目资料中的 **LC（光锥、LightCone）** 和旧称 **CY（Cylearun）** 指同一个 MOD。查找地图、工具或群文件时两种叫法都适用。已有的文件名、配置段名和房间协议仍沿用 CY 或 Cylearun。

## People and content

**开发者 (Developer)**:
在本项目中专指制作 MOD 的人，包括设计地图、编写规则、制作美术与整理资源的人，无需具备编程经验。
_Avoid_: 程序员、RD

**程序员 (RD)**:
在本项目中指编写 WPF 客户端的人。同一个人制作 MOD 时也可以是**开发者**。
_Avoid_: 开发者

**资源包 (Asset Pack)**:
**开发者**按相对路径组织的一组客户端资源，可以整体分发和核对内容。
_Avoid_: 游戏整合包、安装包

**战场情报 (Battlefield Intelligence)**:
玩家开局前查看的地图资料，包含地图预览、可用出生点、参战人数、地形和**开发者**提供的地图说明。
光锥地编的脚本把说明和标记写入地图的 `[CylearunIntel]` 段。独立编辑器写入同名 `.intel.toml` 文件。两者并存时优先使用外部文件。
_Avoid_: 加载画面、对局战报

**出生点 (Starting Location)**:
地图中可供参战者开局部署的位置。地图中的其他路径点不一定是出生点。
_Avoid_: 任意路径点

## Build & Distribution

**Release Distribution**:
The player build tied to the **Bundled Game Root** and the player update channel, exposing only fixed match controls without configuration-driven rule authoring or the **Diagnostics Module**. Players can preview and export local support logs.
_Avoid_: Production mode, player toggle

**Diagnostic Build**:
A local build for **程序员 (RD)** with symbols, external game directory support, and the **Diagnostics Module**.
_Avoid_: Debug flag, hidden hotkey mode

**MOD Developer Build**:
A signed build for **开发者 (Developer)** with its own update channel, external game directory support, and the **Diagnostics Module** for live rule, map, and launch debugging.

**Diagnostics Module**:
The interactive debugging and configuration-driven testing workbench shared by the **Diagnostic Build** and **MOD Developer Build**, and excluded from the **Release Distribution**.
_Avoid_: Developer panel, admin overlay, read-only preview

**Bundled Game Root**:
The game directory shipped directly beside or inside a **Release Distribution**, detected automatically without asking the player to browse folders.
_Avoid_: Custom game path, user directory

## UI & Interaction

**Polygon Control**:
An irregular or beveled UI button whose hover cursor, glow, and click area follow the opaque shape of its texture or mask rather than its bounding rectangle.
_Avoid_: Alpha button, image rectangle

**News Marquee**:
The stepped-polygon news carousel embedded in the home screen cutout, supporting automatic horizontal sliding, hover pause, pagination dots, and silent remote refresh.
_Avoid_: Banner box, static announcement card

**Watchlist**:
A local list of player nicknames whose live presence (online, in room, or offline) is resolved from active multiplayer channel state without requiring a central account server.
_Avoid_: Friend backend, social graph

## Multiplayer & Engine Boundary

**Playable Skirmish**:
A local battle in which the player can issue orders, deploy a base, build and engage an AI opponent on the selected map.
_Avoid_: Process started, loading screen

**Lobby Channel**:
The public chat channel where *Cylearun* players congregate and converse without mixing in room advertisement spam.
_Avoid_: Global chat, mixed room channel

**Room Directory Channel**:
The silent broadcast channel dedicated to advertising active, locked, and closed match rooms for the room browser.
_Avoid_: Game feed chat

**Room State Snapshot**:
A single packet from the host that synchronizes seats, factions, teams, colors, the map and launch parameters across clients. It includes each player’s readiness and any reported reason they cannot start.
_Avoid_: Fragmented JSON sync, multi-line state dump

**Engine Boundary**:
The point where a player's match choices and preferences become instructions for the bundled game.
_Avoid_: Internal INI config

**Match Record**:
A local entry capturing a match’s result, map, mode, faction, duration and start time.
_Avoid_: Server ladder history
