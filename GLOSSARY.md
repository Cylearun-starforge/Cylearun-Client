# Cylearun-Client Glossary

- **SpawnIni (`spawn.ini`)**: Match configuration file written to the game directory before launching a CnCNet/Ares/Phobos Yuri's Revenge executable with `-SPAWN`. Contains `[Settings]`, optional `[Tunnel]`, `[Other1..7]`, `[HouseCountries]`, `[HouseColors]`, `[HouseHandicaps]`, `[SpawnLocations]`, `[IsSpectator]`, and `[MultiN_Alliances]`.
- **SpawnMap (`spawnmap.ini`)**: Selected `.map`/`.yrm`/`.mpr` scenario copied into the game directory as `spawnmap.ini` so the YR engine avoids Unicode/space path bugs. For multiplayer matches, `[MultiplayerDialogSettings]` must be moved to the first section if present.
- **Spawner (`gamemd-spawn.exe`)**: Community-patched YR executable shipped by CnCNet YR Client Package (`cncnet5.dll`, `spawner.xdp`, `expandspawn*.mix`). Preferred for Official Vanilla YR (`vanilla_yr`).
- **Syringe (`Syringe.exe`)**: Ares/Phobos DLL injector launcher invoking `Syringe.exe "gamemd.exe" -SPAWN`. Preferred when `Ares.dll` or `Phobos.dll` is present in a mod directory.
- **CnCNet Tunnel**: UDP relay server published at `https://cncnet.org/master-list`:
  - **V2 (`version == 2`)**: HTTP `/request?clients=N` assigns per-player relay ports; YR connects directly to `tunnelIp:tunnelPort`.
  - **V3 Static (`version == 3`)**: Single chosen relay tunnel; YR connects to `127.0.0.1:<bridgePort>` and `V3LocalTunnelBridge` frames packets with `[uint32 LE senderId][uint32 LE receiverId]`.
  - **V3 Dynamic (`[DYN]`)**: Per-pair negotiated tunnels (upstream dynamic mode); Cylearun advertises concrete static V3/V2 tunnels in `#cncnet-yr` for broad compatibility.
- **V3LocalTunnelBridge**: Local loopback UDP bridge translating big-endian YR receiver GameIDs (`48000 - playerIndex`) into deterministic channel-scoped V3 player IDs (`SHA1($"{name}:{channelName}")` LE uint32).
- **House (`MultiN`)**: 1-based engine slot identifier. In network matches, human houses are ordered ascending by resolved YR color index (`Multi1..Multi{H}`), followed by AI houses (`Multi{H+1}..Multi{H+A}`). Alliances use 0-based `allyMultiId - 1` indices.
- **Vanilla YR SideIndex**: Official `GameOptions.ini` countries `0..9` (`0=America`, `1=Korea`, `2=France`, `3=Germany`, `4=Britain`, `5=Libya`, `6=Iraq`, `7=Cuba`, `8=Russia`, `9=Yuri`) and `-3` for Spectator (spawn waypoint `90`). Distinct from the 11-faction `Cylearun FactionCatalog`.
- **Channel Key**: IRC `+k` password. Public `#cncnet-yr` uses `"ra1-derp"`. Non-passworded game rooms (`#cncnet-yr-gameXXXXXXX`) derive `SHA1(channelName).Substring(0, 10)` (lowercase ASCII hex).
- **Dual-Stack Room Sync**: `#cncnet-yr` rooms speak standard CnCNet CTCP (`FHSH`, `TNLPNG`, `OR`, `PO`, `GO`, `R`, `CHTNL`, `STARTV2`/`STARTV3`, `STRTD`) so Cylearun clients interop directly with official `CnCNetYRLauncher` (`v9.5.3`). `#cylearun` rooms additionally exchange `CYSTATE` JSON for Cylearun's 11 custom factions.
