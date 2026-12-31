# Translate traditional skirmishes at the Cylearun engine boundary

The launcher owns the mapping from player choices to Cylearun engine values. The game bundle supplies the map list, maps and rules. Its legacy client configuration contains obsolete paths and repeated option keys, so importing it wholesale would make launch behavior depend on a second client.

The bundle's map catalog defines membership and modes. Map geometry and usable starts come from the map itself. Enforce the smaller of the catalog limit and available starts. For example, the catalog lists six players for 谭雅的竞技场, but the map provides four starts.

The engine uses `RA2CY.ini` for CY preferences and `RA2LC.ini` for LC preferences. This amends the `ra2md.ini` filename in ADR 0001. These files may be absent on first launch. Preserve unrelated settings. Require the files needed for the selected match before writing anything. An unfamiliar version string alone is allowed.

The engine resolves rules, art and AI from MIX archives. Loose development copies are optional. Keep the executable, runtime, base archive and map checks. Follow [XNA's file lists](https://github.com/CnCNet/xna-cncnet-client/blob/e929fc79af34338b6636e151c7e23187377a6337/DXMainClient/DXGUI/Generic/MainMenu.cs#L439-L490) in `Resources/ClientDefinitions.ini` under `[Settings]`. We enforce these lists at launch and multiplayer preflight. For example, an LC player bundle can set `ForbiddenFiles=ruleslc.ini,artlc.ini,ailc.ini` to reject loose overrides while the development bundle leaves this list empty. Empty lists impose no additional checks. This check neither verifies archive contents nor detects changes to the lists.

Syringe can report success after the game crashes. Treat launch, return and evidence of a playable match separately. Only evidence from the current run can establish its outcome. Validate playability with the real game.
