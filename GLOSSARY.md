# Cylearun-Client

Desktop launcher for *Cylearun (`虚幻`)*, a Red Alert 2: Yuri's Revenge modification. It manages player preferences, multiplayer lobbies, match preparation, and engine handoff on Windows 7 SP1 through Windows 11.

## Build & Distribution

**Release Distribution**:
The public player build packaged with zero diagnostic code, zero developer controls, and no dependency on Windows Forms.
_Avoid_: Production mode, player toggle

**Diagnostic Build**:
A local developer compilation that attaches the **Diagnostics Module** to inspect engine handoff configs, raw lobby traffic, and polygon hit-test regions.
_Avoid_: Debug flag, hidden hotkey mode

**Diagnostics Module**:
An isolated, Debug-only companion assembly providing path/protocol overrides, launch config inspection, external save loading, raw IRC monitoring, official YR channel switching, offline demo data, and polygon wireframe visualization.
_Avoid_: Developer panel, admin overlay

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
A compact single-packet room configuration update sent by the room host to synchronize seats, factions, teams, colors, map, and launch parameters across clients.
_Avoid_: Fragmented JSON sync, multi-line state dump

**Engine Boundary**:
The point where a player's match choices and preferences become instructions for the bundled game.
_Avoid_: Internal INI config

**Match Record**:
A locally persisted entry capturing the map, mode, faction, duration, and timestamp of a game launched by the player.
_Avoid_: Server ladder history
