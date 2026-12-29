"""Read-only inventory. Match the bundled module definitions, never run detected programs."""
import base64
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import zlib


def little_text(path):
    try:
        if path.is_symlink() or not path.is_file() or path.stat().st_size > 65536:
            return ""
        with path.open("rb") as stream:
            return stream.read(65536).decode("utf-8", "replace")
    except OSError:
        return ""


def small_metadata(path):
    try:
        obj = json.loads(little_text(path))
        return obj if isinstance(obj, dict) else {}
    except (ValueError, RecursionError):
        return {}


def flatpak_inventory():
    rows = {}
    if not shutil.which("flatpak"):
        return rows
    for scope in ("--system", "--user"):
        try:
            result = subprocess.run(["flatpak", "list", scope, "--app", "--columns=application,version,active"],
                                    timeout=10, stdin=subprocess.DEVNULL, capture_output=True, encoding="utf-8",
                                    errors="replace", env={**os.environ, "LC_ALL": "C"})
        except (OSError, subprocess.TimeoutExpired):
            continue
        if result.returncode == 0:
            for line in result.stdout.splitlines():
                fields = line.split("\t")
                if fields:
                    rows[fields[0]] = (scope, *(fields[1:] + ["", ""])[:2])
    return rows


def version_text(text):
    if isinstance(text, str) and re.fullmatch(r"[a-zA-Z0-9._+-]{1,60}", text.strip()) and re.search(r"\d", text):
        return text.strip()
    return ""


def version_state(current, tag):
    # Compare ordinary release numbers only. Source revisions and unrelated version schemes have no order.
    def parts(value):
        m = re.fullmatch(r"[vV]?(\d+(?:\.\d+){1,3})(?:[-+](.+))?", value)
        if not m:
            return None
        numbers = tuple(map(int, m[1].split(".")))
        return numbers + (0,) * (4 - len(numbers))
    if not current:
        return "unknown"
    if current.lower().removeprefix("v") == tag.lower().removeprefix("v"):
        return "current"
    a, b = parts(current), parts(tag)
    if a and b and a != b:
        return "newer" if a > b else "available"
    return "unknown"


def file_key(path):
    info = path.lstat()
    return [info.st_dev, info.st_ino, info.st_mode, info.st_size, info.st_mtime_ns,
            os.readlink(path) if path.is_symlink() else ""]


def local_path(home, name):
    if not name or Path(name).is_absolute() or ".." in Path(name).parts:
        raise ValueError("Недопустимый путь модуля.")
    path = home / name
    if path.parent.resolve() != path.parent:
        raise ValueError("Изменился путь модуля.")
    return path


def probe_file(home, name):
    path = home / name
    # Some packages use a 'current' symlink to a release in their own directory.
    try:
        real = path.resolve(strict=True)
        return real.is_relative_to(home) and real.is_file() and real.stat().st_size > 0
    except (OSError, RuntimeError):
        return False


def installed_version(home, pkg, paths):
    for name in paths:
        path = home / name
        if path.name == "current" and path.is_symlink():
            link = path
        elif not path.is_symlink() and path.is_dir():
            link = path / "current"
        else:
            continue
        if link.is_symlink():
            match = re.search(r"(?<!\d)[vV]?(\d+(?:\.\d+){1,3})(?!\d)", Path(os.readlink(link)).name)
            if match:
                return match[1]
        for folder in (path, link):
            if not folder.is_dir() or not folder.resolve().is_relative_to(home):
                continue
            for key in ("VERSION", "version.txt", ".version", "VERSION.txt"):
                value = version_text(little_text(folder / key))
                if value:
                    return value
            for key in ("plugin.json", "release.json", "manifest.json", "package.json"):
                value = version_text(small_metadata(folder / key).get("version"))
                if value:
                    return value
    return ""


def markers(home, pkg, paths):
    """Choose positive identifiers, not a match on the name of a directory alone."""
    folder, kind = pkg["folder"], pkg["kind"]
    if kind == "plugin":
        return [s + "/plugin.json" for s in paths
                if small_metadata(home / s / "plugin.json").get("id") == Path(s).name]
    if kind == "steam":
        main = "devkit-game/" + folder + "/" + pkg["entry"]
        return [main] if probe_file(home, main) else []
    if kind == "wizard":
        start = pkg["keep"] + "/FrameCommander.desktop"
        if pkg.get("file", "").endswith(".desktop"):
            return [start] if probe_file(home, start) and (home / start).stat().st_size == pkg["bytes"] else []
        return [start] if "FrameCommander-start.sh" in little_text(home / start) else []
    if kind in ("desktop", "terminal"):
        where = pkg.get("launcher") or pkg["keep"] + "/" + pkg["entry"]
        return [where] if probe_file(home, where) else []
    if folder == "FullKeyboard":
        binary = ".local/share/framekeyboard/current/bin/framekeyboard"
        launcher = ".local/bin/framekeyboard"
        return [binary] if probe_file(home, binary) and (
            "framekeyboard/current" in little_text(home / launcher) or
            "Name=Full Keyboard" in little_text(home / ".local/share/applications/framekeyboard.desktop")) else []
    if folder == "Framey":
        return ["framey/framey.py"] if probe_file(home, "framey/framey.py") else []
    if folder == "OBSFrame" and not probe_file(home, "bin/obs-arm64"):
        return []
    found = []
    check = pkg.get("check")
    if check and probe_file(home, check) and not check.endswith((".service", ".desktop")):
        found.append(check)
    for name in paths:
        if name.endswith((".service", ".timer", ".desktop")):
            text = little_text(home / name)
            if re.search(r"(?m)^(?:ExecStart|Exec|OnBootSec|OnUnitActiveSec)=", text):
                found.append(name)
        elif name.startswith(".local/bin/") and probe_file(home, name):
            found.append(name)
    if not found and pkg.get("keep"):
        entry = pkg["keep"] + "/" + pkg["entry"]
        if probe_file(home, entry):
            found.append(entry)
    if not found and check and (home / check).is_dir():
        directory = (home / check).resolve()
        if directory.is_relative_to(home):
            for sub in ("", "bin", "app"):
                base = directory / sub
                if base.is_dir() and not base.is_symlink():
                    with os.scandir(base) as files:
                        for f in files:
                            if f.is_file(follow_symlinks=False) and (os.access(f.path, os.X_OK) or
                                    f.name.endswith((".py", ".sh", ".so", ".vrmanifest"))):
                                found.append(Path(f.path).relative_to(home).as_posix())
                                break
                if found:
                    break
    return found


def catalog_evidence(home, signals):
    found = []
    for name in signals or []:
        if name.startswith("/"):
            if Path(name).is_file():
                found.append(name)
        elif probe_file(home, name):
            found.append(name)
    return found


def appimages(home, folder):
    patterns = {
        "WayVR": r"WayVR(?:-v?\d+(?:\.\d+){1,3}-frame-desktop)?\.AppImage",
        "LocalSend": r"LocalSend-\d+(?:\.\d+){1,3}-steamframe\.AppImage",
        "SweatXR": r"sweatxr-linux-arm64\.AppImage",
        "JellyXR": r"JellyXR-linux-arm64\.AppImage",
    }
    if folder not in patterns:
        return []
    paths = []
    for root in (home / "Applications", home / ".local/bin"):
        if not root.is_dir() or root.resolve() != root:
            continue
        for path in root.iterdir():
            if not re.fullmatch(patterns[folder], path.name, re.I) or path.is_symlink() or not path.is_file():
                continue
            with path.open("rb") as stream:
                header = stream.read(20)
            if header.startswith(b"\x7fELF\x02\x01") and header[18:20] == b"\xb7\x00":
                paths.append(path.relative_to(home).as_posix())
    return paths


def devkit_entries(home):
    base = home / "devkit-game"
    entries = {}
    if not base.is_dir() or base.resolve() != base:
        return entries
    for path in base.glob("*-argv.json"):
        name = path.name.removesuffix("-argv.json")
        if not re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9_-]{0,62}", name) or name.lower() in (
                "steam", "steamdeckard", "steamvr", "steamvrdeckard"):
            continue
        try:
            argv = json.loads(little_text(path))
        except (ValueError, RecursionError):
            continue
        if isinstance(argv, list) and argv and isinstance(argv[0], str):
            entries["devkit-game/" + name] = argv[0].strip('"').removeprefix("./")
    return entries


def installation_layout(home, pkg, entries=None):
    """Alternative documented and Devkit locations. Never use a path supplied by a launcher."""
    plan = pkg["uninstall"]
    kind, folder = pkg["kind"], pkg["folder"]
    # Only the previous Commander receipt authorizes cleanup of the archive install.
    # The official ~/Applications copy and user settings must never enter its removal plan.
    if kind == "videoframevr" and (home / ".local/state/frame-commander/modules/VideoFrameVR.json").is_file():
        old = ".local/opt/VideoFrameVR"
        return dict(pkg, legacy=True, kind="desktop", folder="VideoFrameVR", keep=old, entry="launch.sh",
                    uninstall={"method": "files", "paths": [old, ".local/share/applications/fc-VideoFrameVR.desktop"],
                               "services": []})
    if kind not in ("desktop", "steam") or pkg.get("build") or pkg.get("file", "").endswith(".desktop"):
        return pkg
    dirs = {
        "FramePlayerX": ["frameplayerx", "Applications/FramePlayerX"],
        "FramePlayer": ["frameplayer", "Applications/FramePlayer"],
        "FrameTube": ["Applications/FrameTube"],
        "KnockThru": ["KnockThru", "Applications/KnockThru", "Games/KnockThru"],
    }.get(folder, [])
    if kind == "desktop" and pkg["entry"] not in ("launch.sh", "install.sh"):
        dirs = dirs + ["devkit-game/" + folder]
    if entries is None:
        entries = devkit_entries(home)
    default = "devkit-game/" + folder
    if kind == "steam":
        dirs = dirs + [root for root, argv in entries.items() if root != default and argv == pkg["entry"]]
    matches = [s for s in dirs if probe_file(home, s + "/" + pkg["entry"])]
    loose = appimages(home, folder)
    if loose:
        if matches or len(loose) > 1 or any(os.path.lexists(home / s) for s in plan["paths"]):
            return dict(pkg, multiple=loose + matches)
        return dict(pkg, alternate=loose[0], single=True, uninstall=dict(plan, paths=loose, shortcut=None))
    for root in [default, *matches]:
        if root.startswith("devkit-game/") and (home / (root + "-argv.json")).exists() and \
                entries.get(root) != pkg["entry"]:
            return dict(pkg, multiple=[root])
    if kind == "steam":
        if not matches and probe_file(home, default + "/" + pkg["entry"]):
            if not (home / (default + "-argv.json")).exists():
                # The author may use devkit-game as a folder without registering a Steam shortcut.
                return dict(pkg, uninstall=dict(plan, shortcut=None))
    if not matches:
        return pkg
    if len(matches) > 1 or any(os.path.lexists(home / s) for s in plan["paths"]):
        return dict(pkg, multiple=matches)
    root = matches[0]
    paths = [root]
    shortcut = None
    if root.startswith("devkit-game/") and (home / (root + "-argv.json")).is_file():
        shortcut = Path(root).name
        paths.extend(root + suffix for suffix in ("-argv.json", "-settings.json", "-env.json"))
    return dict(pkg, alternate=root, uninstall=dict(plan, paths=paths, shortcut=shortcut))


def player_files(home, pkg, paths):
    """Recognize the official layout without importing anything from the device."""
    root, menu = (local_path(home, name) for name in pkg["uninstall"]["paths"])
    releases, link = root / "releases", root / "current"
    if (root.is_symlink() or root.is_mount() or releases.is_symlink() or releases.is_mount()
            or not link.is_symlink() or menu.is_symlink()):
        return None
    version = version_text(small_metadata(root / "install.json").get("version"))
    target = os.readlink(link)
    if not version or not re.fullmatch("releases/" + re.escape(version) + r"-[a-f0-9]{16}(-[a-f0-9]{8})?", target):
        return None
    current = root / target
    if current.is_symlink() or current.is_mount():
        return None
    meta = small_metadata(current / "RELEASE.json")
    if (meta.get("app_id"), meta.get("architecture"), meta.get("version")) != ("videoframevr", "aarch64", version):
        return None
    launcher, helper = root / "videoframevr.sh", root / "helper.pyz"
    if any(p.is_symlink() or not p.is_file() or p.stat().st_size == 0
           for p in (launcher, helper, current / "launch.sh")):
        return None
    if "VIDEOFRAMEVR_UPDATE_HELPER=" not in little_text(launcher):
        return None
    if menu.exists() and ('Exec="' + str(launcher) + '"') not in little_text(menu).splitlines():
        return None
    files = [home / name for name in paths] + [launcher, helper, link, root / "install.json",
                                                current / "RELEASE.json", current / "launch.sh"]
    return version, {str(p.relative_to(home)): file_key(p) for p in files}


def recorder_files(home, pkg):
    # The official installer owns current/previous symlinks. Never run a
    # discovered launcher just to find a version, or trust its local digest.
    root = local_path(home, ".local/share/FrameORec")
    versions, link, entry = root / "versions", root / "current", root / "frameorec"
    if (root.is_symlink() or root.is_mount() or versions.is_symlink() or versions.is_mount()
            or not link.is_symlink() or not entry.is_symlink()
            or os.readlink(entry) != "current/launcher.py"):
        return None
    target = os.readlink(link)
    match = re.fullmatch(r"versions/(\d+\.\d+\.\d+)-arm64", target)
    if not match:
        return None
    current = root / target
    if current.is_symlink() or current.is_mount():
        return None
    meta = small_metadata(current / "package.json")
    version = match[1]
    if (meta.get("app"), meta.get("arch"), meta.get("version")) != ("FrameORec", "arm64", version):
        return None
    launcher, manifest = current / "launcher.py", root / "frameorec.vrmanifest"
    # helperSha256 pins the concatenated SHA-256 digests in this order.
    # Removal may invoke the native overlay to unregister its VR manifest.
    files = [launcher, current / "frameorec", current / "libopenvr_api.so", manifest]
    if any(p.is_symlink() or not p.is_file() or p.stat().st_size > 8 << 20 for p in files):
        return None
    digest = hashlib.sha256()
    for path in files:
        digest.update(hashlib.sha256(path.read_bytes()).digest())
    verified = (version == pkg["tag"].removeprefix("v")
                and digest.hexdigest() == pkg.get("helperSha256")
                and little_text(current / "digest") == pkg["sha256"])
    identity = {str(p.relative_to(home)): file_key(p) for p in files + [link, entry, current / "package.json"]}
    return version, identity, verified


def scan_module(home, pkg, flatpaks, signals=None, siblings=None):
    """Return only the metadata needed to show and revalidate the proposed actions."""
    extra = catalog_evidence(home, signals)
    if not pkg:
        return {"source": "detected", "paths": extra} if extra else None
    official_player = pkg["kind"] == "videoframevr"
    if pkg.get("multiple"):
        return {"source": "conflict", "paths": pkg["multiple"]}
    folder, plan = pkg["folder"], pkg["uninstall"]
    rec = local_path(home, ".local/state/frame-commander/modules/" + folder + ".json")
    if rec.is_symlink():
        raise ValueError("Недопустимая ссылка на запись модуля.")
    saved = None
    if rec.exists():
        if not rec.is_file() or rec.stat().st_size > 16 * 1024 * 1024:
            raise ValueError("Повреждённая запись модуля.")
        saved = json.loads(rec.read_text(encoding="utf-8"))
        if not isinstance(saved, dict) or not re.fullmatch("[a-f0-9]{64}", str(saved.get("sha256"))) or not isinstance(saved.get("files"), dict):
            raise ValueError("Повреждённая запись модуля.")
    if not saved and siblings and any((rec.parent / (other + ".json")).is_file() for other in siblings):
        return None
    paths = [s for s in plan["paths"] if os.path.lexists(local_path(home, s))]
    source = "managed" if saved else "external"
    version = ""
    mode = ""
    identity = {}
    recorder = pkg["kind"] == "frameorec"
    if recorder:
        if not paths:
            return None
        found = recorder_files(home, pkg)
        if not found:
            return {"source": "conflict", "paths": paths}
        version, identity, verified = found
        if not verified:
            # FrameORec can update itself. Show the installed version even
            # when its uninstaller is newer than the one in our allowlist.
            return {"source": source, "version": version, "paths": paths, "selfUpdating": True,
                    "helperMismatch": True, "canRemove": False, "canUpdate": False}
    elif official_player:
        if not paths:
            return None
        player = player_files(home, pkg, paths)
        if not player:
            return {"source": "conflict", "paths": paths}
        version, identity = player
        # External installations lack the verified helper saved by Commander.
        # Keep a newer player visible, but only offer actions we can perform.
        if not saved:
            helper = local_path(home, "Applications/VideoFrameVR/helper.pyz")
            with helper.open("rb") as stream:
                digest = hashlib.sha256(stream.read(1024 * 1024)).hexdigest()
            if digest != pkg.get("helperSha256") and digest not in (pkg.get("previousHelperSha256") or []):
                return {"source": source, "version": version, "paths": paths,
                        "selfUpdating": True, "helperMismatch": True,
                        "canRemove": False, "canRepairSteam": False, "canUpdate": False}
    elif plan["method"] == "flatpak":
        app = pkg["args"][0]
        if app in flatpaks:
            scope, ver, commit = flatpaks[app]
            version = version_text(ver)
            identity["flatpak"] = [scope, ver, commit]
            if scope == "--system":
                return {"source": "system", "version": version, "paths": [app]}
        elif not saved:
            return {"source": "detected", "paths": extra} if extra else None
        elif not shutil.which("flatpak"):
            raise ValueError("Нет доступа к Flatpak.")
        else:
            # A failed Flatpak query is not proof of removal.
            return {"source": "conflict", "paths": [app]}
    else:
        if pkg.get("alternate"):
            hits = [pkg["alternate"] if pkg.get("single") else pkg["alternate"] + "/" + pkg["entry"]]
        else:
            hits = markers(home, pkg, paths) if paths else []
        if not saved and not hits:
            if extra:
                return {"source": "detected", "paths": extra}
            if paths and pkg["kind"] not in ("wizard", "plugin"):
                return {"source": "conflict", "paths": paths}
            return None
        if not saved and siblings:
            return {"source": "ambiguous", "paths": paths}
        if not saved and pkg["kind"] == "plugin" and len(hits) != len(paths):
            return {"source": "conflict", "paths": paths}
        if not saved and pkg["kind"] == "script" and len(plan["paths"]) > 1 and len(paths) == 1 and all(
                m.endswith((".service", ".desktop", ".timer")) for m in hits):
            return {"source": "conflict", "paths": paths}
        if not hits and saved:
            mode = "partial"
        for name in sorted(set(paths + hits)):
            path = home / name
            if path.is_mount() or (path.is_symlink() and not path.resolve().is_relative_to(home)):
                return {"source": "conflict", "paths": paths}
            identity[name] = file_key(path)
        version = installed_version(home, pkg, paths)
        if pkg.get("single") and folder == "WayVR" and not saved:
            match = re.search(r"\d+(?:\.\d+){1,3}", pkg["alternate"])
            version = match[0] if match else ""
    if saved:
        identity["receipt"] = file_key(rec)
        version = version or version_text(saved.get("tag")) or (pkg["tag"] if saved["sha256"] == pkg["sha256"] else "")
    overlay = folder in ("FrameComfort", "Fratio")
    if overlay or folder in ("FramecastGo", "ThreeT"):
        # Standalone copies may share paths but have their own launchers, updates or data.
        trusted = bool(saved)
        if overlay and saved:
            helper = local_path(home, "fratio/app/fratio" if folder == "Fratio" else
                                ".local/share/vrw-comfort/frame-comfortctl")
            trusted = (saved["sha256"] == pkg["sha256"] and not helper.is_symlink() and helper.is_file()
                       and helper.stat().st_size <= 16 << 20
                       and hashlib.sha256(helper.read_bytes()).hexdigest() == pkg.get("helperSha256"))
        if not trusted:
            return {"source": "detected", "version": version, "paths": paths, "canUpdate": False, "canRemove": False}
    if pkg.get("legacy"):
        mode = "legacy"
    elif pkg["kind"].startswith("wizard"):
        mode = "wizard"
    mode = mode or version_state(version, pkg["tag"])
    stamp = hashlib.sha256(json.dumps([folder, source, version, mode, identity],
                                     sort_keys=True, ensure_ascii=True).encode()).hexdigest()
    return {"source": source, "version": version, "paths": paths, "stamp": stamp, "state": mode,
            "canRemove": True, "canUpdate": not (official_player or recorder or overlay) and mode in ("available", "unknown"),
            "canRepairSteam": official_player,
            "found": extra, "selfUpdating": official_player or recorder or overlay, "shortcut": plan.get("shortcut"), "alternate": pkg.get("alternate")}


def inventory(home, packed):
    entries = json.loads(zlib.decompress(base64.b64decode(packed)))
    flatpaks = flatpak_inventory()
    devkit = devkit_entries(home)
    result = {}
    for entry in entries:
        try:
            pkg = entry.get("package")
            item = scan_module(home, installation_layout(home, pkg, devkit) if pkg else None,
                               flatpaks, entry.get("detect"), entry.get("siblings"))
        except (OSError, RuntimeError, TypeError, ValueError, RecursionError):
            item = {"source": "conflict", "paths": []}
        if item:
            result[entry["repo"]] = item
    return result
