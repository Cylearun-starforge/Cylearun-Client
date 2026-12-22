# Modern Configuration Formats and Open-Source Protection Architecture

`Cylearun-Client` writes `spawn.ini`, `spawnmap.ini`, and `ra2md.ini [Video]` strictly at the **Engine Boundary** because Ares/Phobos/CnCNet executables require INI input. Internally, the launcher uses TOML (`Tomlyn`) for human-editable files (`settings.toml`, `records.toml`, remote `news.toml`) and LZ4-compressed MessagePack (`mod.cybin` and single-packet `CYMP` multiplayer room snapshots) for fast, compact runtime exchange. For asset protection on an open-source launcher, static `.cypak` packs use `PBKDF2-SHA256 + AES-256-CBC + HMAC-SHA256` (Encrypt-then-MAC) because Windows 7 SP1 lacks CNG AES-GCM, paired with separated content keys (`release` Environment Secrets or HTTPS key issuance cached locally via Windows `DPAPI`).

## Considered Options
- **JSON / internal INI everywhere**: Rejected due to poor comment ergonomics, larger payloads, and unnecessary legacy parsing debt.
- **AES-GCM for `.cypak`**: Rejected because `.NET 6.0` on Windows 7 SP1 does not support OS-native CNG AES-GCM.
- **Heavy UI IL obfuscation in Release**: Rejected for an open-source launcher because it slows builds and obscures crash diagnostics without protecting public source code; `[Obfuscation(Exclude = true)]` remains on XAML-bound ViewModels as an optional hook.

## Consequences
- Zero external runtime dependencies on Windows 7 SP1 through Windows 11.
- Outbound `spawn.ini`, `spawnmap.ini`, and `ra2md.ini` remain fully compatible with Syringe and CnCNet spawners.
- Tamper resistance relies on asymmetric signing (private key in GitHub `release` Environment Secrets, public key in source); determined memory dumping on local clients remains outside client-side threat-model guarantees.
