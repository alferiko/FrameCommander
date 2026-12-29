"""Install and remove packages with recipes from Frame Commander's bundled catalog."""
import base64
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import shlex
import shutil
import signal
import stat
import subprocess
import sys
import tarfile
import tempfile
import time
from contextlib import contextmanager
import types
import uuid
from datetime import datetime
from urllib.parse import quote
import zipfile

# The SSH launcher embeds the inventory code in the same interpreter.
if __name__ != "__main__":
    from community_inventory import inventory, scan_module, flatpak_inventory, installation_layout


def relative(name):
    name = name.removeprefix("./").removesuffix("/")
    if not name or "\\" in name or ":" in name or any(ord(c) < 32 for c in name) or any(
            x in ("", ".", "..") for x in name.split("/")):
        raise ValueError("Недопустимый путь в пакете.")
    return Path(name)


def within(home, name):
    path = home / relative(name)
    if path.resolve() != path:
        raise ValueError("Путь установки содержит ссылку. Проверьте папку в гарнитуре.")
    return path


def verify(stream, recipe):
    if os.fstat(stream.fileno()).st_size != recipe["bytes"]:
        raise ValueError("Не совпадает размер файла на гарнитуре.")
    digest = hashlib.sha256()
    for chunk in iter(lambda: stream.read(1024 * 1024), b""):
        digest.update(chunk)
    if digest.hexdigest() != recipe["sha256"]:
        raise ValueError("Не совпадает SHA-256 на гарнитуре.")
    stream.seek(0)


def members(stream, filename):
    # Yield open files one at a time. Never use extractall or preserve special permissions.
    if filename.endswith(".zip"):
        with zipfile.ZipFile(stream) as archive:
            for info in archive.infolist():
                mode = info.external_attr >> 16
                if info.is_dir():
                    if info.filename != "./":
                        relative(info.filename)
                    continue
                if stat.S_IFMT(mode) not in (0, stat.S_IFREG):
                    raise ValueError("Ссылка или устройство в ZIP.")
                with archive.open(info) as data:
                    yield info.filename, info.file_size, mode, data, None
    elif filename.endswith((".tar.gz", ".tar.xz", ".tar.bz2")):
        with tarfile.open(fileobj=stream, mode="r|*") as archive:
            for info in archive:
                if info.isdir():
                    if info.name not in (".", "./"):
                        relative(info.name)
                elif info.issym():
                    yield info.name, 0, 0, None, info.linkname
                elif info.isfile() and not info.issparse():
                    with archive.extractfile(info) as data:
                        yield info.name, info.size, info.mode, data, None
                else:
                    raise ValueError("Недопустимый тип объекта в TAR.")
    else:
        yield filename, os.fstat(stream.fileno()).st_size, 0o644, stream, None


def unpack(stream, recipe, directory):
    links = []
    limit = min(3 << 30, shutil.disk_usage(directory).free - (256 << 20))
    for count, (name, size, mode, data, link) in enumerate(members(stream, recipe["file"]), 1):
        limit -= size
        if limit < 0 or count > 30000 or size < 0:
            raise ValueError("Слишком большой архив или мало места в гарнитуре.")
        dst = directory / relative(name)
        dst.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
        if link is not None:
            # Shared libraries in ARM64 bundles use same-directory SONAME aliases.
            if not re.fullmatch(r"lib[A-Za-z0-9._+-]+\.so(?:\.[A-Za-z0-9._+-]+)?", link):
                raise ValueError("Недопустимая ссылка в пакете.")
            links.append((dst, link))
            continue
        with dst.open("xb") as output:
            shutil.copyfileobj(data, output, 256 * 1024)
            if output.tell() != size:
                raise ValueError("Архив повреждён.")
        dst.chmod(0o755 if mode & 0o111 else 0o644)
    for path, target in links:
        path.symlink_to(target)
    for path, _ in links:
        if not path.resolve(strict=True).is_file():
            raise ValueError("Файл библиотеки не найден.")
    root = directory
    children = list(root.iterdir())
    if len(children) == 1 and children[0].is_dir():
        root = children[0]
    entry = within(root, recipe["entry"])
    if not entry.is_file():
        raise ValueError("В архиве отсутствует ожидаемый файл установки.")
    return root


def environment():
    env = os.environ.copy()
    runtime = "/run/user/" + str(os.getuid())
    env.update(XDG_RUNTIME_DIR=runtime, DBUS_SESSION_BUS_ADDRESS="unix:path=" + runtime + "/bus")
    return env


def run(argv, cwd, extra=None):
    # No PTY, password or user input. Do not let a setup prompt block the SSH session.
    with tempfile.TemporaryFile() as output:
        proc = subprocess.Popen(argv, cwd=cwd, stdin=subprocess.DEVNULL, stdout=output,
                                stderr=subprocess.STDOUT, env=environment() | (extra or {}), start_new_session=True)
        try:
            code = proc.wait(timeout=600)
        except subprocess.TimeoutExpired:
            os.killpg(proc.pid, signal.SIGTERM)
            try:
                proc.wait(timeout=5)
            except subprocess.TimeoutExpired:
                os.killpg(proc.pid, signal.SIGKILL)
                proc.wait()
            raise ValueError("Установщик не завершился за 10 минут. Проверьте его состояние в гарнитуре.")
        if code:
            output.seek(max(0, output.seek(0, 2) - 1000))
            detail = " ".join(output.read(1000).decode("utf-8", "replace").split())
            if "Full Keyboard is running" in detail:
                raise ValueError("Закройте Full Keyboard через меню самой клавиатуры и повторите установку.")
            raise ValueError(f"Установщик вернул код {code}. " + detail[-360:])


def put_text(path, text, executable=False):
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("x", encoding="utf-8") as output:
        output.write(text)
    if executable:
        path.chmod(0o755)


def launcher(path, title, command, folder, terminal):
    def quote(arg):
        if re.search(r'[\x00-\x1f"\\$' + chr(96) + ']', arg):
            raise ValueError("Недопустимые символы в пути запуска.")
        return '"' + arg.replace("%", "%%") + '"'
    put_text(path, "[Desktop Entry]\nType=Application\nName=" + " ".join(title.splitlines()) +
             "\nExec=" + " ".join(map(quote, command)) + "\nPath=" + str(folder) +
             "\nTerminal=" + ("true" if terminal else "false") +
             "\nIcon=application-x-executable\nCategories=Utility;\n", True)


def preflight(home, pkg, replacing=False):
    if os.getuid() == 0 or platform.machine() not in ("aarch64", "arm64"):
        raise ValueError("Нужна учётная запись обычного пользователя Steam Frame (ARM64).")
    os_release = platform.freedesktop_os_release()
    if os_release.get("ID") != "steamos" or os_release.get("VARIANT_ID", "vr") != "vr":
        raise ValueError("Для установки требуется SteamOS на гарнитуре.")
    if not re.fullmatch(r"[A-Za-z0-9_-]+", pkg["folder"]):
        raise ValueError("Недопустимое имя модуля.")
    kind = pkg["kind"]
    if (kind in ("flatpak", "wizard-flatpak") or pkg["folder"] == "FramecastGo") and not shutil.which("flatpak"):
        raise ValueError("Не найден Flatpak.")
    if kind == "plugin" and not within(home, "framey/framey.py").is_file():
        raise ValueError("Сначала установите Framey. Для плагинов нужен ~/framey/framey.py.")
    if pkg.get("build"):
        for tool in ("cmake", "ninja", "c++"):
            if not shutil.which(tool):
                raise ValueError("Для сборки на гарнитуре требуется " + tool + ".")
    if pkg["folder"] == "ThreeT" and os.path.lexists(home / "t3xr"):
        raise ValueError("Найдена другая установка. Нажмите «Проверить гарнитуру».")
    if pkg["folder"] == "Frametanium" and any((home / path).exists() for path in
            ("devkit-game/Port_Manager", ".config/systemd/user/frame-port-manager.service")):
        raise ValueError("Обнаружен Port Manager. Используйте инструкцию по переходу на новую версию.")
    if kind == "videoframevr" and replacing:
        return  # Recreating a shortcut needs no download or staging space.
    if not replacing:
        layout = installation_layout(home, pkg)
        if layout.get("legacy") or layout.get("multiple") or layout.get("alternate"):
            raise ValueError("Найдена другая установка. Нажмите «Проверить гарнитуру».")
        available(home, pkg)
    if shutil.disk_usage(home).free < pkg["bytes"] * 2 + (256 << 20):
        raise ValueError("Недостаточно места в домашней папке гарнитуры.")


def move_new(root, dest):
    dest.parent.mkdir(parents=True, exist_ok=True)
    if os.path.lexists(dest):
        raise ValueError("Папка уже существует. Замена отменена.")
    root.rename(dest)
    return dest


def install_plugins(home, root):
    files = sorted(root.rglob("plugin.json")) if not (root / "plugin.json").exists() else [root / "plugin.json"]
    plans = {}
    for manifest in files:
        key = json.loads(manifest.read_text("utf-8"))["id"]
        if not re.fullmatch(r"[A-Za-z0-9_-]+", key) or key in plans:
            raise ValueError("Неверное имя плагина Framey.")
        dest = within(home, "framey/plugins/" + key)
        if dest.exists():
            raise ValueError("Плагин уже установлен: " + key)
        plans[key] = (manifest.parent, dest)
    if not plans:
        raise ValueError("В архиве нет плагинов Framey.")
    for src, dest in plans.values():
        move_new(src, dest)
    return "Плагины Framey: " + ", ".join(plans) + ". Обновите список в настройках Framey."

def install_framey(home):
    unit = within(home, ".config/systemd/user/framey.service")
    put_text(unit, """[Unit]
Description=Framey

[Service]
Environment=PYTHONDONTWRITEBYTECODE=1
ExecStart=/usr/bin/python3 %h/framey/framey.py
Restart=always
RestartSec=3
Nice=19
CPUSchedulingPolicy=idle
CPUWeight=1
MemoryHigh=40M
MemoryMax=60M

[Install]
WantedBy=default.target
""")
    run(["systemctl", "--user", "daemon-reload"], home)
    run(["systemctl", "--user", "enable", "--now", "framey.service"], home)


def install_equalizer(home, root):
    files = {"bin/frame-eq": ".local/bin/frame-eq",
             "pipewire/99-frame-speaker-eq.conf": ".config/pipewire/pipewire.conf.d/99-frame-speaker-eq.conf"}
    units = ["frame-eq-apply.service", "frame-eq-volume.service"]
    for name in units:
        files["systemd/" + name] = ".config/systemd/user/" + name
    links = [(within(home, dst), root / src) for src, dst in files.items()]
    if any(dst.exists() or not src.is_file() for dst, src in links):
        raise ValueError("Проверьте существующую конфигурацию Frame EQ.")
    for dst, src in links:
        dst.parent.mkdir(parents=True, exist_ok=True)
        dst.symlink_to(src)
    run(["systemctl", "--user", "daemon-reload"], home)
    run(["systemctl", "--user", "enable", *units], home)


def command(pkg, root, upload):
    entry = within(root, pkg["entry"])
    interpreter = pkg.get("interpreter")
    if interpreter not in (None, "bash", "sh", "python3"):
        raise ValueError("Недопустимый способ запуска.")
    if not interpreter:
        entry.chmod(0o755)
    tokens = {"@archive": str(upload), "@sha": pkg["sha256"], "@version": pkg["tag"].removeprefix("v")}
    return ([f"/usr/bin/{interpreter}"] if interpreter else []) + [
        str(entry), *(tokens.get(arg, arg) for arg in pkg.get("args") or [])]


def install_three_t(home, root, title, pkg):
    # Stage only the pinned package files. Never adopt or run a legacy t3xr
    # installation, read old credentials, or change another app's Steam shortcut.
    version = pkg["tag"].removeprefix("v")
    if not re.fullmatch(r"[0-9]+(?:\.[0-9]+){2}", version) or (root / "VERSION").read_text().strip() != version:
        raise ValueError("3T: неверная версия пакета.")
    if os.path.lexists(home / "t3xr"):
        raise ValueError("Найдена другая установка. Нажмите «Проверить гарнитуру».")
    app = within(home, "3t")
    app.mkdir(mode=0o700, exist_ok=True)
    for name in ("threet", "core/node", "core/run", "steam/tools/run.sh", "install.sh"):
        within(root, name).chmod(0o755)
    versions = within(app, "versions")
    versions.mkdir(mode=0o700)
    release = move_new(root, versions / version)
    (app / "current").symlink_to("versions/" + version)
    shutil.copytree(release / "steam", app / "steam")
    for name in ("steam/tools/run.sh", "install.sh"):
        with (release / name).open("rb") as src, (app / Path(name).name).open("xb") as dst:
            shutil.copyfileobj(src, dst)
        (app / Path(name).name).chmod(0o755)
    launcher(within(home, ".local/share/applications/3t.desktop"), title,
             [str(app / "run.sh"), "-f", "live"], app, False)


def install_framecast_go(home, root, title, pkg):
    # Recreate the release layout from the pinned GitHub source without npm,
    # network updates or the upstream installer's name-based Steam shortcut sweep.
    info = subprocess.run(["flatpak", "info", "org.chromium.Chromium"], stdin=subprocess.DEVNULL,
                          capture_output=True, text=True, timeout=15, env=environment() | {"LC_ALL": "C"})
    match = re.search(r"(?m)^\s*Version:\s*(\d+)", info.stdout)
    if info.returncode or not match or int(match[1]) < 157:
        raise ValueError("Framecast Go: Chromium 157+ (Discover)")
    stage = root / "player"
    stage.mkdir(mode=0o700)
    for name in ("framecast-go.sh", "while-in-vr.sh", "close.sh", "update.sh", "steam.py",
                 "openvr.py", "buttons.py", "safe-area.py", "allow-room.py",
                 "framecast-go.vrmanifest", "start.html", "vrpreferences.json"):
        shutil.copy2(root / "headset" / name, stage / name)
    shutil.copytree(root / "art/steam", stage / "steam")
    ext = stage / "extension"
    shutil.copytree(root / "extension", ext, ignore=shutil.ignore_patterns("speed", "speed.html", "speed.js"))
    shutil.copy2(ext / "shared/logo.svg", stage / "logo.svg")
    manifest = ext / "manifest.json"
    data = json.loads(manifest.read_text(encoding="utf-8"))
    worker = "background-" + pkg["source"][:10] + ".js"
    (ext / "background.js").rename(ext / worker)
    data["background"]["service_worker"] = worker
    data["version"] += "." + str(int(pkg["source"][:4], 16))
    manifest.write_text(json.dumps(data), encoding="utf-8")
    (stage / "framecast-go.sh").chmod(0o755)
    put_text(stage / "open", '#!/bin/bash\nexec "$HOME/framecast-go/framecast-go.sh"\n', True)
    app = move_new(stage, within(home, "framecast-go"))
    launcher(within(home, ".local/share/applications/framecast-go-open.desktop"), title,
             [str(app / "open")], app, False)


def deploy(pkg, title, root, home, upload):
    kind = pkg["kind"]
    if kind in ("wizard", "desktop") and pkg.get("file", "").endswith(".desktop"):
        # Keep the author's desktop entry intact. Its Exec may read its own embedded payload via %k.
        entry = within(root, pkg["entry"])
        entry.chmod(0o755)
        if kind == "wizard":
            start = within(home, pkg["keep"] + "/FrameCommander.desktop")
            move_new(entry, start)
            return "Откройте в гарнитуре " + str(start)
        move_new(entry, within(home, pkg["launcher"]))
        return "В меню приложений гарнитуры · " + title
    if kind == "plugin":
        return install_plugins(home, root)
    if kind in ("flatpak", "wizard-flatpak"):
        bundle = within(root, pkg["entry"])
        app = pkg["args"][0]
        flags = ["--or-update"] if pkg.get("upgrading") else []
        run(["flatpak", "install", "--user", "--noninteractive", "-y", *flags, "--bundle", str(bundle)], root)
        run(["flatpak", "info", "--user", app], root)
        return ("Откройте мастер в меню приложений гарнитуры. " if kind == "wizard-flatpak" else "Flatpak · ") + app
    if pkg["folder"] == "Fratio":
        # Match install-frame.sh. No running game may depend on the old theater settings.
        if subprocess.run(["pgrep", "-f", "[S]teamLaunch AppId="], stdout=subprocess.DEVNULL,
                          stderr=subprocess.DEVNULL, timeout=5).returncode != 1:
            raise ValueError("Закройте игры перед установкой Fratio.")
    if pkg.get("build") == "cmake":
        run(["cmake", "-S", ".", "-B", "build", "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release"], root)
        run(["cmake", "--build", "build", "-j2"], root)
    if pkg.get("keep"):
        root = move_new(root, within(home, pkg["keep"]))
    if kind == "framey":
        install_framey(home)
    elif kind == "equalizer":
        install_equalizer(home, root)
    elif kind == "recorder":
        for name in ("local.vrrecorder.App.desktop", "vr-record.desktop"):
            text = (root / name).read_text(encoding="utf-8").replace("/home/steamos/Desktop/Projects/vr-recorder", str(root))
            put_text(within(home, ".local/share/applications/" + name), text)
    elif kind == "bsmanager":
        app = within(home, ".local/opt/bs-manager")
        move_new(root / "app", app)
        wrapper = within(home, ".local/bin/bs-manager")
        wrapper.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(root / pkg["entry"], wrapper)
        launcher(within(home, ".local/share/applications/bs-manager.desktop"), title,
                 [str(wrapper)], app, False)
    elif kind == "wizard":
        # Only prepare a local launcher. Never run these installers over SSH.
        start = root / "FrameCommander.desktop"
        wrapper = root / "FrameCommander-start.sh"
        args = command(pkg, root, upload)
        put_text(wrapper, "#!/bin/bash\ncd -- " + shlex.quote(str(root)) + " || exit 1\n" +
                 shlex.join(args) + '\nrc=$?\nread -r -p "Нажмите Enter, чтобы закрыть окно."\nexit "$rc"\n')
        launcher(start, "Установить · " + title, ["/usr/bin/bash", wrapper.as_posix()], root, True)
        return "Откройте в гарнитуре " + str(start)
    elif kind in ("desktop", "terminal"):
        start = within(home, ".local/share/applications/fc-" + pkg["folder"] + ".desktop")
        if pkg.get("launcher"):
            exe = within(home, pkg["launcher"])
            if not exe.is_file():
                raise ValueError("Не найден файл запуска после сборки.")
            args = [exe.as_posix()]
        else:
            args = command(pkg, root, upload)
        launcher(start, title, args, root, kind == "terminal")
        return "В меню приложений гарнитуры · " + title
    elif kind == "script" and pkg["folder"] == "ThreeT":
        install_three_t(home, root, title, pkg)
    elif kind == "script" and pkg["folder"] == "FramecastGo":
        install_framecast_go(home, root, title, pkg)
    elif kind == "script":
        # Register Fratio without setup.sh closing processes by name. The user opens it from +.
        options = {"Fratio": {"FRATIO_PREBUILT": "1", "FRATIO_UPDATE": "1"},
                   "FrameComfort": {"XDG_DATA_HOME": str(home / ".local/share")},
                   "FrameWork": {"FRAMEWORK_COOLING": "skip"},
                   "AzaharFrame": {"AZAHARFRAME_SKIP_STEAM": "1"}}
        argv = command(pkg, root, upload)
        if shutil.which("setpriv"):
            argv = ["setpriv", "--no-new-privs", "--", *argv]
        run(argv, root, options.get(pkg["folder"]))
    else:
        raise ValueError("Неизвестный способ установки.")
    if pkg.get("launcher"):
        start = within(home, ".local/share/applications/fc-" + pkg["folder"] + ".desktop")
        exe = within(home, pkg["launcher"])
        if not exe.is_file():
            raise ValueError("Не найден установленный файл запуска.")
        launcher(start, title, [str(exe)], exe.parent, False)
    if pkg.get("check"):
        result = home / relative(pkg["check"])
        if not result.exists():
            raise ValueError("Скрипт завершился, но результат установки не найден. Проверьте ~/" + pkg["check"])
        return str(result)
    return "~/" + pkg["keep"] if pkg.get("keep") else "Установщик завершился без ошибок."


def store(home):
    return within(home, ".local/state/frame-commander/modules")


def receipt(home, pkg):
    folder = pkg["folder"]
    if not re.fullmatch(r"[A-Za-z0-9_-]+", folder):
        raise ValueError("Недопустимый идентификатор модуля.")
    return within(home, ".local/state/frame-commander/modules/" + folder + ".json")


def read_record(path):
    if path.is_symlink() or not path.is_file() or path.stat().st_size > 16 * 1024 * 1024:
        raise ValueError("Запись об установке отсутствует или повреждена.")
    return json.loads(path.read_text(encoding="utf-8"))


def installed(home):
    result = {}
    for path in store(home).glob("*.json"):
        try:
            result[path.stem] = read_record(path)["sha256"]
        except (OSError, KeyError, TypeError, ValueError):
            continue
    return result


def target(home, name):
    # A recorded symlink itself can be unlinked. Never enter a symlinked parent.
    path = home / relative(name)
    if path.parent.resolve() != path.parent:
        raise ValueError("Изменился путь установки. Удаление отменено.")
    return path


def available(home, pkg):
    # Self-managed apps have their own uninstaller. A stale receipt is not
    # an install. All application paths must still be vacant.
    if receipt(home, pkg).exists() and pkg["kind"] not in ("videoframevr", "frameorec"):
        raise ValueError("Модуль уже зарегистрирован. Обновите список модулей.")
    plan = pkg["uninstall"]
    if plan["method"] == "flatpak":
        info = subprocess.run(["flatpak", "info", "--user", pkg["args"][0]], cwd=home, timeout=15,
                              stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        if info.returncode == 0:
            raise ValueError("Это приложение Flatpak уже установлено. Замена отменена.")
    for name in plan["paths"]:
        if os.path.lexists(target(home, name)):
            raise ValueError("Уже существует ~/" + name + ". Автоматическая замена отменена.")


def identity(path):
    meta = path.lstat()
    if stat.S_ISLNK(meta.st_mode):
        return "link:" + hashlib.sha256(os.fsencode(os.readlink(path))).hexdigest()
    if stat.S_ISDIR(meta.st_mode):
        if path.is_mount():
            raise ValueError("В папке модуля есть точка монтирования.")
        return "dir"
    if stat.S_ISREG(meta.st_mode):
        digest = hashlib.sha256()
        fd = os.open(path, os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0))
        with os.fdopen(fd, "rb") as stream:
            for chunk in iter(lambda: stream.read(1024 * 1024), b""):
                digest.update(chunk)
        return digest.hexdigest()
    return None


def remember(home, pkg):
    plan = pkg["uninstall"]
    files = {}

    def visit(path):
        kind = identity(path)
        if kind is not None:
            files[path.relative_to(home).as_posix()] = kind
        if kind == "dir":
            for child in path.iterdir():
                visit(child)

    for name in plan["paths"]:
        path = target(home, name)
        if os.path.lexists(path):
            visit(path)
    if not files and plan["method"] != "flatpak":
        raise ValueError("Установщик не создал ожидаемых файлов.")
    record = {"sha256": pkg["sha256"], "tag": pkg.get("tag", ""), "files": files}
    outfile = receipt(home, pkg)
    outfile.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
    with outfile.open("x", encoding="utf-8") as handle:
        json.dump(record, handle, ensure_ascii=False)


def matches(path, expected):
    try:
        return expected is not None and identity(path) == expected
    except FileNotFoundError:
        return False


def remove_steam_shortcut(home, shortcut):
    helper = types.ModuleType("remove")
    exec(compile(base64.b64decode(sys.argv[2]), "remove", "exec"), helper.__dict__)
    helper.remove_shortcut(home, shortcut, base64.b64decode(sys.argv[3]))


def unregister(home, plan, files, approved=None):
    # Service names, driver folders and shortcut IDs never come from the receipt.
    units = []
    for unit in plan["services"]:
        name = ".config/systemd/user/" + unit
        path = target(home, name)
        if name in files and os.path.lexists(path):
            if not matches(path, files[name]):
                raise ValueError("Изменён файл службы " + unit + ". Автоудаление остановлено.")
            units.append(unit)
    check_units(home, units, approved)
    driver = plan.get("driver")
    if driver and driver in files:
        path = target(home, driver)
        if os.path.lexists(path) and not matches(path, files[driver]):
            raise ValueError("Папка драйвера изменилась. Автоудаление остановлено.")
        config = home / ".config/openvr/openvrpaths.vrpath"
        if config.is_file():
            registered = json.loads(config.read_text(encoding="utf-8")).get("external_drivers") or []
            if str(path) in registered:
                run(["/opt/steamvr/bin/linuxarm64/vrpathreg", "removedriver", str(path)], home)
    if plan.get("shortcut") and "devkit-game/" + plan["shortcut"] in files:
        remove_steam_shortcut(home, plan["shortcut"])
    for unit in units:
        disable_unit(home, unit, approved)
    return units


def remove_module(home, pkg, approved=None):
    path = receipt(home, pkg)
    record = read_record(path)
    if record.get("sha256") != pkg["sha256"]:
        raise ValueError("Версия модуля не совпадает с записью об установке.")
    plan = pkg["uninstall"]
    roots = [relative(p) for p in plan["paths"]]
    files = record["files"]
    candidates = []
    for name, expected in files.items():
        local = relative(name)
        if local not in roots and not any(root in local.parents for root in roots):
            raise ValueError("Обнаружен путь, которого нет в описании модуля.")
        item = target(home, name)
        if os.path.lexists(item):
            candidates.append((item, expected))
    if plan["method"] == "flatpak":
        run(["flatpak", "uninstall", "--user", "--noninteractive", "-y", pkg["args"][0]], home)
    units = unregister(home, plan, files, approved)
    kept = 0
    # Delete only the individual recorded objects, children first. New files are never traversed.
    for item, expected in sorted(candidates, key=lambda x: len(x[0].parts), reverse=True):
        target(home, item.relative_to(home).as_posix())
        if not os.path.lexists(item):
            continue
        if not matches(item, expected):
            kept += 1
        elif expected == "dir":
            if next(item.iterdir(), None) is None:
                item.rmdir()
            else:
                kept += 1
        else:
            item.unlink()
    if units:
        run(["systemctl", "--user", "daemon-reload"], home)
    path.unlink()
    if kept:
        return "Изменённые файлы и непустые папки сохранены."
    return "Удаление завершено."


def previous_install(home, request, update, repair=False):
    pkg = installation_layout(home, request["package"])
    flats = flatpak_inventory() if pkg["uninstall"]["method"] == "flatpak" else {}
    state = scan_module(home, pkg, flats, siblings=request.get("siblings"))
    action = "canRepairSteam" if repair else "canUpdate" if update else "canRemove"
    if not state or not state.get(action) or not state.get("stamp") or \
            request.get("stamp") != state["stamp"]:
        raise ValueError("Установка изменилась. Проверьте гарнитуру ещё раз и повторите действие.")
    return pkg, state


def trash_item(home, current, original):
    # The desktop can restore each item to its actual original location.
    info = within(home, ".local/share/Trash/info")
    files = within(home, ".local/share/Trash/files")
    for folder in (info, files):
        folder.mkdir(mode=0o700, parents=True, exist_ok=True)
    name = original.name + ".fc-" + uuid.uuid4().hex
    meta = info / (name + ".trashinfo")
    put_text(meta, "[Trash Info]\nPath=" + quote(str(original)) +
             "\nDeletionDate=" + datetime.now().strftime("%Y-%m-%dT%H:%M:%S") + "\n")
    try:
        current.rename(files / name)
    except Exception:
        meta.unlink(missing_ok=True)
        raise


UNIT_CHANGED = "Состояние служб модуля изменилось. Проверьте гарнитуру и повторите действие."
UNIT_FAILED = "Не удалось проверить пользовательские службы модуля. Изменения отменены."
CLOSE_FAILED = "Не удалось безопасно закрыть модуль. Закройте его на гарнитуре и повторите действие."


def active_units(home, names):
    if not names:
        return {}
    # Ask the user manager once. Timers and path units can be active with no PID.
    fields = "Id,ActiveState,FragmentPath,InvocationID,MainPID,ActiveEnterTimestampMonotonic"
    try:
        result = subprocess.run(["systemctl", "--user", "show", "--no-pager", "--property=" + fields, "--", *names],
                                stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=8, env=environment())
    except (OSError, subprocess.TimeoutExpired) as error:
        raise ValueError(UNIT_FAILED) from error
    if result.returncode:
        raise ValueError(UNIT_FAILED)
    seen, active = set(), {}
    for block in result.stdout.strip().split("\n\n"):
        row = dict(line.split("=", 1) for line in block.splitlines() if "=" in line)
        name = row.get("Id")
        if name not in names or name in seen:
            raise ValueError(UNIT_FAILED)
        seen.add(name)
        state = row.get("ActiveState")
        fragment = target(home, ".config/systemd/user/" + name)
        if fragment.is_symlink() or row.get("FragmentPath") != str(fragment):
            raise ValueError(UNIT_FAILED)
        if state in ("inactive", "failed"):
            continue
        invocation = row.get("InvocationID") or row.get("ActiveEnterTimestampMonotonic")
        if state != "active" or not invocation or not invocation.strip("0"):
            raise ValueError(UNIT_CHANGED)
        active[name] = (invocation, row.get("MainPID", "0"))
    if seen != set(names):
        raise ValueError(UNIT_FAILED)
    return dict(sorted(active.items()))


def check_units(home, names, approved):
    if approved is not None and active_units(home, names) != approved:
        raise ValueError(UNIT_CHANGED)


def disable_unit(home, name, approved):
    # A previously idle unit must not be stopped implicitly if it has since started.
    now = ["--now"] if approved is None or name in approved else []
    run(["systemctl", "--user", "disable", *now, name], home)


def service_state(home, unit, action):
    result = subprocess.run(["systemctl", "--user", action, "--quiet", unit], cwd=home, timeout=12,
                            stdin=subprocess.DEVNULL, capture_output=True, env=environment())
    return result.returncode == 0


class ModuleChange:
    """Hold the old layout on the same filesystem until deployment succeeds."""

    def __init__(self, home, pkg, state):
        self.home = home
        self.pkg = pkg
        self.state = state
        self.plan = pkg["uninstall"]
        self.units = {}
        self.saved = {}
        self.backup = within(home, ".local/state/frame-commander/rollback/" + uuid.uuid4().hex)
        self.backup.mkdir(mode=0o700, parents=True)
        self.record = receipt(home, pkg)
        self.paths = [target(home, name) for name in self.plan["paths"]]

    def pause(self):
        approved = self.state.get("approvedUnits")
        names = [name for name in self.plan["services"] if ".config/systemd/user/" + name in self.state["paths"]]
        check_units(self.home, names, approved)
        for unit in names:
            name = ".config/systemd/user/" + unit
            path = target(self.home, name)
            if path.is_symlink() and not path.resolve().is_relative_to(self.home):
                raise ValueError("Ссылка службы выходит за пределы домашней папки.")
            if self.state["source"] == "managed":
                expected = read_record(self.record)["files"].get(name)
                if not matches(path, expected):
                    raise ValueError("Изменился файл службы " + unit + ". Обновление остановлено.")
            self.units[unit] = (service_state(self.home, unit, "is-enabled"),
                                service_state(self.home, unit, "is-active"))
            disable_unit(self.home, unit, approved)

    def hold(self, path):
        if not os.path.lexists(path):
            return
        saved = self.backup / path.relative_to(self.home)
        saved.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
        path.rename(saved)
        self.saved[path] = saved

    def stage(self, update):
        self.pause()
        if update and (self.pkg["kind"] == "steam" or self.pkg.get("alternate")):
            # Keep the Steam shortcut, launch arguments and settings in place.
            self.paths = self.paths[:1]
        for path in self.paths:
            self.hold(path)
        if self.state["source"] == "managed":
            self.hold(self.record)

    def rollback(self, started):
        if started:
            for unit in self.plan["services"]:
                if (self.home / ".config/systemd/user" / unit).is_file():
                    try:
                        run(["systemctl", "--user", "disable", "--now", unit], self.home)
                    except (ValueError, OSError):
                        pass
            for path in [*self.paths, self.record]:
                target(self.home, path.relative_to(self.home).as_posix())
                if os.path.lexists(path):
                    trash_item(self.home, path, path)
        for original, saved in reversed(list(self.saved.items())):
            target(self.home, original.relative_to(self.home).as_posix())
            if os.path.lexists(original):
                raise ValueError("На месте исходного файла появился другой файл.")
            saved.rename(original)
        if self.units or (started and self.plan["services"]):
            run(["systemctl", "--user", "daemon-reload"], self.home)
        for unit, (enabled, active) in self.units.items():
            if enabled:
                run(["systemctl", "--user", "enable", unit], self.home)
            if active:
                run(["systemctl", "--user", "start", unit], self.home)
        self.tidy()

    def tidy(self):
        for directory in sorted(self.backup.rglob("*"), key=lambda p: len(p.parts), reverse=True):
            if directory.is_dir() and not directory.is_symlink():
                directory.rmdir()
        self.backup.rmdir()

    def finish(self):
        try:
            for original, saved in self.saved.items():
                if original == self.record:
                    saved.unlink()
                else:
                    trash_item(self.home, saved, original)
            self.tidy()
            return "Предыдущие файлы в корзине гарнитуры."
        except (ValueError, OSError):
            return "Часть прежних файлов сохранена в " + str(self.backup)


def redeploy(home, pkg, title, root, upload):
    if pkg["kind"] == "steam" or pkg.get("alternate"):
        for filename in [pkg["entry"], pkg.get("helper")]:
            if filename and not filename.endswith(".apk"):
                binary = within(root, filename)
                if not binary.is_file():
                    raise ValueError("В архиве отсутствует файл запуска.")
                binary.chmod(0o755)
        move_new(root / pkg["entry"] if pkg.get("single") else root, within(home, pkg["uninstall"]["paths"][0]))
    else:
        deploy(dict(pkg, upgrading=True), title, root, home, upload)


def change_files(home, pkg, state, replacement=None):
    update = replacement is not None
    job = ModuleChange(home, pkg, state)
    started = False
    try:
        job.stage(update)
        if update:
            started = True
            redeploy(home, pkg, *replacement)
            remember(home, pkg)
            if pkg["kind"] == "framey":
                # Separately installed plugins have independent receipts. Keep them out of Framey's receipt.
                old = job.backup / "framey/plugins"
                new = within(home, "framey/plugins")
                if old.is_dir() and not old.is_symlink():
                    new.mkdir(exist_ok=True)
                    for plugin in old.iterdir():
                        if not os.path.lexists(new / plugin.name):
                            plugin.rename(new / plugin.name)
        else:
            if job.units:
                run(["systemctl", "--user", "daemon-reload"], home)
            plan = pkg["uninstall"]
            if plan.get("driver"):
                driver = target(home, plan["driver"])
                config = home / ".config/openvr/openvrpaths.vrpath"
                if config.is_file() and str(driver) in (json.loads(config.read_text("utf-8")).get("external_drivers") or []):
                    run(["/opt/steamvr/bin/linuxarm64/vrpathreg", "removedriver", str(driver)], home)
            if plan.get("shortcut") and "devkit-game/" + plan["shortcut"] in state["paths"]:
                remove_steam_shortcut(home, plan["shortcut"])
    except Exception as error:
        try:
            job.rollback(started)
        except Exception as undo:
            raise ValueError("Не удалось полностью вернуть прежние файлы. Проверьте " +
                             str(job.backup) + ". " + str(undo)) from error
        raise ValueError("Операция отменена. Прежние файлы на месте. " + str(error)) from error
    return job.finish()


def upgrade_module(home, pkg, state, title, root, upload):
    if pkg["uninstall"]["method"] == "flatpak":
        deploy(dict(pkg, upgrading=True), title, root, home, upload)
        record = receipt(home, pkg)
        if state["source"] == "managed":
            record.unlink()
        remember(home, pkg)
        return "Обновлён Flatpak пользователя."
    return change_files(home, pkg, state, (title, root, upload))


class CloseRequired(Exception):
    """Unwind the SSH request before asking. Never hold the install lock across a dialog."""

    def __init__(self, token, resume):
        self.response = {"needsClose": token, "resume": resume}


def module_processes(home, keyboard):
    # Only the main executable of a known release owned by this user. A name,
    # command line substring, helper or a SteamVR process is never sufficient.
    root = within(home, ".local/share/framekeyboard/releases" if keyboard else "Applications/VideoFrameVR/releases")
    binary = "framekeyboard" if keyboard else "videoframevr"
    found = []
    for proc in Path("/proc").glob("[0-9]*"):
        try:
            if proc.stat().st_uid != os.getuid():
                continue
            exe = Path(os.readlink(proc / "exe").removesuffix(" (deleted)"))
            if exe.parent.parent.parent != root or exe.parent.name != "bin" or exe.name != binary:
                continue
            # Field 22, counted after the last ')' in comm. Bind consent to this instance.
            start = (proc / "stat").read_text().rsplit(")", 1)[1].split()[19]
            found.append((int(proc.name), start, str(exe)))
        except (OSError, UnicodeError, IndexError):
            continue
    return sorted(found)


def confirm_instance(request, instances, resume=False, services=None):
    key = [request["op"], request.get("stamp"), request.get("leaf"), instances, resume]
    token = hashlib.sha256(json.dumps(key).encode()).hexdigest()
    if not request.get("closeToken"):
        prompt = CloseRequired(token, resume)
        prompt.response["services"] = services or []
        raise prompt
    if request["closeToken"] != token:
        raise ValueError("Модуль перезапустился. Проверьте гарнитуру и повторите действие.")


def desktop_entry(home, pkg):
    # These installers generate a local desktop entry. Read a literal path only,
    # never evaluate Exec or use it to identify programs outside the private tree.
    launcher = home / relative(pkg["check"])
    root = home / {"FrameRecorder": "FrameRecorder", "OBSFrame": "obs-arm64"}[pkg["folder"]]
    try:
        if (not launcher.is_file() or launcher.resolve() != launcher or root.resolve() != root
                or launcher.stat().st_uid != os.getuid() or launcher.stat().st_size > 65536):
            return
        main = False
        for line in launcher.read_text(encoding="utf-8").splitlines():
            if line.startswith("["):
                main = line == "[Desktop Entry]"
            if main and line.startswith("Exec="):
                args = shlex.split(line[5:])
                if args and args[0] in ("python3", "/usr/bin/python3", "bash", "/usr/bin/bash", "/bin/bash"):
                    args = args[1:]
                if args and Path(args[0]).is_relative_to(root):
                    path = Path(args[0])
                    if path.is_file() and path.resolve() == path:
                        return str(path.relative_to(home))
                return
    except (ValueError, OSError, RuntimeError):
        return


def entry_files(home, pkg):
    # Match installed entrypoints, never the setup script or process name alone.
    # Alternate roots have already passed inventory.
    kind, folder, plan = pkg["kind"], pkg["folder"], pkg["uninstall"]
    if kind in ("plugin", "wizard") or pkg["entry"].endswith((".apk", ".desktop")):
        return set()
    names = set()
    if pkg.get("single"):
        names.add(pkg["alternate"])
    elif kind in ("desktop", "terminal", "steam"):
        base = pkg.get("alternate") or pkg.get("keep") or plan["paths"][0]
        names.add(pkg.get("launcher") or base + "/" + pkg["entry"])
        if folder in ("FramePlayerX", "FramePlayer"):
            names.add(base + "/" + folder.lower())
    else:
        names.update(path for path in (pkg.get("check"), pkg.get("launcher")) if path)
        names.update(path for path in plan["paths"] if path.startswith((".local/bin/", "bin/")))
        if kind == "recorder":
            names.add(pkg["keep"] + "/" + pkg["entry"])
    if folder == "Framey":
        names.add("framey/framey.py")
    if folder in ("FrameRecorder", "OBSFrame"):
        binary = desktop_entry(home, pkg)
        if binary:
            names.add(binary)
    # Accept internal links to a versioned executable only inside this module.
    roots = [home / relative(p) for p in plan["paths"]]
    result = set()
    for name in names:
        if name.endswith((".desktop", ".service", ".timer", ".path", ".vrdrivermanifest", ".json")):
            continue
        path = home / relative(name)
        real = path.resolve()
        if (real.is_file() and any(real == p or real.is_relative_to(p) for p in roots)
                and real.stat().st_uid == os.getuid()):
            result.add(str(real))
            result.add(str(path))
    return result


def flatpak_tasks(app):
    try:
        ps = subprocess.run(["flatpak", "ps", "--columns=instance,application,child-pid"],
                            stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=6, env=environment())
    except (OSError, subprocess.TimeoutExpired) as error:
        raise ValueError(CLOSE_FAILED) from error
    if ps.returncode:
        raise ValueError(CLOSE_FAILED)
    tasks = {}
    for line in ps.stdout.splitlines():
        fields = line.split()
        if len(fields) >= 2 and fields[1] == app:
            if len(fields) != 3 or not fields[0].isdigit() or not fields[2].isdigit() or int(fields[2]) <= 1:
                raise ValueError(CLOSE_FAILED)
            tasks[Path("/proc") / fields[2]] = fields[0]
    return tasks


def application_tasks(home, pkg, units):
    flatpak = pkg["uninstall"]["method"] == "flatpak"
    images = set()
    files = set() if flatpak else entry_files(home, pkg)
    if not flatpak and not files:
        return []
    if flatpak:
        tasks = flatpak_tasks(pkg["args"][0])
    else:
        images = {name for name in files if name.lower().endswith(".appimage")}
        tasks = Path("/proc").glob("[0-9]*")
    matches = []
    for proc in tasks:
        try:
            if proc.stat().st_uid != os.getuid():
                continue
            exe = os.readlink(proc / "exe").removesuffix(" (deleted)")
            if flatpak:
                entry = tasks[proc]
            elif exe in files and exe not in images:
                entry = exe
            elif exe.startswith("/usr/bin/") and re.fullmatch(r"python3(?:\.\d+)?|bash|dash", Path(exe).name):
                # Never match a command string, a generic interpreter or a file opened as data.
                argv = (proc / "cmdline").read_bytes().split(b"\0")
                entry = os.fsdecode(argv[1])
                if entry not in files or entry in images:
                    continue
            elif images and exe.startswith("/tmp/.mount_"):
                values = (proc / "environ").read_bytes().split(b"\0")
                entry = next((os.fsdecode(v[9:]) for v in values if v.startswith(b"APPIMAGE=")), "")
                if entry not in images or os.fsencode("APPDIR=/tmp/" + exe.split("/")[2]) not in values:
                    continue
            else:
                continue
            if entry in (str(home / ".local/bin/betterframe-xp-update"),
                         str(home / ".local/bin/frametanium-plus-update-all")):
                raise ValueError("Дождитесь окончания другой установки.")
            # The user manager will stop its own services. Do not separately
            # terminate their main PID or helpers and trigger Restart=always.
            if units and (any(proc.name == pid for _, pid in units.values())
                          or units.keys().intersection((proc / "cgroup").read_text().strip().split("/"))):
                continue
            meta = (proc / "stat").read_text().rsplit(")", 1)[1].split()
            matches.append((int(proc.name), meta[19], exe, entry))
        except (OSError, IndexError, UnicodeError):
            if flatpak:
                raise ValueError(CLOSE_FAILED) from None
    if flatpak and len(matches) != len(tasks):
        raise ValueError(CLOSE_FAILED)
    return sorted(matches)


def request_exit(instances, inspect, message):
    # Revalidate the whole selection with pidfds held. A recycled PID or a
    # different launch must not inherit consent. Never fall back to SIGKILL.
    if not hasattr(os, "pidfd_open") or not hasattr(signal, "pidfd_send_signal"):
        raise ValueError(message)
    handles = []
    try:
        for pid, *_ in instances:
            handles.append(os.pidfd_open(pid))
        if inspect() != instances:
            raise ValueError(message)
        for fd in handles:
            signal.pidfd_send_signal(fd, signal.SIGTERM)
    except OSError as error:
        raise ValueError(message) from error
    finally:
        for fd in handles:
            os.close(fd)


def guard_module(home, request, pkg, state):
    if pkg["folder"] == "FullKeyboard" or pkg["kind"] in ("videoframevr", "frameorec"):
        return  # These have their own instance locks.
    names = []
    plan = pkg["uninstall"]
    files = None
    for name in plan["services"]:
        rel = ".config/systemd/user/" + name
        if rel not in state["paths"]:
            continue
        if state["source"] == "managed":
            if files is None:
                files = read_record(receipt(home, pkg))["files"]
            if rel not in files and request["op"] == "remove":
                continue
            if not matches(target(home, rel), files.get(rel)):
                raise ValueError(UNIT_CHANGED)
        names.append(name)
    units = active_units(home, names)
    state["approvedUnits"] = units
    def inspect():
        return application_tasks(home, pkg, units)
    tasks = inspect()
    if not units and not tasks:
        return
    confirm_instance(request, [units, tasks], services=list(units))
    if tasks:
        check_units(home, names, units)
        request_exit(tasks, inspect, CLOSE_FAILED)
        # A Flatpak instance can outlive its child. Wait for deregistration
        # without reopening the exited child's /proc entry.
        remaining = (lambda: flatpak_tasks(pkg["args"][0])) if plan["method"] == "flatpak" else inspect
        if not wait_for_exit(remaining):
            raise ValueError(CLOSE_FAILED)


def keyboard_busy(runtime):
    import fcntl
    try:
        if runtime.is_symlink() or runtime.stat().st_uid != os.getuid():
            return True
        fd = os.open(runtime / "vr.lock", os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    except FileNotFoundError:
        return False
    except OSError:
        return True
    try:
        if not stat.S_ISREG(os.fstat(fd).st_mode):
            return True
        fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        return False
    except OSError:
        return True
    finally:
        os.close(fd)


def quit_keyboard(runtime, pid):
    # Full Keyboard's own Quit request. Check the socket owner and exact peer,
    # then wait for the instance lock as well as the process to go away.
    import socket
    import struct
    with socket.socket(socket.AF_UNIX, socket.SOCK_SEQPACKET) as client:
        client.settimeout(2)
        client.connect(str(runtime / "vr.sock"))
        peer, uid, _ = struct.unpack("3i", client.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12))
        if (peer, uid) != (pid, os.getuid()):
            return False
        client.sendall(b"quit-v1\0")
        return client.recv(64) == b"accepted\0"


def keyboard_service(pid):
    try:
        result = subprocess.run(["systemctl", "--user", "show", "framekeyboard-autostart.service",
                                 "--property=MainPID", "--value"], timeout=4, env=environment(),
                                capture_output=True, stdin=subprocess.DEVNULL)
        return result.returncode == 0 and result.stdout.strip() == str(pid).encode()
    except (OSError, subprocess.TimeoutExpired):
        return False


def wait_for_exit(still_running):
    deadline = time.monotonic() + 10
    while still_running():
        if time.monotonic() >= deadline:
            return False
        time.sleep(0.2)
    return True


@contextmanager
def keyboard_idle(home, request, pkg):
    if pkg["folder"] != "FullKeyboard":
        yield
        return
    runtime = Path(environment()["XDG_RUNTIME_DIR"]) / "framekeyboard"
    instances = module_processes(home, True)
    if not instances and not keyboard_busy(runtime):
        yield
        return
    manual = "Не удалось закрыть Full Keyboard. Выйдите через меню клавиатуры и повторите действие."
    if len(instances) != 1 or runtime.is_symlink():
        raise ValueError(manual)
    pid = instances[0][0]
    service = keyboard_service(pid)
    confirm_instance(request, instances, service and request["op"] != "remove")
    try:
        if module_processes(home, True) != instances or not quit_keyboard(runtime, pid):
            raise ValueError(manual)
    except OSError as error:
        raise ValueError(manual) from error
    if not wait_for_exit(lambda: keyboard_busy(runtime) or module_processes(home, True)):
        raise ValueError(manual)
    done = False
    try:
        yield
        done = True
    finally:
        # Restart only a previously running user service. Never enable it or touch SteamVR.
        if service and (not done or request["op"] != "remove"):
            try:
                run(["systemctl", "--user", "start", "framekeyboard-autostart.service"], home)
            except (OSError, ValueError):
                if done:
                    raise ValueError("Модуль обновлён. Запустите Full Keyboard вручную.") from None


def close_player(home, request, app):
    releases = app.ROOT / "releases"
    if not app.in_use(releases):
        return
    manual = "Закройте VideoFrameVR на гарнитуре и повторите удаление."
    instances = module_processes(home, False)
    if len(instances) != 1 or not hasattr(os, "pidfd_open") or not hasattr(signal, "pidfd_send_signal"):
        raise ValueError(manual)
    confirm_instance(request, instances)
    request_exit(instances, lambda: module_processes(home, False), manual)
    if not wait_for_exit(lambda: app.in_use(releases)):
        raise ValueError(manual)


def player_helper(home, pkg, upload=None):
    """Use only the pinned helper, never the desktop Exec line or an unverified local program."""
    trusted = {pkg["helperSha256"]}
    # Old receipts and installed copies can still manage Steam shortcuts. New uploads need the current pin.
    if upload is not None:
        blocks = []
        for line in upload:
            if line.startswith(b"#A"):
                break
            if line.startswith(b"#H"):
                blocks.append(base64.b64decode(line[2:]))
        data = b"".join(blocks)
    else:
        trusted.update(pkg.get("previousHelperSha256") or [])
        # Keep the Steam integration working even when the player's updater replaces helper.pyz.
        rec = receipt(home, pkg)
        cached = read_record(rec).get("steamHelper") if rec.exists() else None
        data = base64.b64decode(cached, validate=True) if cached else b""
        if hashlib.sha256(data).hexdigest() not in trusted:
            helper = within(home, "Applications/VideoFrameVR/helper.pyz")
            with helper.open("rb") as stream:
                data = stream.read(1024 * 1024)
    if not data or hashlib.sha256(data).hexdigest() not in trusted:
        raise ValueError("Не удалось проверить помощник VideoFrameVR. Обновите Frame Commander.")
    return data


def player_steam(app, remove=False):
    # The official GUI's fallback can stop Steam. Only use its live client API.
    try:
        if app.through_steam(remove=remove) and (app.steam_client.find(app.LAUNCHER) is None) == remove:
            return
    except Exception:
        pass
    if remove:
        raise ValueError("Steam не подтвердил удаление ярлыка. Файлы VideoFrameVR сохранены.")
    raise ValueError("VideoFrameVR установлен. Войдите в Steam и нажмите «Добавить в Steam» в карточке плеера.")


def video_player(home, pkg, upload=None, state=None, removal=None):
    data = player_helper(home, pkg, upload)
    with tempfile.TemporaryDirectory(prefix=".fc-video-", dir=home) as temp:
        archive = Path(temp) / "helper.pyz"
        archive.write_bytes(data)
        # One isolated Python interpreter per SSH request. Import the verified copy only.
        sys.path.insert(0, str(archive))
        try:
            import installer as app
        finally:
            sys.path.pop(0)
        if (app.ROOT != within(home, "Applications/VideoFrameVR")
                or app.MENU_ENTRY != within(home, ".local/share/applications/videoframevr.desktop")
                or app.LOG != within(home, ".local/state/videoframevr-installer.log")):
            raise ValueError("Нестандартные пути VideoFrameVR. Проверьте домашнюю папку гарнитуры.")
        app.require_steam()
        if not app.steam_client.available():
            raise ValueError("Войдите в Steam на гарнитуре и повторите действие.")
        if upload is not None:
            if not app.runtime_installed():
                raise ValueError("Для VideoFrameVR установите Steam Linux Runtime 4.0 в Steam на гарнитуре.")
            # Reserve an empty directory: the official activator prunes older releases.
            app.ROOT.mkdir(parents=True, exist_ok=False)
            try:
                if app.install(Path(upload.name)) != pkg["tag"]:
                    raise ValueError("Не совпадает версия VideoFrameVR.")
                record = receipt(home, pkg)
                record.parent.mkdir(parents=True, exist_ok=True)
                app.atomic_write(record, json.dumps({
                    "tag": pkg["tag"], "sha256": pkg["sha256"], "files": {},
                    "steamHelper": base64.b64encode(data).decode("ascii")}).encode(), 0o600)
            except Exception:
                # A failed unpack may leave .lock and staging files that prevent a retry.
                if not app.LAUNCHER.exists() and not app.MENU_ENTRY.exists():
                    trash_item(home, app.ROOT, app.ROOT)
                raise
        within(home, "Applications/VideoFrameVR/.lock")
        with app.locked():
            if removal is not None:
                close_player(home, removal, app)
                player_steam(app, remove=True)
                return change_files(home, pkg, state)
            player_steam(app)
            return "VideoFrameVR · Steam"


def install_recorder(home, pkg, stream, temp):
    # Run only a private copy of the exact ARM64 zipapp verified by Commander.
    bundle = temp / "FrameORec.pyz"
    with bundle.open("xb+") as output:
        shutil.copyfileobj(stream, output)
        output.flush()
        output.seek(0)
        verify(output, pkg)
    available(home, pkg)
    try:
        run([sys.executable, "-I", "-B", str(bundle)], home)
    except ValueError as error:
        # The upstream installer reports a registration failure after it
        # has already activated the package. Keep it visible and removable.
        if "Start SteamVR and retry registration" not in str(error):
            raise
        raise ValueError("FrameORec установлен. Запустите SteamVR и выполните в консоли ~/.local/share/FrameORec/frameorec --autostart on") from error
    state = scan_module(home, pkg, {})
    if not state or not state.get("canRemove"):
        raise ValueError("Установщик не создал ожидаемых файлов.")
    receipt(home, pkg).unlink(missing_ok=True)
    remember(home, pkg)
    return "~/.local/share/FrameORec/frameorec"


def uninstall_recorder(home, pkg):
    # previous_install has rechecked launcher, binary, library and manifest.
    # Pin the path as well, so switching 'current' cannot select another script.
    version = pkg["tag"].removeprefix("v")
    launcher = within(home, f".local/share/FrameORec/versions/{version}-arm64/launcher.py")
    try:
        run([sys.executable, "-I", "-B", str(launcher), "--uninstall"], home, {"DISPLAY": os.getenv("DISPLAY", ":0")})
    except ValueError as error:
        if "Close FrameORec before uninstalling" not in str(error):
            raise
        raise ValueError("Перед удалением отключите автозапуск FrameORec и перезапустите SteamVR.") from error
    receipt(home, pkg).unlink(missing_ok=True)
    return "Удаление завершено."


def prepare_overlay_removal(home, pkg, state):
    # The manifests can outlive the installed files. Never execute an external
    # installation, or restart SteamVR to unload a layer on the user's behalf.
    if state["source"] != "managed":
        raise ValueError("Удалите модуль по инструкции автора.")
    if pkg["folder"] == "Fratio":
        app = within(home, "fratio/app")
        settings = within(home, "fratio/app/data/settings.json")
        if settings.exists() or within(home, "fratio/app/data/state").exists():
            try:
                restored = json.loads(settings.read_text("utf-8")).get("master") is False
            except (OSError, ValueError, AttributeError):
                restored = False
            if not restored:
                raise ValueError("Выключите Fratio переключателем справа вверху, чтобы восстановить настройки игр.")
        binary = within(home, "fratio/app/fratio")
        if not matches(binary, pkg["helperSha256"]):
            raise ValueError("Версия Fratio изменилась. Удалите модуль по инструкции автора.")
        run([str(binary), "--uninstall"], app)
    else:
        # Comfort creates this file only on first launch, after the install receipt.
        dropin = within(home, ".config/systemd/user/steamvr.service.d/99-vrw-comfort-source.conf")
        if dropin.exists():
            expected = b"[Service]\nEnvironmentFile=%h/.local/share/vrw-comfort/source.env\n"
            helper = within(home, ".local/share/vrw-comfort/frame-comfortctl")
            if not matches(helper, pkg["helperSha256"]) or not matches(dropin, hashlib.sha256(expected).hexdigest()):
                raise ValueError("Изменилась конфигурация Frame Comfort. Удалите модуль по инструкции автора.")
            trash_item(home, dropin, dropin)
            run(["systemctl", "--user", "daemon-reload"], home)


def uninstall_detected(home, pkg, state, request=None):
    if pkg["folder"] in ("Fratio", "FrameComfort"):
        prepare_overlay_removal(home, pkg, state)
    if pkg["folder"] in ("Fratio", "FramecastGo") and state["source"] == "managed":
        # These apps create files inside the application folder at runtime.
        # Move the installation to Trash so that reinstall works and user edits can be recovered.
        return change_files(home, pkg, state)
    if pkg["kind"] == "frameorec":
        return uninstall_recorder(home, pkg)
    if pkg["kind"] == "videoframevr":
        return video_player(home, pkg, state=state, removal=request or {"op": "remove"})
    if state["source"] == "managed":
        # Older Commander builds may have pinned a different release. The receipt is still
        # constrained to the current, embedded path allowlist and the just rechecked installation.
        record = read_record(receipt(home, pkg))
        return remove_module(home, dict(pkg, sha256=record["sha256"]), state.get("approvedUnits"))
    if pkg["uninstall"]["method"] == "flatpak":
        run(["flatpak", "uninstall", "--user", "--noninteractive", "-y", pkg["args"][0]], home)
        return "Данные приложения Flatpak сохранены."
    return change_files(home, pkg, state)


def process(request):
    import fcntl
    home = Path.home().resolve()
    if request["op"] == "scan":
        return {"installed": inventory(home, request["catalog"])}
    pkg = request["package"]
    if request["op"] == "check":
        if request.get("stamp"):
            pkg, _ = previous_install(home, request, True)
        preflight(home, pkg, bool(request.get("stamp")))
        return {"home": str(home)}
    lock = os.open(home, os.O_RDONLY | os.O_DIRECTORY)
    try:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        if request["op"] == "repairSteam" and pkg["kind"] == "videoframevr":
            pkg, state = previous_install(home, request, False, repair=True)
            preflight(home, pkg, replacing=True)
            return {"result": video_player(home, pkg, state=state)}
        if request["op"] == "remove":
            if os.getuid() == 0:
                raise ValueError("Удаление модуля доступно только обычному пользователю гарнитуры.")
            pkg, state = previous_install(home, request, False)
            guard_module(home, request, pkg, state)
            with keyboard_idle(home, request, pkg):
                return {"result": uninstall_detected(home, pkg, state, request)}
        if request["op"] == "trackSteam" and pkg["kind"] == "steam":
            remember(home, pkg)
            return {"result": "Steam"}
        if request["op"] not in ("install", "upgrade") or not re.fullmatch(r"\.fc-module-[0-9a-f]{32}", request["leaf"]):
            raise ValueError("Недопустимый запрос установки.")
        path = within(home, request["leaf"])
        update = request["op"] == "upgrade"
        preflight(home, pkg, update)
        with path.open("rb") as stream, tempfile.TemporaryDirectory(prefix=".fc-unpack-", dir=home) as temp:
            verify(stream, pkg)
            if pkg["kind"] == "frameorec":
                if update:
                    raise ValueError("Установка изменилась. Проверьте гарнитуру ещё раз и повторите действие.")
                return {"result": install_recorder(home, pkg, stream, Path(temp))}
            if pkg["kind"] == "videoframevr":
                if update:
                    raise ValueError("Обновления устанавливаются в VideoFrameVR.")
                return {"result": video_player(home, pkg, upload=stream)}
            directory = Path(temp) / "bundle"
            directory.mkdir(mode=0o700)
            root = unpack(stream, pkg, directory)
            if update:
                pkg, state = previous_install(home, request, True)
                guard_module(home, request, pkg, state)
                with keyboard_idle(home, request, pkg):
                    return {"result": upgrade_module(home, pkg, state, request["title"], root, path)}
            with keyboard_idle(home, request, pkg):
                try:
                    result = deploy(pkg, request["title"], root, home, path)
                except Exception as error:
                    # Save only files actually created by a partially completed installation.
                    if pkg["uninstall"]["method"] != "flatpak" and any(
                            os.path.lexists(home / p) for p in pkg["uninstall"]["paths"]):
                        remember(home, pkg)
                        raise ValueError("Установка не завершена. Убрать созданные файлы можно во вкладке "
                                         "«На гарнитуре». " + str(error)) from error
                    raise
                remember(home, pkg)
                return {"result": result}
    except CloseRequired as prompt:
        return prompt.response
    finally:
        os.close(lock)


if __name__ == "__main__":
    try:
        if len(sys.argv) == 1:
            sys.argv.extend(sys.stdin.readline().split())
        print(json.dumps(process(json.loads(base64.b64decode(sys.argv[1])))))
    except BlockingIOError:
        print(json.dumps({"error": "Дождитесь окончания другой установки."}))
    except Exception as exc:
        print(json.dumps({"error": str(exc)[:650]}))
