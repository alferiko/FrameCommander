"""Uninstall one title previously shown by library.py. No caller-supplied paths."""
import base64
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
import tempfile
import types
from urllib.parse import quote_plus


def run(args, timeout=20):
    result = subprocess.run(args, stdin=subprocess.DEVNULL, capture_output=True,
                            timeout=timeout, encoding="utf-8", errors="replace")
    if result.returncode:
        raise RuntimeError(result.stderr.strip()[:500] or "Программа удаления вернула ошибку.")
    return result.stdout


def remove_shortcut(home, name, helper):
    # The Devkit protocol supports removing a single game ID. Never sweep other shortcuts.
    steam = home / ".steam"
    pipe = steam / "steam.pipe"
    if not pipe.exists() or not stat.S_ISFIFO(pipe.stat().st_mode) or not (steam / "steam.token").is_file():
        raise RuntimeError("Запустите Steam на гарнитуре и повторите удаление.")
    module = types.ModuleType("devkit_utils")
    exec(compile(helper, "devkit_utils", "exec"), module.__dict__)
    module.validate_steam_client()

    def request(command, suffix=""):
        with tempfile.TemporaryDirectory(prefix="frame-game-") as tmp:
            response = str(Path(tmp) / "reply")
            module.execute_steam_client_command(command + "?response=" + quote_plus(response) + suffix)
            with module.wait_on_file_response(response) as result:
                return result

    registered = json.loads(request("list-shortcuts"))
    if registered.get("version") != 2 or not isinstance(registered.get("gameids"), list):
        raise RuntimeError("Steam не подтвердил список ярлыков Devkit.")
    if name in registered["gameids"]:
        request("delete-shortcut", "&gameid=" + quote_plus(name))


def check_folder(path):
    if not path.is_dir() or path.is_symlink() or path.resolve() != path or path.is_mount():
        raise ValueError("Папка игры изменилась или содержит ссылку в пути.")
    if sys.platform.startswith("linux"):
        if not shutil.rmtree.avoids_symlink_attacks:
            raise RuntimeError("В этой версии Python нет безопасного удаления папок.")
        # rmtree unlinks symlinks, but it would descend into nested mounts and bind mounts.
        for line in Path("/proc/self/mountinfo").read_text(errors="replace").splitlines():
            target = Path(re.sub(r"\\([0-7]{3})", lambda m: chr(int(m[1], 8)), line.split()[4]))
            if path == target or path in target.parents:
                raise ValueError("В папке игры есть смонтированный диск. Удаление отменено.")


def uninstall(token, home, media, catalog, helper):
    if not re.fullmatch(r"[a-f0-9]{64}", token):
        raise ValueError("Недопустимый идентификатор игры.")
    home = home.resolve()
    matches = [game for game in catalog.scan(home, media)["games"] if game.get("token") == token]
    if len(matches) != 1:
        raise ValueError("Игра или её папка изменилась. Обновите список игр.")
    game = matches[0]
    method = game["uninstall"]
    appid = game["appId"]
    if method == "steam":
        run(["steam", "steam://uninstall/" + appid])
        return {"requested": True}
    if method == "desktop":
        shortcut = Path(game["shortcutPath"])
        if shortcut.parent != home / ".local/share/applications" or shortcut.suffix != ".desktop" or \
                shortcut.resolve() != shortcut or shortcut.is_symlink() or not shortcut.is_file():
            raise ValueError("Ярлык изменился. Обновите список игр.")
        shortcut.unlink()
        return {"removed": True}
    if method == "flatpak":
        tool = "/usr/bin/flatpak"
        refs = run([tool, "list", "--app", "--columns=ref"]).splitlines()
        installed = [ref.strip() for ref in refs if re.fullmatch(
            r"(?:app/)?" + re.escape(appid) + r"/[a-zA-Z0-9_]+/[a-zA-Z0-9._-]+", ref.strip())]
        if len(installed) != 1:
            raise ValueError("Уточните версию и место установки в Discover на гарнитуре.")
        ref = "app/" + installed[0].removeprefix("app/")
        run([tool, "uninstall", "--noninteractive", "-y", ref], timeout=70)
        return {"removed": True}
    if method not in ("devkit", "lepton"):
        raise ValueError("Удалите игру в её лаунчере.")
    path = Path(game["path"])
    base = home / ("devkit-game" if method == "devkit" else "Applications/Android")
    if path.parent != base or path.name in ("", ".", ".."):
        raise ValueError("Неверная папка игры.")
    check_folder(path)
    original = path.stat()
    sidecars = []
    if method == "devkit":
        for suffix in ("-argv.json", "-settings.json", "-env.json"):
            file = base / (path.name + suffix)
            if os.path.lexists(file):
                if file.is_symlink() or not file.is_file():
                    raise ValueError("Настройки игры являются ссылкой или папкой.")
                sidecars.append(file)
        if not sidecars:
            raise ValueError("Не найдены настройки Devkit.")
        remove_shortcut(home, path.name, helper)
        pkg = game.get("metaPackage","")
        if game.get("metaProfile") and re.fullmatch(r"[a-zA-Z0-9_]+(?:\.[a-zA-Z0-9_]+)+", pkg):
            anchor = home/"Applications/quest-frame"/pkg
            if anchor.parent.resolve() == anchor.parent and anchor.is_symlink() and anchor.resolve() == path:
                anchor.unlink()
    elif not any(f.is_file() and not f.is_symlink() for f in path.glob("*.apk")):
        raise ValueError("В папке игры не найден APK.")
    check_folder(path)
    if not os.path.samestat(original, path.stat()):
        raise ValueError("Папка игры была заменена. Обновите список.")
    shutil.rmtree(path)
    for file in sidecars:
        file.unlink(missing_ok=True)
    return {"removed": True}


if __name__ == "__main__":
    try:
        raw, scanner, helper = map(base64.b64decode, sys.argv[1:])
        catalog = types.ModuleType("library")
        exec(compile(scanner, "library", "exec"), catalog.__dict__)
        print(json.dumps(uninstall(raw.decode("ascii"), Path.home(), Path("/run/media"), catalog, helper)))
    except subprocess.TimeoutExpired:
        print(json.dumps({"error": "Ответ не получен. Проверьте гарнитуру и обновите список игр."}))
    except Exception as exc:
        print(json.dumps({"error": str(exc)[:600] or "Ошибка при удалении игры."}))
