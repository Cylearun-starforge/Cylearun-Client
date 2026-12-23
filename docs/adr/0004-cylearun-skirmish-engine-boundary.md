# Translate traditional skirmishes at the Cylearun engine boundary

The launcher owns the mapping from player choices to Cylearun engine values. The game bundle supplies the map list, maps and rules. Its legacy client configuration contains obsolete paths and repeated option keys, so importing it wholesale would make launch behavior depend on a second client.

The bundle's map catalog defines membership and modes. Map geometry and usable starts come from the map itself. Enforce the smaller of the catalog limit and available starts. For example, the catalog lists six players for 谭雅的竞技场, but the map provides four starts.

For Cylearun, the settings file at the **Engine Boundary** is `RA2CY.ini`. This amends the `ra2md.ini` filename in ADR 0001. Preserve unrelated settings. Require the files needed for the selected match before writing anything. An unfamiliar version string alone is allowed.

Syringe can report success after the game crashes. Treat launch, return and evidence of a playable match separately. Only evidence from the current run can establish its outcome. Validate playability with the real game.
