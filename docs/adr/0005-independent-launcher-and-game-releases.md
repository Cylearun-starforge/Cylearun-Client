# Install the launcher and game together and version them independently

Players install one distribution containing the launcher and its bundled `Game/` directory. Each component has its own version, payload and update policy. This allows a game hotfix to be mandatory while a concurrent launcher update stays optional, or vice versa.

A mandatory update for either component must be applied before play. Optional updates can be deferred. An unfamiliar local version alone does not establish a mandatory update. Component updates must preserve player settings, saves and the other component. Launcher-only development builds can exercise the same layout with a private game copy.

This decision describes the distribution contract. The local 0.3.0 skirmish milestone does not publish game files or implement the online updater.
