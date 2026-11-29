#!/usr/bin/env python3
"""Full compile check for the active Witcher 3 Remastered loose-script set."""

import argparse
import json
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path


def settings_map(settings: Path):
    result = {}
    for block in re.split(r"\r?\n\s*\r?\n", settings.read_text(encoding="utf-8-sig")):
        m = re.search(r"^\[(.+?)\]", block.strip())
        if not m:
            continue
        enabled = re.search(r"^Enabled=(\d)", block, re.M)
        priority = re.search(r"^Priority=(\d+)", block, re.M)
        result[m.group(1)] = {
            "enabled": enabled.group(1) == "1" if enabled else True,
            "priority": int(priority.group(1)) if priority else 9999,
        }
    return result


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("game_dir")
    ap.add_argument("merger_dir")
    args = ap.parse_args()

    game = Path(args.game_dir)
    merger = Path(args.merger_dir)
    mods = game / "Mods"
    settings = Path.home() / "Documents" / "The Witcher 3" / "mods.settings"
    if not settings.exists():
        settings = merger / "mods.settings"

    entries = settings_map(settings)
    winners = {}
    for mod_dir in [p for p in mods.iterdir() if p.is_dir() and p.name.startswith("mod")]:
        info = entries.get(mod_dir.name, {"enabled": True, "priority": 9999})
        if not info["enabled"]:
            continue
        scripts = mod_dir / "content" / "scripts"
        if not scripts.exists():
            continue
        for script in scripts.rglob("*.ws"):
            if script.name.endswith(".smr-disabled"):
                continue
            rel = script.relative_to(scripts).as_posix()
            if rel not in winners or info["priority"] < winners[rel][0]:
                winners[rel] = (info["priority"], script)

    work = Path(tempfile.mkdtemp(prefix="w3-active-scripts-"))
    try:
        for rel, (_, source) in winners.items():
            dest = work / rel
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(source, dest)

        refs = []
        for mod_dir in [p for p in mods.iterdir() if p.is_dir() and p.name.startswith("mod")]:
            info = entries.get(mod_dir.name, {"enabled": True, "priority": 9999})
            if not info["enabled"]:
                continue
            refs.extend((mod_dir / "content").glob("*.rsblob"))

        compiler = merger / "Tools" / "WSCompiler" / "WSCompiler.exe"
        cmd = [
            str(compiler), "check",
            "--scripts", str(work),
            "--vanilla", str(game / "content" / "content0" / "scripts"),
        ]
        for ref in refs:
            cmd += ["--reference", str(ref)]
        cmd += ["--json"]

        completed = subprocess.run(cmd, capture_output=True, text=True, timeout=300)
        try:
            data = json.loads(completed.stdout)
        except json.JSONDecodeError:
            print(completed.stdout)
            print(completed.stderr, file=sys.stderr)
            return completed.returncode

        print(json.dumps(data, indent=2))
        return 0 if data.get("success") and completed.returncode == 0 else 1
    finally:
        shutil.rmtree(work, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main())
