# Windows Beta Testing

This guide covers **WISM Windows Beta RC Player21**, based on source commit `27221c277a6baa6a328cf503004b2157d785c9ea`. It is a release candidate, not a claim that every campaign, hardware configuration, or performance target has been validated.

Publication is pending; this guide is preparation, not an announcement that a download is available. Once published, use the matching asset and instructions on the [WISM releases page](https://github.com/blouns/wism/releases). Do not substitute an archive from a different release when reporting results. Consult [LICENSE.md](../LICENSE.md) for the current rights notice; this guide does not grant redistribution rights.

## Before Playing

1. Back up important saves before trying a new build. Keep the originals separate from any reproduction copies.
2. Extract the whole Windows archive into a new folder. Keep the executable and all accompanying data together; do not mix files from different builds or overwrite an older installation in place.
3. If the release provides a SHA-256 checksum, compare it with your downloaded archive using PowerShell `Get-FileHash -Algorithm SHA256` and the archive filename.
4. Launch `WISM.exe`. Unity and the development SDK are not needed to play the packaged build.
5. Record the release/archive name and the version shown in About WISM. Note any mods or custom world data.

Do not delete saves or reset all preferences as a first response to a problem. Preserve the failing state before attempting a workaround. Compatibility with every historical or modified save is not guaranteed; report refusals with the original save version when known.

## Useful Playthrough Checks

Play naturally. These are useful areas to observe, not a requirement to run an exhaustive checklist:

- Start a new campaign, use menus and keyboard commands, and confirm dialogs return control.
- Select, move, split, and reselect armies. For carriers and passengers, note both units' movement budgets and the terrain before and after each step.
- Search a site, collect rewards, and revisit it. Note whether a hero is present and has movement remaining.
- Manage production, defend and capture cities, and follow several human and AI turns.
- Save, return to the game, and load a copy. Check ownership, selection, locations, and movement without overwriting the only useful reproduction save.
- If a campaign reaches elimination or victory, note the order of messages, whose outcome is shown, and whether control returns appropriately.

## Known Limitations

- **AI planning pauses:** synchronous planning can still pause interaction for roughly a second, and duration depends on campaign size and hardware. This is a known Beta limitation, not a solved performance issue or an upper bound. Report sustained hangs, markedly longer pauses, or lost input separately.
- **Authored tower placement:** initial tower placement in Illuria remains deferred. This is separate from build/claim/raze mechanics; named search sites with tower-like artwork are not necessarily watchtowers.
- **Large army illustrations:** fuller portraits in the army overview remain deferred presentation work.
- **Endgame presentation:** additional visual and sequence polish remains deferred. Incorrect winners, missing elimination notices, or blocked controls are still bugs, not covered by that polish limitation.

These limitations do not mean that new regressions in movement, naval transport, city defense, or save/load should be ignored.

## Reporting a Problem

Use the [bug report form](https://github.com/blouns/wism/issues/new?template=bug_report.yml). Include:

- Release name, About WISM version, and source commit or archive SHA-256 if available. Distinguish a source hash from an archive hash.
- Windows version, relevant hardware, world/mods, clan and turn, and whether the game was new or loaded.
- Short, numbered steps, expected behavior, actual behavior, and frequency.
- For movement: unit types, selected stack, coordinates, terrain, and movement remaining before and after the action.
- For performance: whether the pause was during AI planning, movement, combat, or a dialog; approximate duration; whether it recovered; and whether inputs were ignored or delayed.
- A minimal reproduction save, relevant log, and screenshot or short recording when safe to share. State whether the save was made before or after the incident.

**GitHub issues and attachments are public.** Review logs, saves, images, filenames, and recordings for personal information, usernames, machine-specific paths, credentials, and unrelated desktop content. Share only material you have permission to disclose. Work on copies when redacting and say what was removed; do not edit the sole original save or upload an entire user-data folder. If the evidence cannot safely be shared, describe the issue without attaching it.

For suggestions rather than failures, use the [feature request form](https://github.com/blouns/wism/issues/new?template=feature_request.yml). Known issues can still benefit from new, clearly identified reproduction evidence; avoid opening duplicate reports for the same behavior.
