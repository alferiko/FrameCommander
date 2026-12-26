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
    if kind in ("flatpak", "wizard-flatpak") and not shutil.which("flatpak"):
        raise ValueError("Не найден Flatpak.")
    if kind == "plugin" and not within(home, "framey/framey.py").is_file():
        raise ValueError("Сначала установите Framey. Для плагинов нужен ~/framey/framey.py.")
    if pkg.get("build"):
        for tool in ("cmake", "ninja", "c++"):
            if not shutil.which(tool):
                raise ValueError("Для сборки на гарнитуре требуется " + tool + ".")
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
    elif kind == "script":
        options = {"FrameWork": {"FRAMEWORK_COOLING": "skip"},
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
    # VideoFrameVR also has its own uninstaller. A stale receipt is not an install.
    # Both application paths must still be vacant before a new install can proceed.
    if receipt(home, pkg).exists() and pkg["kind"] != "videoframevr":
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


def unregister(home, plan, files):
    # Service names, driver folders and shortcut IDs never come from the receipt.
    units = []
    for unit in plan["services"]:
        name = ".config/systemd/user/" + unit
        path = target(home, name)
        if name in files and os.path.lexists(path):
            if not matches(path, files[name]):
                raise ValueError("Изменён файл службы " + unit + ". Автоудаление остановлено.")
            units.append(unit)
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
        run(["systemctl", "--user", "disable", "--now", unit], home)
    return units


def remove_module(home, pkg):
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
    units = unregister(home, plan, files)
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
        for unit in self.plan["services"]:
            name = ".config/systemd/user/" + unit
            if name not in self.state["paths"]:
                continue
            path = target(self.home, name)
            if path.is_symlink() and not path.resolve().is_relative_to(self.home):
                raise ValueError("Ссылка службы выходит за пределы домашней папки.")
            if self.state["source"] == "managed":
                expected = read_record(self.record)["files"].get(name)
                if not matches(path, expected):
                    raise ValueError("Изменился файл службы " + unit + ". Обновление остановлено.")
            self.units[unit] = (service_state(self.home, unit, "is-enabled"),
                                service_state(self.home, unit, "is-active"))
            run(["systemctl", "--user", "disable", "--now", unit], self.home)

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


def player_helper(home, pkg, upload=None):
    """Use only the pinned helper, never the desktop Exec line or an unverified local program."""
    if upload is not None:
        blocks = []
        for line in upload:
            if line.startswith(b"#A"):
                break
            if line.startswith(b"#H"):
                blocks.append(base64.b64decode(line[2:]))
        data = b"".join(blocks)
    else:
        # Keep the Steam integration working even when the player's updater replaces helper.pyz.
        rec = receipt(home, pkg)
        cached = read_record(rec).get("steamHelper") if rec.exists() else None
        data = base64.b64decode(cached, validate=True) if cached else b""
        if hashlib.sha256(data).hexdigest() != pkg["helperSha256"]:
            helper = within(home, "Applications/VideoFrameVR/helper.pyz")
            with helper.open("rb") as stream:
                data = stream.read(1024 * 1024)
    if not data or hashlib.sha256(data).hexdigest() != pkg["helperSha256"]:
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


def video_player(home, pkg, upload=None, state=None, remove=False):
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
            if remove:
                if app.in_use(app.ROOT / "releases"):
                    raise ValueError("Закройте VideoFrameVR на гарнитуре и повторите удаление.")
                player_steam(app, remove=True)
                return change_files(home, pkg, state)
            player_steam(app)
            return "VideoFrameVR · Steam"


def uninstall_detected(home, pkg, state):
    if pkg["kind"] == "videoframevr":
        return video_player(home, pkg, state=state, remove=True)
    if state["source"] == "managed":
        # Older Commander builds may have pinned a different release. The receipt is still
        # constrained to the current, embedded path allowlist and the just rechecked installation.
        record = read_record(receipt(home, pkg))
        return remove_module(home, dict(pkg, sha256=record["sha256"]))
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
            return {"result": uninstall_detected(home, pkg, state)}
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
            if pkg["kind"] == "videoframevr":
                if update:
                    raise ValueError("Обновления устанавливаются в VideoFrameVR.")
                return {"result": video_player(home, pkg, upload=stream)}
            directory = Path(temp) / "bundle"
            directory.mkdir(mode=0o700)
            root = unpack(stream, pkg, directory)
            if update:
                pkg, state = previous_install(home, request, True)
                return {"result": upgrade_module(home, pkg, state, request["title"], root, path)}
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
