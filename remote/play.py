"""Launch registered games; never interpolate paths or launcher entries in a shell."""
import base64
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import types
from urllib.parse import quote_plus


def command(*args):
    p = subprocess.run(args, stdin=subprocess.DEVNULL, capture_output=True, timeout=15,
                       encoding="utf-8", errors="replace")
    if p.returncode:
        raise RuntimeError(p.stderr.strip()[:300] or "Приложение не ответило.")
    return p.stdout


def active():
    games = []
    if shutil.which("flatpak"):
        try:
            for package in set(command("flatpak", "ps", "--columns=application").splitlines()):
                if re.fullmatch(r"[a-zA-Z_][\w-]*(?:\.[\w-]+){2,}", package, re.ASCII):
                    games.append(dict(appId="flatpak:"+package, name=package, source="Flatpak", runtime=""))
        except (OSError, RuntimeError, subprocess.TimeoutExpired):
            pass
    try:
        units = command("systemctl", "--user", "--no-legend", "--no-pager", "--plain", "--full",
                        "list-units", "--state=running", "fcc-game-*.service")
        for line in units.splitlines():
            fields = line.strip().split(None, 4)
            match = re.fullmatch(r"fcc-game-([a-f0-9]{64})\.service", fields[0]) if len(fields)==5 else None
            if match:
                games.append(dict(appId="desktop:"+match[1], name=fields[4], source="Игры Linux", runtime=""))
    except (OSError, RuntimeError, subprocess.TimeoutExpired):
        pass
    return games


def run_game(op, ident, name="", helper=b""):
    kind, _, key = ident.partition(":")
    if op not in ("launch", "quit"):
        raise ValueError("Неизвестная операция.")
    if kind == "flatpak" and re.fullmatch(r"[a-zA-Z_][\w-]*(?:\.[\w-]+){2,}", key, re.ASCII):
        if op == "quit":
            command("flatpak", "kill", key)
        else:
            command("systemd-run", "--user", "--collect", "--", "flatpak", "run", key)
    elif kind == "desktop" and re.fullmatch(r"[a-f0-9]{64}", key):
        unit = "fcc-game-" + key + ".service"
        if op == "quit":
            command("systemctl", "--user", "stop", unit)
        else:
            folder = Path.home() / ".local/share/applications"
            entry = next((p for p in folder.glob("*.desktop") if hashlib.sha256(p.name.encode()).hexdigest() == key), None)
            if not entry or not entry.is_file() or entry.resolve() != entry:
                raise ValueError("Игровой ярлык изменился. Обновите список игр.")
            command("systemd-run", "--user", "--collect", "--unit="+unit, "--description="+name,
                    "--property=ExitType=cgroup", "--", "gio", "launch", str(entry))
    elif kind == "devkit" and op == "launch" and re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_-]{0,62}", key):
        if not (Path.home()/".steam/steam.pipe").is_fifo():
            raise RuntimeError("Запустите Steam на гарнитуре.")
        module = types.ModuleType("devkit_utils")
        exec(compile(helper, "devkit_utils", "exec"), module.__dict__)
        module.validate_steam_client()
        with tempfile.TemporaryDirectory(prefix="frame-launch-") as tmp:
            response = str(Path(tmp)/"reply")
            module.execute_steam_client_command("run-game?response="+quote_plus(response)+"&gameid="+quote_plus(key))
            with module.wait_on_file_response(response):
                pass
    else:
        raise ValueError("Нет подходящего способа запуска.")
    return {"ok": True}


if __name__ == "__main__":
    try:
        if not sys.argv[1:]:
            result = active()
        else:
            raw, helper = map(base64.b64decode, sys.argv[1:])
            result = run_game(**json.loads(raw), helper=helper)
    except Exception as exc:
        result = {"error": str(exc)[:360]}
    print(json.dumps(result))
