# CnCNet IRC Flood Control, Channel Separation, and Single-Packet Room Sync

Creating a room on GameSurge IRC previously caused `Excess Flood` disconnects because joining three channels, sending `MODE`/`TOPIC`/room ads back-to-back at `180ms` spacing, and splitting Unicode JSON room snapshots into multiple fragments exhausted `ircu`'s burst penalty quota. The launcher now separates chat (`#cylearun`) from silent room advertisements (`#cylearun-games`), serializes room state into a single LZ4-compressed MessagePack `CYMP` packet, and sends all non-urgent IRC traffic through a byte-aware `ircu`-style token-bucket queue (`burst=2`, `refill=2000ms`, token cost `1.0 + floor(bytes / 120) * 0.5`) with in-place coalescing by key.

## Considered Options
- **Fixed `180ms` sleep without coalescing**: Dropped after live GameSurge disconnects (`Closing Link: ... Excess Flood`).
- **Naive `1.4s` fixed refill without trailing state debounce**: Dropped after live GameSurge smoke testing showed alternating `CYMP` + `GAME` notices during rapid host edits still triggered `Excess Flood`.
- **Keep `#cncnet-yr` mixed into Release builds**: Dropped because vanilla YR players cannot share matches with *Cylearun* mod binaries without file-hash mismatches and desyncs. `#cncnet-yr` / `#cncnet-yr-games` remain accessible only via the Debug-only `Cylearun.Diagnostics` module.
- **Fragmented JSON `CYSTATE` notices**: Dropped because `System.Text.Json` escapes non-ASCII characters and splits 8-player rooms into 3–4 IRC lines.

## Consequences
- Host slot edits use a `450ms` trailing debounce for `CYMP` and a `2.5s` trailing debounce for `#cylearun-games` room advertisements (with `30s` periodic rebroadcasts), coalescing rapid UI clicks into one state packet and one directory update.
- Guest sessions retry unexpected disconnects with exponential backoff (`3s`, `6s`, `12s`, `24s`, max 4 retries). [Self-hosted SASL sessions](../cncnet-self-hosting.md) require a fresh password after disconnection. The launcher discards the password after the login attempt.
- Non-empty `#cylearun` room broadcasts remain protocol-compatible with CnCNet's 15-field `CTCP GAME` directory format.
