# ADR 0001: Modern Configuration Formats and Asset/Launcher Protection Architecture

- **Status**: Accepted
- **Date**: 2026-12-22

## Context
`Cylearun-Client` launches Ares/Phobos/CnCNet Red Alert 2 – Yuri's Revenge mods by writing `spawn.ini`, `spawnmap.ini`, and `ra2md.ini [Video]` strictly at the **engine boundary**. Internally, INI is slow, weakly typed, and awkward for nested structures (MOD manifests, faction metadata, match options, lobby settings). Meanwhile, future releases also need:
1. Fast startup and low parsing overhead.
2. Asset and config tamper resistance / protection.
3. Launcher binary obfuscation without breaking WPF XAML `{Binding}` reflection or Windows 7 SP1 compatibility (`.NET 6.0`).

## Decision
Use a **3-tier format & protection strategy**, keeping INI solely as the outbound `gamemd` spawner adapter:

1. **Human-editable configuration (`TOML` via `Tomlyn`)**:
   - Launcher user settings move from `settings.json` to `settings.toml` (with automatic one-time migration from legacy `settings.json`).
   - MOD authoring manifests are written as `mod.toml` (clean comments, typed arrays/tables, widely supported tooling).
2. **Compiled runtime configuration (`MessagePack` + `LZ4`)**:
   - `ModManifestCodec` compiles `mod.toml` into `mod.cybin` (LZ4-compressed MessagePack) for sub-millisecond startup and compact distribution.
3. **Protection, Encryption & Obfuscation**:
   - **Virtual Asset/Config Pack (`.cypak`)**: `CyPackArchive` wraps Deflate-compressed, MessagePack-indexed resources in **PBKDF2-SHA256 + AES-256-CBC + HMAC-SHA256 (Encrypt-then-MAC)**. AES-CBC+HMAC is chosen over AES-GCM because `.NET 6.0` on Windows 7 SP1 lacks CNG AES-GCM support. `AssetManager` reads `Assets.cypak` directly into memory without extracting plaintext files to disk.
   - **Per-user local secrets (`DPAPI`)**: `LocalSecretProtector` uses `ProtectedData` (`CurrentUser` scope) so tokens and saved credentials are never stored in plaintext.
   - **Launcher binary obfuscation**: ViewModels bound by XAML carry `[Obfuscation(Exclude = true, ApplyToMembers = true)]` so `Obfuscar` / `ConfuserEx 2` / `.NET Reactor` can safely rename and protect `Cylearun.Core` internals. Note: any client-embedded key protects against casual ripping/tampering, not a determined reverse engineer; authoritative multiplayer anti-cheat and private content must remain server-gated.

## Consequences
- Zero external runtime dependencies on Windows 7 SP1 ~ Windows 11.
- Outbound `spawn.ini` / `spawnmap.ini` / `ra2md.ini` remain 100% compatible with Ares, Phobos, and CnCNet spawners.
