"""PC only. Resolve the same post-build configuration as the pinned FramePort release."""
import dataclasses
import hashlib
import json
from pathlib import Path
import shutil
import sys
import zipfile

from frameport.core import library
from frameport.install import installer
from frameport.patches import base, upstream
from frameport.recommend import catalog, engine
from frameport.game_update import apk_recipe_fingerprint


def configuration(entry):
    base.load_all()
    package = entry["package"]
    recipe = library.recipe_from_dict(entry["recipe"])
    replaced = (entry.get("build") or {}).get("superseded")
    if replaced:
        recipe = dataclasses.replace(recipe, patches=upstream.without_superseded(recipe.patches, replaced))
    config = installer.configuration_args(entry, recipe)
    # A store build can have a different name from the tested APK. Keep the actual package identity.
    if recipe.package != package or recipe.use_alt != config["recipe"]["alt"]:
        raise ValueError("wrong recipe")
    return config


def reuse(package, source, sha):
    # Only analysis of a previously verified APK, cached locally by exact digest and tool version.
    try:
        base.load_all()
        saved = json.loads(Path(source).read_bytes())
        analysis = library.analysis_from_dict(saved["analysis"])
        if analysis.package != package or saved["sha"] != sha:
            return False
        recipe = library.recipe_to_dict(engine.suggest(analysis))
        build = saved["build"]
        if (saved["alt"] != recipe["use_alt"] or saved["original"] != recipe["as_is"] or
                apk_recipe_fingerprint(recipe, package, build.get("superseded")) != saved["apk_recipe_fp"]):
            return False
        library.upsert_game(package, analysis=saved["analysis"], recipe=recipe, build=build, apk="unused.apk")
        return True
    except (OSError, KeyError, TypeError, ValueError):
        return False


def export(package, dest, mode, sha=None, source=None):
    if mode == "reuse" and not reuse(package, source, sha):
        return
    entry = library.game(package)
    if not entry or entry["package"] != package:
        raise ValueError("missing scan")
    record = catalog.lookup(package)
    if record and record.rev() != entry["recipe"].get("catalog_rev"):
        raise ValueError("stale recipe")
    if record:
        path = Path(catalog.catalog_dir())/"games"/(package+".yaml")
        if not path.is_file() or catalog.unusable_reason(catalog.yaml.safe_load(path.read_text(encoding="utf-8"))):
            raise ValueError("unsupported catalog record")
    config = configuration(entry)
    if mode == "scan":
        recipe = entry["recipe"]
        build = {k:v for k,v in (entry.get("build") or {}).items()
                 if k in ("apk_recipe_fp", "superseded", "source_version")}
        fp = apk_recipe_fingerprint(recipe, package, build.get("superseded"))
        saved = dict(analysis=entry["analysis"], build=build, sha=sha,
                     original=recipe["as_is"], alt=recipe["use_alt"], apk_recipe_fp=fp)
        Path("scan.json").write_text(json.dumps(saved), encoding="utf-8")
    patches = config["recipe"]["patches"]
    data = Path(catalog.catalog_dir()).parent
    agent = data / "agent/frameport_agent.py.txt"
    dest.mkdir(exist_ok=True)
    shutil.copyfile(agent, dest/"agent.py")
    if "frame.hw_video_decode" in patches:
        folder = data / "artifacts/hevc"
        raw = (folder/"manifest.json").read_bytes()
        with zipfile.ZipFile(dest/"hevc.zip","w",compression=zipfile.ZIP_DEFLATED) as z:
            z.writestr("manifest.json",raw)
            for name,digest in json.loads(raw)["files"].items():
                item = (folder/(name+".txt" if name=="podman.py" else name)).read_bytes()
                if hashlib.sha256(item).hexdigest()!=digest:
                    raise ValueError("bad codec bundle")
                z.writestr(name,item)
    if config["settings"].get("scene_emul") and config["settings"].get("scene_scan_request",1):
        shutil.copyfile(data/"artifacts/linux-arm64-bin/fp_roomscan",dest/"fp_roomscan")
        for image in (data/"artifacts/roomscan").glob("*.png"):
            shutil.copyfile(image,dest/image.name)
    obb = Path(entry["apk"]).parent/"obb"
    if mode != "reuse" and obb.is_dir():
        manifest = {p.name:p.stat().st_size for p in obb.iterdir() if p.is_file()}
        for old,new in installer.frame_names(package,manifest).items():
            if Path(new).name != new or not new.endswith(".obb"):
                raise ValueError("invalid expansion name")
            (obb/old).rename(obb/new)
    (dest/"configuration.json").write_text(json.dumps(config,allow_nan=False),encoding="utf-8")


if __name__=="__main__":
    export(sys.argv[1],Path(sys.argv[2]),*sys.argv[3:])
