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
3. **Open-Source Launcher Protection & Asset Security**:
   - **Public / open-source launcher posture**: The launcher repository remains public/open-source; routine CI builds skip heavy UI IL obfuscation so builds stay fast and stack traces remain readable. ViewModels bound by XAML keep `[Obfuscation(Exclude = true, ApplyToMembers = true)]` as a harmless hook should any future satellite assembly require obfuscation.
   - **Anti-tamper & multiplayer integrity (asymmetric signing)**: Sign shipped configs and `.cypak` manifests with an asymmetric key pair (Ed25519 / RSA). The private signing key lives strictly in GitHub Actions `release` Environment Secrets (never in source control); the open-source launcher embeds only the public key to verify signatures and file hashes before launch.
   - **Virtual Asset/Config Pack (`.cypak`) & separated Content Key**: `CyPackArchive` wraps Deflate-compressed, MessagePack-indexed resources in **PBKDF2-SHA256 + AES-256-CBC + HMAC-SHA256 (Encrypt-then-MAC)**. AES-CBC+HMAC is chosen over AES-GCM because `.NET 6.0` on Windows 7 SP1 lacks CNG AES-GCM support. `AssetManager` reads `Assets.cypak` directly into memory without extracting plaintext files to disk. All players download the exact same static `.cypak` archive; only the 32-byte Content Key is kept out of the public repo (Phase 1: build-time injection from `release` Environment Secrets for official releases; Phase 2: lightweight HTTPS endpoint issuing the Content Key to authorized beta players, cached locally via `DPAPI`).
   - **Per-user local secrets (`DPAPI`)**: `LocalSecretProtector` uses `ProtectedData` (`CurrentUser` scope) so fetched Content Keys, tokens, and saved credentials are bound to the local Windows account and never stored in plaintext.
   - **Threat-model boundary**: Once `gamemd.exe` executes locally, client-side asset encryption cannot stop a determined reverse engineer from dumping process memory. These layers provide strong anti-tamper multiplayer fairness, closed-beta leak deterrence, and protection against casual ripping.

## Consequences
- Zero external runtime dependencies on Windows 7 SP1 ~ Windows 11.
- Outbound `spawn.ini` / `spawnmap.ini` / `ra2md.ini` remain 100% compatible with Ares, Phobos, and CnCNet spawners.
