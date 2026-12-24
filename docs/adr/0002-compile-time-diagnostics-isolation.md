# Compile-Time Isolation of the Diagnostics Module

The launcher references the separate `Cylearun.Diagnostics` assembly only in `Debug` and `Developer`. The assembly compiles one WPF window for the selected build. This keeps programmer controls, BAML resources, and Windows Forms dependencies out of the MOD developer build.

## Considered Options
- **Runtime `IsDebugMode` flag with `Ctrl+Shift+F12` toggle (previous approach)**: Dropped because it shipped developer UI, `UseWindowsForms`, and override logic inside `Release` binaries and risked exposing technical clutter to players.
- **MSBuild `<Page Remove>` inside a single project**: Rejected in favor of a dedicated assembly so the compiler and output directory guarantee physical absence of `Cylearun.Diagnostics.dll` and `System.Windows.Forms` in `Release`.

## Consequences
- `dotnet publish -c Release` ships zero diagnostic code, zero diagnostic BAML, and zero `System.Windows.Forms` dependency in `Cylearun.Launcher`.
- `dotnet build -c Developer` enables optimizations and omits PDB files. It works without an update channel. F12 opens a read-only `spawn.ini` preview that can be copied or exported to a new text file. An optional overlay shows polygon hit-test outlines. The launcher ignores custom launch commands saved by a Debug build.
- Only `Debug` offers game path and launch protocol overrides, external save loading, raw IRC traffic, official YR channel switching and offline demo rooms.
- The launcher excludes `*.Diagnostics.cs` from the player build. Its partial `AttachDiagnostics` hook compiles away in that configuration.
