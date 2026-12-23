"""Read SteamOS installation metadata. Never evaluate launcher commands."""
import base64
import configparser
from contextlib import closing
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import time


def read(path, limit=8 << 20):
    if not path.is_file() or path.stat().st_size > limit:
        raise ValueError("Invalid metadata file")
    with path.open("rb") as file:
        return file.read(limit)


def text_vdf(data):
    """KeyValues1 text, used by libraryfolders.vdf and Steam app manifests."""
    pattern = r'//[^\n]*|"(?:\\.|[^"\\])*"|[{}]|[^\s{}"]+'
    tokens = (m[0] for m in re.finditer(pattern, data.decode("utf-8-sig", "replace"))
              if not m[0].startswith("//"))

    def string(token):
        if not token.startswith('"'):
            return token
        return re.sub(r'\\(["\\])', r'\1', token[1:-1])

    def obj(depth):
        if depth > 24:
            raise ValueError("Too deeply nested")
        result = {}
        for key in tokens:
            if key == "}":
                return result
            value = next(tokens, None)
            if value is None:
                raise ValueError("Missing value")
            result[string(key).lower()] = obj(depth+1) if value == "{" else string(value)
        if depth:
            raise ValueError("Missing closing brace")
        return result

    return obj(0)


def binary_vdf(data):
    """Steam shortcuts use binary KeyValues. Skip scalar fields we do not need."""
    pos = 0

    def string():
        nonlocal pos
        end = data.index(b"\0", pos)
        value = data[pos:end].decode("utf-8", "replace")
        pos = end+1
        return value

    def obj(depth):
        nonlocal pos
        if depth > 24:
            raise ValueError("Too deeply nested")
        result = {}
        while pos < len(data):
            kind = data[pos]
            pos += 1
            if kind == 8:
                return result
            key = string().lower()
            if kind == 0:
                result[key] = obj(depth+1)
            elif kind == 1:
                result[key] = string()
            elif kind in (2, 3, 4, 6, 7, 10):
                length = 8 if kind in (7, 10) else 4
                result[key] = int.from_bytes(data[pos:pos+length], "little")
                pos += length
            else:
                raise ValueError("Unsupported shortcut field")
        if depth:
            raise ValueError("Truncated shortcuts")
        return result

    return obj(0)


def flatpak_apps():
    binary = Path("/usr/bin/flatpak")
    if not binary.is_file():
        return []
    output = subprocess.run([str(binary), "list", "--app", "--columns=application,name"],
                            stdin=subprocess.DEVNULL, capture_output=True, timeout=6, check=True,
                            encoding="utf-8", errors="replace").stdout
    return [(line.split()[0], line.split(maxsplit=1)[-1]) for line in output.splitlines() if line.strip()]


def other_stores(home, warnings):
    """Yield only local installations from launchers, never account or ownership lists."""
    for config in (home / ".config", home / ".var/app/com.heroicgameslauncher.hgl/config"):
        for sub, source in (
                ("heroic/legendaryConfig/legendary", "Epic Games"),
                ("legendary", "Epic Games"),
                ("heroic/gog_store", "GOG"),
                ("heroic/nile_config", "Amazon Games"),
                ("heroic/sideload_store", "Heroic")):
            path = config / sub / "installed.json"
            if not path.is_file():
                continue
            try:
                entries = json.loads(read(path))
                if isinstance(entries, dict):
                    entries = entries.get("installed", entries.get("games", entries))
                if isinstance(entries, dict):
                    entries = entries.values()
                for row in entries:
                    if not isinstance(row, dict) or row.get("is_dlc") or row.get("isDlc"):
                        continue
                    info = row.get("install") if isinstance(row.get("install"), dict) else row
                    yield source, row.get("title") or row.get("name"), info.get("install_path") or info.get("path")
            except (OSError, ValueError, RecursionError, TypeError):
                warnings.add(str(path))

    for sub in (".local/share/lutris", ".var/app/net.lutris.Lutris/data/lutris"):
        path = home / sub / "pga.db"
        if not path.is_file():
            continue
        try:
            import sqlite3
        except ImportError:
            warnings.add("Lutris · sqlite3")
            continue
        try:
            # Use an immutable snapshot, without creating WAL or journal files.
            with closing(sqlite3.connect(path.as_uri()+"?mode=ro&immutable=1", uri=True)) as db:
                db.execute("PRAGMA trusted_schema = OFF")
                for name, folder in db.execute("SELECT name, directory FROM games WHERE installed = 1"):
                    yield "Lutris", name, folder
        except (sqlite3.Error, OSError, ValueError):
            warnings.add(str(path))


def mark_removable(game, home, key):
    """Bind the confirmation to one installation, never a caller-provided path."""
    source = game["source"]
    app_id = game["appId"]
    path = Path(game["path"])
    if source == "Steam":
        if not re.fullmatch(r"[1-9][0-9]{0,9}", app_id) or int(app_id) > 4294967295:
            return
        method = "steam"
    elif source == "Flatpak":
        if not re.fullmatch(r"[A-Za-z_][A-Za-z0-9_-]*(?:\.[A-Za-z0-9_-]+){2,}", app_id):
            return
        method = "flatpak"
    elif source == "Игры Linux":
        # A .desktop file might point to a shared runtime, an interpreter or a URI.
        # Only the actual launcher in the user's applications directory is ours to remove.
        path = home / ".local/share/applications" / key[1]
        if path.is_symlink() or path.resolve() != path or not path.is_file() or path.suffix != ".desktop":
            return
        method = "desktop"
        game["shortcutPath"] = str(path)
    elif source in ("Devkit", "Lepton"):
        is_devkit = source == "Devkit"
        base = home / ("devkit-game" if is_devkit else "Applications/Android")
        # An application root can itself be a link. Do not follow it during removal.
        if base.resolve() != base or base / path.name != path or path.is_symlink() or path.is_mount():
            return
        if is_devkit:
            if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_-]{0,62}", path.name) or path.name != game["name"] or \
                    path.name.lower() in ("steam", "steamdeckard", "steamvr", "steamvrdeckard"):
                return
            method = "devkit"
        else:
            if not re.fullmatch(r"[A-Za-z0-9_][A-Za-z0-9_.-]{0,199}", path.name):
                return
            method = "lepton"
    else:
        return
    identity = [method, app_id, game["name"], game["path"]]
    if method == "desktop" or game["path"]:
        info = path.stat()
        identity.extend((info.st_dev, info.st_ino))
        if method == "desktop":
            identity.extend((str(path), info.st_mtime_ns))
    game["uninstall"] = method
    game["token"] = hashlib.sha256(json.dumps(identity).encode()).hexdigest()


def meta_grid(home, folder, ident):
    """Only return the public poster for this exact installed Devkit shortcut, never an arbitrary path."""
    if not re.fullmatch(r"Meta_[a-zA-Z0-9_]{0,32}_[1-9][0-9]{0,21}", folder) or \
            not re.fullmatch(r"[0-9]{10}",ident) or not 2**31 <= int(ident) < 2**32:
        return None
    for path in (home/".local/share/Steam/userdata").glob("*/config/shortcuts.vdf"):
        try:
            if path.resolve() != path or not any(isinstance(row,dict) and row.get("appid")==int(ident) and
                    (row.get("devkitgameid") or row.get("devkit_gameid")) == folder
                    for row in binary_vdf(read(path)).get("shortcuts",{}).values()):
                continue
            for ext,format_name,header in (("jpg","jpeg",b"\xff\xd8\xff"),("png","png",b"\x89PNG\r\n\x1a\n")):
                poster=path.parent/"grid"/(ident+"p."+ext)
                if poster.is_file() and poster.resolve()==poster:
                    image=read(poster,2<<20)
                    if image.startswith(header):
                        return "data:image/"+format_name+";base64,"+base64.b64encode(image).decode("ascii")
        except (OSError,ValueError,RuntimeError,AttributeError):
            continue
    return None


def scan(home, media, flatpaks=flatpak_apps):
    home = home.resolve()
    games = {}
    warnings = set()
    seen = set()
    roots = set()
    libraries = set()
    folders = {}
    packages = set()
    played = {}
    newest = int(time.time()) + 300

    def remember_played(ident, stamp):
        # Ignore absent, invalid and future dates. Never use install/update time.
        if ident and re.fullmatch(r"[0-9]{1,10}", str(stamp)):
            when = int(stamp)
            if 0 < when <= newest:
                played[ident] = max(played.get(ident, 0), when)

    def files(folder, pattern):
        try:
            return sorted(folder.glob(pattern))
        except OSError:
            warnings.add(str(folder))
            return []

    def data(path, parser, limit=8 << 20):
        try:
            result = parser(read(path,limit))
            if isinstance(result, dict):
                return result
        except (OSError, ValueError, RecursionError, configparser.Error):
            pass
        warnings.add(str(path))
        return {}

    def add(key, name, source, folder=None, runtime="", app_id="", size=0):
        if key in games or not isinstance(name, str) or not name.strip():
            return
        path = os.path.realpath(folder) if folder else ""
        games[key] = dict(name=name.strip()[:512], source=source, path=path, appId=app_id,
                          runtime=runtime if isinstance(runtime, str) else "", size=size)
        if source == "Steam" and re.fullmatch(r"[1-9][0-9]{0,9}", app_id) and int(app_id) < 2**31:
            games[key]["launchId"] = app_id
        if path and source in ("Devkit", "Lepton"):
            folders[path] = key

    def shortcut(key, value):
        # Steam stores a uint32 shortcut AppID. Android metadata can also
        # contain the corresponding uint64 GameID. Keep store IDs separate.
        if key not in games or not re.fullmatch(r"-?[0-9]{1,20}", str(value)):
            return
        ident = int(value)
        if -2**31 <= ident < 0:
            ident &= 0xffffffff
        if ident > 0xffffffff and ident & 0xffffffff == 0x02000000:
            ident >>= 32
        if 2**31 <= ident < 2**32:
            games[key].setdefault("launchId", str(ident))

    def library(path):
        for suffix in ("steamapps", "SteamApps"):
            folder = path / suffix
            if folder.is_dir():
                libraries.add(Path(os.path.realpath(folder)))

    for name in (".local/share/Steam", ".steam/root", ".steam/steam", ".steam/debian-installation",
                 ".var/app/com.valvesoftware.Steam/data/Steam", "Steam"):
        path = home / name
        if path.is_dir():
            roots.add(Path(os.path.realpath(path)))
    for root in sorted(roots):
        library(root)
        for sub in ("steamapps", "SteamApps", "config"):
            path = root / sub / "libraryfolders.vdf"
            if not path.is_file():
                continue
            doc = data(path, text_vdf).get("libraryfolders")
            if not isinstance(doc, dict):
                continue
            for index, value in doc.items():
                entry = value.get("path") if isinstance(value, dict) else value
                if index.isdecimal() and isinstance(entry, str) and Path(entry).is_absolute():
                    library(Path(entry))
    # SteamOS has used both /run/media/<volume> and /run/media/<user>/<volume>.
    for volume in files(media, "*") + files(media, "*/*"):
        library(volume)
        library(volume / "SteamLibrary")
    library(home / "SteamLibrary")
    for folder in sorted(libraries):
        for manifest in files(folder, "appmanifest_*.acf"):
            app = data(manifest, text_vdf).get("appstate")
            if not isinstance(app, dict):
                continue
            appid = str(app.get("appid", manifest.stem[12:]))
            name = app.get("name") or "Steam "+appid
            directory = app.get("installdir")
            if not (appid.isdecimal() and isinstance(directory, str) and directory and
                    not Path(directory).is_absolute() and ".." not in Path(directory).parts and "\0" not in directory):
                continue
            try:
                flags = int(app.get("stateflags", "4"))
                size = int(app.get("sizeondisk", "0"))
            except (TypeError, ValueError):
                warnings.add(str(manifest))
                continue
            path = folder / "common" / directory
            if not flags & 4 or not path.is_dir():
                continue
            source = "Steam"
            if isinstance(name, str) and re.match(
                    r"^(?:Steam Linux Runtime|Steamworks Common Redistributables|Proton(?: \d| -)|Lepton(?: \d+)?$)", name, re.I):
                source = "Среды Steam"
            if appid in ("250820", "1009850"):
                source = "Среды Steam"
            add(("steam", appid), name, source, path, app_id=appid, size=size)
            if source == "Steam":
                remember_played(appid, app.get("lastplayed"))

    devkit = home / "devkit-game"
    for folder in files(devkit, "*"):
        if not folder.is_dir() or folder.name.startswith("."):
            continue
        settings = devkit / (folder.name+"-settings.json")
        argv = devkit / (folder.name+"-argv.json")
        if not settings.is_file() and not argv.is_file():
            continue
        options = data(settings, json.loads) if settings.is_file() else {}
        add(("devkit", folder.name), folder.name, "Devkit", folder, options.get("compat_tool", ""))
        launcher = options.get("compat_tool","")=="" and (folder/"launch.sh").is_file()
        if (options.get("compat_tool")=="lepton" or launcher) and ("devkit",folder.name) in games:
            if not launcher:
                games["devkit",folder.name]["flat"]=any(folder.glob("**/lepton-show-flatscreen"))
            receipt=folder/"fcc-quest.json"
            if receipt.is_file() and not receipt.is_symlink():
                details=data(receipt,json.loads,262144)
                ident=str(details.get("appId",""))
                if re.fullmatch(r"[1-9][0-9]{0,21}",ident) and re.fullmatch(r"Meta_[a-zA-Z0-9_]{0,32}_"+ident,folder.name):
                    game = games["devkit",folder.name]
                    title = details.get("title")
                    if not isinstance(title, str) or not title.strip():
                        title = folder.name[5:-(len(ident)+1)].replace("_", " ").strip() or "Meta Quest"
                    fp = details.get("framePort")
                    if not isinstance(fp,dict):
                        fp = {}
                    if launcher:
                        if not fp:
                            continue
                        game.update(runtime="lepton",flat=(folder/"lepton-app/lepton-show-flatscreen").is_file())
                    game.update(metaId=ident, metaFolder=folder.name, metaTitle=title.strip()[:512],
                                metaPackage=str(details.get("package","")), metaBuild=str(details.get("build","")),
                                metaPatched=bool(details.get("patched")), metaProfile=str(fp.get("profile","")),
                                metaRevision=str(fp.get("revision","")), metaFramePort=str(fp.get("version","")),
                                metaApk=str(fp.get("apk","")),
                                metaAlternate=bool(fp.get("alternate")),
                                metaAssets=bool(details.get("assets")),
                                metaLegacy=bool(details.get("assets")) and (folder/"assets").is_dir(),
                                metaNeedsShortcut=True)
        for meta in files(devkit, folder.name+"-*.json"):
            if meta not in (settings,argv) and meta.is_file() and not meta.is_symlink():
                info=data(meta,json.loads)
                if isinstance(info,dict) and info.get("shortcut"):
                    shortcut(("devkit", folder.name),info["shortcut"])
                    break

    for folder in files(home / "Applications/Android", "*"):
        if not folder.is_dir() or not files(folder, "*.apk"):
            continue
        meta = folder / "meta.json"
        if not meta.is_file() and not (folder / "launch.sh").is_file() and not (folder / "instance.id").is_file():
            continue
        info = data(meta, json.loads) if meta.is_file() else {}
        add(("android", folder.name), info.get("label") or info.get("name") or folder.name, "Lepton", folder, "lepton")
        shortcut(("android", folder.name), info.get("shortcut") or info.get("game_id"))
        if ("android",folder.name) in games:
            games["android",folder.name]["flat"]=(folder/"lepton-show-flatscreen").is_file() or bool(info.get("flatscreen"))

    def desktop(data):
        parser = configparser.ConfigParser(interpolation=None, strict=False)
        parser.read_string(data.decode("utf-8-sig", "replace"))
        return dict(parser["Desktop Entry"]) if parser.has_section("Desktop Entry") else {}

    try:
        for app_id, name in flatpaks():
            add(("flatpak", app_id), name, "Flatpak", app_id=app_id)
            packages.add(app_id)
            if ("flatpak",app_id) not in games or not re.fullmatch(r"[a-zA-Z0-9._-]+",app_id):
                continue
            for root in (home/".local/share/flatpak",Path("/var/lib/flatpak")):
                path=root/"exports/share/applications"/(app_id+".desktop")
                if path.is_file():
                    categories=data(path,desktop,256<<10).get("categories","")
                    if categories:
                        games["flatpak",app_id]["software"]="Game" not in categories.split(";")
                        break
    except (OSError, subprocess.SubprocessError):
        warnings.add("Flatpak")

    def target(value):
        if not isinstance(value, str):
            return None
        value = value.strip().strip('"')
        if value.startswith("~/"):
            value = str(home / value[2:])
        if not value or "\0" in value or not Path(value).is_absolute():
            return None
        return Path(value)

    external = set()
    for source, name, location in other_stores(home, warnings):
        folder = target(location)
        if not folder or not folder.is_dir() or not isinstance(name, str) or not name.strip():
            continue
        add(("external", os.path.realpath(folder), name.casefold()), name, source, folder)
        external.add(name.casefold())
        seen.add(name.casefold())

    for root in sorted(roots):
        for path in files(root / "userdata", "*/config/shortcuts.vdf"):
            shortcuts = data(path, binary_vdf).get("shortcuts")
            if not isinstance(shortcuts, dict):
                continue
            for entry in shortcuts.values():
                if not isinstance(entry, dict):
                    continue
                name = entry.get("appname")
                if not isinstance(name, str) or not name.strip():
                    continue
                ident = entry.get("appid")
                if type(ident) is int and 2**31 <= ident < 2**32:
                    remember_played(str(ident), entry.get("lastplaytime"))
                dev_id = entry.get("devkitgameid") or entry.get("devkit_gameid")
                if isinstance(dev_id, str) and ("devkit", dev_id) in games:
                    shortcut(("devkit", dev_id), ident)
                    game = games["devkit",dev_id]
                    if "metaId" in game and name not in (dev_id, "Devkit Game: "+dev_id):
                        game["metaTitle"] = name.strip()[:512]
                        if type(ident) is int and all(any((path.parent/"grid").glob(str(ident)+suffix+".*"))
                                                      for suffix in ("p", "")):
                            game["metaNeedsShortcut"] = False
                    continue
                exe = target(entry.get("exe"))
                start = target(entry.get("startdir"))
                opts = str(entry.get("launchoptions", ""))
                package = next((p.strip('"') for p in opts.split() if p.strip('"') in packages), None)
                if package:
                    shortcut(("flatpak", package), ident)
                    continue
                folder = exe.parent if exe and exe.is_file() else start if start and start.is_dir() else None
                if name.casefold() in external and folder:
                    key = ("external", os.path.realpath(folder), name.casefold())
                    if key in games:
                        shortcut(key, ident)
                        continue
                if folder and os.path.realpath(folder) in folders:
                    key = folders[os.path.realpath(folder)]
                    shortcut(key, ident)
                    if key[0] == "android":
                        games[key]["name"] = name[:512]
                    continue
                if exe and not exe.is_file() and not re.search(r'"\s+', str(entry.get("exe"))):
                    continue
                if exe and str(exe.parent) in ("/bin", "/usr/bin", "/usr/local/bin"):
                    folder = start if start and start.is_dir() else None
                # A shortcut is only a reference. Its target may be a wrapper or URI.
                runtime = "lepton" if str(exe).lower().endswith(".apk") or ".apk" in opts.lower() else ""
                key = ("shortcut", name, str(entry.get("exe")), opts)
                add(key, name, "Ярлыки Steam", folder, runtime)
                shortcut(key, ident)
                seen.add(name.casefold())

    for path in files(home / ".local/share/applications", "*.desktop"):
        app = data(path, desktop)
        name = app.get("name[ru]") or app.get("name")
        if not name or name.casefold() in seen or app.get("hidden", "").lower() == "true":
            continue
        if "Game" not in app.get("categories", "").split(";") or app.get("type") != "Application":
            continue
        if app.get("x-flatpak") in packages or "steam://" in app.get("exec", ""):
            continue
        folder = target(app.get("path"))
        add(("desktop", path.name), name, "Игры Linux", folder if folder and folder.is_dir() else None)

    for key, game in games.items():
        try:
            if key[0] in ("android", "devkit") and Path(game["path"]).name != key[1]:
                continue
            mark_removable(game, home, key)
            if not game.get("launchId"):
                method = game.get("uninstall")
                if method == "desktop":
                    game["launchId"] = "desktop:" + hashlib.sha256(key[1].encode()).hexdigest()
                elif method == "flatpak":
                    game["launchId"] = "flatpak:" + game["appId"]
                elif method == "devkit":
                    game["launchId"] = "devkit:" + key[1]
        except (OSError, RuntimeError):
            warnings.add(game["name"])
        # Removal tokens, Devkit IDs and paths must stay independent of the display name.
        if "metaTitle" in game:
            game["name"] = game.pop("metaTitle")
        if game.get("launchId") in played:
            game["lastPlayed"] = played[game["launchId"]]
    return dict(games=list(games.values()), warnings=sorted(warnings))


if __name__ == "__main__":
    if len(sys.argv)>1:
        options=json.loads(base64.b64decode(sys.argv[1]))
        print(json.dumps(meta_grid(Path.home(),options["folder"],options["launchId"])))
    else:
        print(json.dumps(scan(Path.home(), Path("/run/media")), ensure_ascii=True))
