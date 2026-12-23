# AGENTS.md — Cylearun-Client

## Delegation and Review

- Delegate independent tasks in parallel when beneficial. Keep small, tightly coupled changes local.
- Prefer fresh-context subagents. Fork only when the prior conversation is essential.
- Select the model and reasoning effort according to task complexity and risk.
- Define scope, file ownership, and expected evidence before delegating.
- Subagents report results, evidence, and remaining uncertainties. The lead agent independently verifies their work.
- Request independent review for high-risk changes, especially game launch files, room protocol compatibility, and release packaging. Reviewers report actionable findings with evidence. No findings is a valid outcome.

## Architecture & Compatibility Guardrails
- **Pure native C# + WPF**: Do NOT introduce Vue, Electron, WebView2, or Node runtime dependencies.
- **Windows 7 SP1–11 compatibility**: Keep `TargetFramework` strictly at `net6.0` (`Cylearun.Core`, tests) / `net6.0-windows` (`Cylearun.Launcher`, `Cylearun.Installer`) and `LangVersion` at `10.0`.
- **Borderless game client window**: Never add a Windows title bar or `─ / □ / ✕` buttons, and never enable `AllowsTransparency="True"` on `MainWindow` (forces software rendering on Win7).
- **TDD at public seams**: Follow the `tdd` skill — write vertical red → green slices against public boundaries, use independent literals / upstream CnCNet golden fixtures (no tautological assertions), and mock only external network/filesystem boundaries.

## Verification Commands
```powershell
dotnet build CylearunClient.sln -c Release
dotnet test CylearunClient.sln -c Release --no-build
```

## Agent skills

### Issue tracker

Issues and specs live in GitHub Issues (`Cylearun-starforge/Cylearun-Client`) via `gh` CLI. See `docs/agents/issue-tracker.md`.

### Triage labels

Uses the five default canonical triage labels (`needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, `wontfix`). See `docs/agents/triage-labels.md`.

### Domain docs

Single-context layout (`GLOSSARY.md` at repo root and ADRs in `docs/adr/`). See `docs/agents/domain.md`.
