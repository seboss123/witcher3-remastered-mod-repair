# witcher3-remastered-mod-repair

CLI tooling for repairing **The Witcher 3 Remastered** mod script conflicts without GUI automation.

This repo contains a small harness that drives **Script Merger Remastered**'s engine from the terminal, applies reviewed merge decisions deterministically, and verifies the full active script set with the bundled `WSCompiler`.

It does **not** include game files, mod files, personal paths, downloaded binaries, or the upstream merger source.

## What it fixes

- Compiled `precompiled.rsblob` conflicts that the merger reports as `Create Selected Merges`.
- Ordinary load-order/merge planning around those conflicts.
- Remastered 5.x API mismatches found after merging, via manual script patches described in `docs/remastered-api-fixes.md`.

It does not fix missing dependencies, broken assets, or mods with no Remastered-compatible version.

## Requirements

- Windows
- .NET 8 SDK
- PowerShell 7 (`pwsh`)
- Script Merger Remastered runtime from Nexus mods/13076, configured with your game directory

## Setup

```powershell
git clone https://github.com/seboss123/witcher3-remastered-mod-repair.git
cd witcher3-remastered-mod-repair
pwsh ./scripts/setup.ps1
```

`setup.ps1` clones the upstream merger source into `.upstream/`, adds `InternalsVisibleTo("SMRCli")`, patches the two reparse-point guards for Vortex-deployed junctions, and builds the harness. The installed merger folder is never modified.

## Configuration

Copy and edit the example:

```powershell
Copy-Item config/merge-config.example.json config/merge-config.json
```

```json
{
  "mergerDir": "C:\\Tools\\Script Merger Remastered",
  "targets": ["modCompiledA", "modLooseB"],
  "decisions": [
    { "contains": "W3DamageManagerProcessor.CanDismember", "use": "file", "file": "config/approved/canDismember.ws" }
  ],
  "postEdits": [
    { "output": "local/modExample.ws", "sourceFile": "config/approved/example.ws" }
  ]
}
```

- `targets`: mod names or blob-input names whose linked conflict groups should be merged. Empty means all available groups.
- `decisions`: match on the conflict identity text shown by `conflicts` mode. `use` is `first`, `second`, or `file`. File paths are relative to the config file directory.
- `postEdits`: optional loose output replacements after the merge, relative to `mod0000_MergedFiles/content/scripts`.

## Workflow

Always back up `MergeInventory.xml`, `mods.settings`, and `mod0000_MergedFiles` before a write.

```powershell
$harness = "src/SMRCli/bin/Release/net8.0-windows/SMRCli.dll"
$cfg = "config/merge-config.json"
$merger = "C:\\Tools\\Script Merger Remastered"

dotnet $harness scan $merger $cfg
dotnet $harness conflicts $merger $cfg
dotnet $harness merge $merger $cfg
python scripts/verify_active_scripts.py "D:\\Games\\The Witcher 3 - Remastered" $merger
```

- `scan`: read-only conflict/group summary.
- `conflicts`: prints decisions and full source text for unresolved conflicts, then writes a scratch preview and runs `WSCompiler check` on it.
- `merge`: applies configured decisions through the merger engine. No KDiff3 and no desktop automation.
- `verify_active_scripts.py`: requires `success: true` with zero errors on the full active loose-script set plus active blob references.

## GUI crash: `Managed paths cannot traverse directory links`

If the stock GUI crashes on launch after Vortex redeploys mods, the embedded blob-merge state references a reparse point. Do not patch the installed merger DLL.

1. Back up `MergeInventory.xml`, `mods.settings`, the merged mod folder, and the linked file.
2. Find links in the state with `SafePath` (including `.smr-disabled` backups).
3. For a live link, replace it with a real copy of its exact bytes; verify the hash still matches the manifest.
4. For a dangling `.smr-disabled` link, remove the link after recording its target.
5. Verify with the installed engine via reflection: `BlobMergeTransaction.ReadApplied(MergeInventory.xml, modsRoot, MergeInventory.xml)` must return without throwing.

## Safety rules

- Close The Witcher 3 before merging.
- Never let KDiff3 open for this workflow; unresolved conflicts must be decided in `merge-config.json`.
- Semantic choices are user decisions. Do not guess which gameplay behavior wins.
- A post-edit leaves the blob-merge manifest hash stale. That is acceptable for game startup, but Script Merger may flag the output as manually edited.

## License

Harness code: MIT. See `LICENSE`.

Upstream Script Merger Remastered is GPL-2.0 and is not vendored here. See `THIRD_PARTY_NOTICES.md`.
