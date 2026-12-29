"""Run Valve's MIT-licensed shortcut helper from memory, without installing it."""
import base64
import json
import os
from pathlib import Path
import re
import shutil
import stat
import sys
import types


def run(request, helper, shortcut):
    name = request["name"]
    runtime = request["runtime"]
    if not re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9_-]{0,62}", name) or name.lower() in (
            "steam", "steamdeckard", "steamvr", "steamvrdeckard"):
        raise ValueError("Недопустимое имя для SteamOS Devkit.")
    if runtime not in ("lepton", "frameport", "proton-stable", "proton-experimental", "SteamLinuxRuntime_4-arm64"):
        raise ValueError("Неизвестная среда запуска.")
    entry = request["entry"]
    if not entry or any(s in ("", ".", "..") or s.startswith("-") for s in entry.split("/")) or \
            any(c in entry for c in '"$' + "'\n\r\t" + r"\`;&|<>%"):
        raise ValueError("Переименуйте файл или папки без специальных символов команды запуска.")
    module = types.ModuleType("devkit_utils")
    sys.modules[module.__name__] = module
    exec(compile(helper, "devkit_utils", "exec"), module.__dict__)
    try:
        module.validate_steam_client()
    except module.SteamClientNotRunningException:
        raise RuntimeError("Откройте Steam на гарнитуре и войдите в библиотеку.") from None
    steam = Path.home() / ".steam"
    pipe = steam / "steam.pipe"
    if not pipe.exists() or not stat.S_ISFIFO(pipe.stat().st_mode) or not (steam / "steam.token").is_file():
        raise RuntimeError("Steam на гарнитуре ещё не готов принять команду Devkit.")
    base = Path.home() / "devkit-game"
    if base.is_symlink():
        raise ValueError("Папка devkit-game является ссылкой.")
    base.mkdir(exist_ok=True)
    target = base / name
    # The official helper writes sidecars adjacent to the title. Never
    # overwrite existing ones, including broken links.
    migrate = runtime == "frameport" and request["op"] == "register" and request.get("migrate")
    if runtime == "frameport" and (entry != "launch.sh" or not re.fullmatch(r"Meta_[a-zA-Z0-9_]{0,32}_[1-9][0-9]{0,21}", name)):
        raise ValueError("Неверная установка FramePort.")
    if migrate:
        if (json.loads((base/(name+"-settings.json")).read_text()).get("compat_tool") != "lepton" or
                json.loads((base/(name+"-argv.json")).read_text()) != ["base.apk"]):
            raise ValueError("Изменены параметры ярлыка Steam.")
    for suffix in ("-argv.json", "-settings.json", "-env.json"):
        sidecar = base / (name + suffix)
        if os.path.lexists(sidecar) and (not migrate or sidecar.is_symlink() or not sidecar.is_file()):
            raise FileExistsError("Название уже занято в Steam. Выберите другое.")
    if request["op"] == "check":
        if os.path.lexists(target):
            raise FileExistsError("Папка игры уже существует. Выберите другое имя.")
        if request["size"] > shutil.disk_usage(base).free:
            raise OSError("Недостаточно места в домашней папке гарнитуры.")
        print(json.dumps({"root": str(base)}))
        return
    if request["op"] != "register":
        raise ValueError("Неизвестная операция.")
    program = target / entry
    if not program.is_file() or program.resolve() != base.resolve() / name / entry:
        raise ValueError("Не найден загруженный файл запуска или путь содержит ссылку.")
    if runtime == "SteamLinuxRuntime_4-arm64":
        program.chmod(program.stat().st_mode | stat.S_IXUSR)
        companion = request.get("helper")
        if companion:
            if not re.fullmatch(r"[a-zA-Z0-9_][a-zA-Z0-9_.-]*", companion):
                raise ValueError("Недопустимое имя вспомогательного файла.")
            extra = target / companion
            if not extra.is_file() or extra.resolve() != base.resolve() / name / companion:
                raise ValueError("Вспомогательный файл не найден или содержит ссылку.")
            extra.chmod(extra.stat().st_mode | stat.S_IXUSR)
    if runtime == "lepton" and request.get("flat"):
        marker = program.parent / "lepton-show-flatscreen"
        if not marker.exists():
            marker.touch(exist_ok=False)
    if runtime == "frameport":
        receipt = json.loads((target/"fcc-quest.json").read_text())
        if not receipt.get("framePort") or not os.access(program, os.X_OK):
            raise ValueError("Настройка игры FramePort не завершена.")
    settings = {"compat_tool": "" if runtime == "frameport" else runtime, "steam_play": "0"}
    if runtime.startswith("proton-"):
        settings.update(steam_play="1", steam_play_debug="0", steam_play_debug_version="2019")
    command = '"' + entry + '"' if any(c in entry for c in " ()[]#") else entry
    params = dict(gameid=name, directory=str(target), argv=[command], env={}, settings=settings,
                  clear_settings=True, force_appid="", lepton_args="")
    sys.argv = ["steam-client-create-shortcut", "--parms", json.dumps(params)]
    exec(compile(shortcut, sys.argv[0], "exec"), {"__name__": "__main__"})


if __name__ == "__main__":
    try:
        raw, helper, shortcut = map(base64.b64decode, sys.argv[1:])
        run(json.loads(raw), helper, shortcut)
    except Exception as exc:
        print(json.dumps({"error": str(exc)}))
