"""Rebuild the independent FramePort data archive from a reviewed Git checkout (PyYAML)."""
import json
from pathlib import Path
import re
import subprocess
import sys
import zipfile

import yaml


def build(root, output):
    revision = subprocess.check_output(["git", "-C", root, "rev-parse", "HEAD"], text=True).strip()
    if not re.fullmatch("[0-9a-f]{40}", revision):
        raise ValueError("Invalid FramePort revision")
    games = {}
    with zipfile.ZipFile(output, "w") as archive:
        def add(name, data):
            archive.writestr(zipfile.ZipInfo(name), data, compress_type=zipfile.ZIP_DEFLATED)

        for name in ("LICENSE", "THIRD_PARTY_NOTICES.md"):
            add(name, (root / name).read_bytes())
        for file in sorted((root / "catalog/games").glob("*.yaml")):
            data = file.read_bytes()
            game = yaml.safe_load(data)
            if game.get("kind", "quest") != "quest":
                continue
            package = game["package"]
            if package in games or not re.fullmatch(r"[a-zA-Z0-9_]+(?:\.[a-zA-Z0-9_]+)+", package):
                raise ValueError(file.name)
            status = game.get("status", "unknown")
            if status not in {"works", "issues", "unsupported", "unknown"}:
                raise ValueError(status)
            games[package] = dict(title=game.get("title") or package, status=status,
                                  version=str(game.get("tested_version") or ""),
                                  date=str((game.get("verified") or {}).get("date") or ""),
                                  notes=str(game.get("notes") or ""), original=bool(game.get("as_is")),
                                  minimum=str(game.get("min_app") or ""))
            add("games/" + file.name, data)
        if not games:
            raise ValueError("Empty catalog")
        tree = subprocess.check_output(["git", "-C", root, "rev-parse", "HEAD:catalog/games"], text=True).strip()
        add("index.json", json.dumps(dict(revision=revision, tree=tree, games=games), ensure_ascii=False))
        add("SOURCE.txt", f"FramePort by spoopyghosty0 and contributors, GPL-3.0-only\n"
            f"https://github.com/spoopyghosty0/frameport/tree/{revision}/catalog/games\n"
            "Original Quest YAML files, unmodified. Frame Commander adds index.json, "
            "a machine-readable selection of their compatibility fields. PC VR games omitted.\n")
    print(f"{len(games)} Quest packages, revision {revision}")


if __name__ == "__main__":
    build(Path(sys.argv[1]).resolve(), Path(__file__).resolve().parents[1] / "vendor/FramePort-Catalog.zip")
