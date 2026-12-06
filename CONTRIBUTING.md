# Contributing to WISM

WISM (War in a Senseless Mind) is a turn-based fantasy strategy project with a C# engine and Unity frontend. Small, reproducible bug reports and focused changes are welcome.

## Before You Start

- Read the [README](README.md), [architecture notes](docs/architecture.md), and [public boundary guidance](docs/public-boundary.md).
- For player feedback, see [Beta testing](docs/beta-testing.md) and the [issue forms](https://github.com/blouns/wism/issues/new/choose).
- Search existing issues before opening a new one. Add new reproduction evidence to an existing report when it describes the same problem.
- Discuss substantial rule, save-format, AI behavior, or asset changes before implementing them. Separate bug fixes from changes to game balance.

## License and Assets

Read [LICENSE.md](LICENSE.md) before contributing. WISM is currently source-available, with all rights reserved, while licensing and asset provenance are audited. A public repository is not a general permission to redistribute or reuse its contents. This guide does not grant additional rights or introduce a contributor license agreement.

Only submit material you have the right to contribute. Document the source and license of any third-party dependency or asset in [Asset Provenance](docs/asset-provenance.md). Do not submit copied commercial artwork, maps, manuals, music, or sound effects without documented permission. Ask before adding material with uncertain rights.

## Development Setup

The current Windows development setup uses .NET 8 and Unity `6000.6.0f1`. From the repository root:

```powershell
dotnet build WismClient\WismClient.sln --configuration Release
dotnet test WismClient\WismClient.sln --configuration Release
```

Open `WismUnity/` with the specified Unity version. See [WismUnity](WismUnity/README.md) for plugin publication and frontend validation details.

Release builds can update the committed plugin DLLs and copied mod data consumed by Unity. Review those changes; include them only when intentionally publishing the corresponding engine or data change. Do not discard unrelated work while cleaning up generated files.

## Code and Test Expectations

- Keep rules, commands, replay, and deterministic state changes in `WismClient`. Unity owns presentation and input, not a second implementation of the rules.
- Route gameplay changes through the existing controllers and command stream. Follow nearby C# naming, formatting, and NUnit test patterns.
- Add a focused regression test for a bug. Where practical, show that it fails for the reported reason before the fix and passes afterward.
- Preserve movement budgets, ownership, save/load behavior, random-state handling, and turn ordering when they are outside the intended change.
- For Unity behavior, test the real input/command/presentation path when relevant. A core-only test does not establish that a dialog, camera, or button works.
- For performance changes, compare equivalent completed work and report both the measurement and its limits. Do not hide behavioral changes inside an optimization.
- Keep scene and prefab edits narrow. Retain their `.meta` files and inspect serialized diffs for unrelated changes.

## Pull Requests

Explain the player-visible problem, the scope of the change, and how you checked it. Include exact commands or test names and their outcomes; explicitly list checks not run. Screenshots help with UI changes, but do not replace behavioral tests.

Keep unrelated refactoring and generated-file churn out of the PR. If an issue is only partially addressed, say what remains rather than marking it resolved. Do not include automatic issue-closing keywords unless the change actually resolves that issue and the maintainer agrees with that scope.

Never commit credentials, personal save data, machine-specific paths, private tooling notes, or unredacted logs. Check attachments as carefully as source files.
