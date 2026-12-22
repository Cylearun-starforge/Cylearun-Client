# Compile-Time Isolation of the Diagnostics Module

Developer diagnostics (game path/protocol overrides, `spawn.ini` inspection and export, external `.SAV` loading, raw IRC traffic console, `#cncnet-yr` channel switching, offline demo rooms, and polygon hit-test wireframes) live in a separate `Cylearun.Diagnostics` assembly referenced by `Cylearun.Launcher` strictly when `'$(Configuration)' == 'Debug'`. Standard WPF XAML files do not support `#if DEBUG`, and runtime visibility flags still ship developer code, BAML resources, and Windows Forms dialog dependencies inside public releases.

## Considered Options
- **Runtime `IsDebugMode` flag with `Ctrl+Shift+F12` toggle (previous approach)**: Dropped because it shipped developer UI, `UseWindowsForms`, and override logic inside `Release` binaries and risked exposing technical clutter to players.
- **MSBuild `<Page Remove>` inside a single project**: Rejected in favor of a dedicated assembly so the compiler and output directory guarantee physical absence of `Cylearun.Diagnostics.dll` and `System.Windows.Forms` in `Release`.

## Consequences
- `dotnet publish -c Release` ships zero diagnostic code, zero diagnostic BAML, and zero `System.Windows.Forms` dependency in `Cylearun.Launcher`.
- CI builds and publishes `-c Release` only; developers verify `-c Debug` locally.
- Debug integration relies on a minimal `partial void AttachDiagnostics(MainWindow window)` hook kept in `*.Diagnostics.cs` files excluded outside `Debug`.
