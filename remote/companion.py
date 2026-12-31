"""Manage the bundled Steam Frame overlay for the SSH user."""
import base64
from contextlib import contextmanager
import errno
import gzip
import hashlib
import io
import json
import os
from pathlib import Path
import platform
import re
import stat
import subprocess
import sys
import tarfile
import tempfile
import time
import zlib

UNIT = "frame-commander-companion"
VERSION_NAME = r"[a-f0-9]{64}(?:-[a-f0-9]{32})?"
FILES = {
    "companion", "companion.vrmanifest", "libopenvr_api.so", "run-test",
    "licenses/Inter.txt", "licenses/OpenVR.txt", "ui/icon.png", "ui/type.bin",
    "modules/catalog.json", "modules/LICENSE", "modules/recipes.py", "modules/service.py",
    "modules/devkit.py", "modules/devkit_utils.py", "licenses/VALVE-LICENSE.txt",
    "modules/community.py", "modules/community_inventory.py",
    "engine/capture.py", "engine/mirror.py", "licenses/FrameCommander-LICENSE.txt",
    *(f"fit/{page}{suffix}.tga" for page in ("angles", "arm", "placement", "marks")
      for suffix in ("", "_en", "_de")),
}


class Failure(Exception):
    pass


def command(tool, *args):
    runtime = f"/run/user/{os.getuid()}"
    env = dict(os.environ, XDG_RUNTIME_DIR=runtime, DBUS_SESSION_BUS_ADDRESS="unix:path=" + runtime + "/bus")
    try:
        return subprocess.run(["/usr/bin/" + tool, *args], env=env, timeout=4,
                              stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                              stderr=subprocess.DEVNULL).returncode
    except (OSError, subprocess.TimeoutExpired):
        return -1


def service():
    return command("systemctl", "--user", "is-active", "--quiet", UNIT + ".service")


def supported(home):
    if sys.platform != "linux" or not os.getuid() or platform.machine() not in ("arm64", "aarch64"):
        return False
    release = platform.freedesktop_os_release()
    return (release.get("ID") == "steamos" and release.get("VARIANT_ID", "vr") == "vr"
            and home.is_absolute() and home.is_dir() and home.stat().st_uid == os.getuid()
            and all(os.access("/usr/bin/" + tool, os.X_OK) for tool in ("systemd-run", "pgrep")))


def check(path, directory=True, optional=False):
    try:
        info = path.lstat()
    except FileNotFoundError:
        if optional:
            return False
        raise Failure("conflict")
    valid = stat.S_ISDIR(info.st_mode) if directory else stat.S_ISREG(info.st_mode) and info.st_nlink == 1
    if not valid or info.st_uid != os.getuid() or info.st_mode & 0o022:
        raise Failure("conflict")
    return True


def deployment(root):
    for folder in (root.parent.parent, root.parent, root):
        if not check(folder, optional=True):
            return None
    current = root / "current"
    if not os.path.lexists(current) and check(root / "uninstalled", directory=False, optional=True):
        return None
    if current.is_symlink():
        check(root / "versions")
        current = root / current.readlink()
        if current.parent != root / "versions" or not re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9._-]*", current.name):
            raise Failure("conflict")
    check(current)
    check(current / "companion", directory=False)
    if not os.access(current / "companion", os.X_OK):
        raise Failure("conflict")
    return current


def unpack(home, request, stage):
    token, digest = request.get("token"), request.get("sha256")
    if not (isinstance(token, str) and re.fullmatch(r"[0-9a-f]{32}", token)
            and isinstance(digest, str) and re.fullmatch(r"[0-9a-fA-F]{64}", digest)):
        raise Failure("invalid")
    # Read once. Even if the upload is replaced, unpack only the bytes hashed here.
    source = home / (".fc-companion-" + token + ".tgz")
    with os.fdopen(os.open(source, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), "rb") as stream:
        info = os.fstat(stream.fileno())
        if not stat.S_ISREG(info.st_mode) or info.st_uid != os.getuid() or info.st_nlink != 1:
            raise Failure("package")
        data = stream.read((8 << 20) + 1)
    if len(data) > 8 << 20 or hashlib.sha256(data).hexdigest() != digest.lower():
        raise Failure("package")
    with gzip.GzipFile(fileobj=io.BytesIO(data)) as compressed:
        data = compressed.read((16 << 20) + 1)
    if len(data) > 16 << 20:
        raise Failure("package")

    version = stage / "versions" / digest.lower()
    version.mkdir(parents=True)
    missing = FILES.copy()
    with tarfile.open(fileobj=io.BytesIO(data), mode="r:") as archive:
        for item in archive:
            name = item.name.removeprefix("./")
            if item.isdir() and name in (".", "licenses", "ui", "modules", "fit", "engine"):
                continue
            if name not in missing or not item.isfile() or item.issparse() or not 0 < item.size <= 16 << 20:
                raise Failure("package")
            missing.remove(name)
            target = version / name
            target.parent.mkdir(exist_ok=True)
            with archive.extractfile(item) as src, target.open("xb") as dst:
                dst.write(src.read())
            target.chmod(0o700 if name in ("companion", "run-test") else 0o600)
    if missing:
        raise Failure("package")
    if request.get("release") is not None:
        release_tuple(request["release"])
        (version / "commander.version").write_text(request["release"])
    # Keep the original manual entry point and let the user service follow
    # current/run-test across atomic upgrades. Never invoke an old root script.
    (stage / "run-test").symlink_to("current/run-test")
    (stage / "link").mkdir()
    (stage / "current").symlink_to(version.relative_to(stage))


def select_fresh_version(root, stage, token):
    # A previous update or a folder with user data may occupy the desired name.
    link = stage / "current"
    relative = link.readlink()
    if os.path.lexists(root / relative):
        fresh = relative.with_name(relative.name + "-" + token)
        if os.path.lexists(root / fresh):
            raise Failure("conflict")
        link.unlink()
        link.symlink_to(fresh)
        (stage / relative).rename(stage / fresh)


@contextmanager
def locked_directory(path):
    fd = os.open(path, os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC)
    try:
        exclusive(fd)
        yield
    finally:
        os.close(fd)


def reinstall(root, stage, token):
    # Only reuse a data directory explicitly left by our uninstaller.
    with locked_directory(root):
        if deployment(root) is not None or os.path.lexists(root / "run-test"):
            raise Failure("conflict")
        check(root / "versions")
        check(root / "link", optional=True)
        select_fresh_version(root, stage, token)
        publish(root, None, stage, False)
        (stage / "run-test").rename(root / "run-test")
        (root / "uninstalled").unlink()


def install(home, request, root, inbox):
    root.parent.mkdir(parents=True, exist_ok=True)
    # Publish the entire directory at once, leaving existing installations alone.
    with tempfile.TemporaryDirectory(dir=root.parent, prefix=".fc-companion-") as tmp:
        stage = Path(tmp)
        unpack(home, request, stage)
        inbox.mkdir(parents=True, exist_ok=True)
        if os.path.lexists(root):
            reinstall(root, stage, request["token"])
        else:
            stage.rename(root)


def release_tuple(value):
    if not isinstance(value, str) or not re.fullmatch(r"[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}", value):
        raise Failure("invalid")
    return tuple(map(int, value.split(".")))


def installed_release(current):
    if not current:
        return ""
    marker = current / "commander.version"
    if not check(marker, directory=False, optional=True):
        return ""  # Managed preview builds predate this marker.
    if marker.stat().st_size > 32:
        raise Failure("conflict")
    value = marker.read_text().strip()
    release_tuple(value)
    return value


def managed(root, current):
    return bool(current and (root / "current").is_symlink()
                and re.fullmatch(VERSION_NAME, current.name))


# BEGIN shared signed catalog reader (also built into the panel's module worker).
CATALOG_LIMIT = 4 << 20


def dated_revision(body):
    from datetime import datetime

    revision = body["revision"]
    published = body["published"]
    if (type(revision) is not int or not 1000010101 <= revision <= 9999123199 or revision % 100 == 0
            or type(body["catalog"]["revision"]) is not int or body["catalog"]["revision"] != revision
            or not re.fullmatch(r"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,7})?(?:Z|\+00:00)", published)):
        raise ValueError("catalog date")
    day = datetime.fromisoformat(published.replace("Z", "+00:00")).date()
    if revision // 100 != day.year * 10000 + day.month * 100 + day.day:
        raise ValueError("catalog date")
    return revision


def read_catalog_file(path):
    with os.fdopen(os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), "rb") as stream:
        info = os.fstat(stream.fileno())
        if not stat.S_ISREG(info.st_mode) or info.st_uid != os.getuid() or info.st_nlink != 1:
            raise ValueError("catalog file")
        data = stream.read(CATALOG_LIMIT + 1)
    if not 0 < len(data) <= CATALOG_LIMIT:
        raise ValueError("catalog size")
    return data


def verify_catalog(data, release):
    # The public key and the compatible engine come from the deployment, never the download.
    engine, minimum, key = release
    packet = json.loads(data.decode("utf-8"))
    if not isinstance(packet, dict) or packet.keys() != {"payload", "signature"}:
        raise ValueError("catalog envelope")
    payload = base64.b64decode(packet["payload"], validate=True)
    signature = base64.b64decode(packet["signature"], validate=True)
    with tempfile.TemporaryDirectory(prefix="fc-verify-") as work:
        pub, sig = Path(work) / "key", Path(work) / "sig"
        pub.write_bytes(base64.b64decode(key, validate=True))
        sig.write_bytes(signature)
        result = subprocess.run(
            ["/usr/bin/openssl", "dgst", "-sha256", "-verify", str(pub), "-signature", str(sig)],
            input=payload, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=5,
            env={"LC_ALL": "C", "OPENSSL_CONF": "/dev/null"})
    if result.returncode:
        raise ValueError("catalog signature")
    body = json.loads(payload.decode("utf-8"))
    revision = dated_revision(body)
    if (type(body["schema"]) is not int or body["schema"] != 1
            or type(body["engine"]) is not int or body["engine"] != engine
            or revision <= minimum):
        raise ValueError("catalog version")
    entries = body["companion"]
    if not isinstance(entries, list) or not entries:
        raise ValueError("companion catalog")
    folders, repos = set(), set()
    for entry in entries:
        pkg = entry["package"]
        repo, folder = entry["repo"], pkg["folder"]
        if (not re.fullmatch(r"[a-zA-Z0-9._-]+/[a-zA-Z0-9._-]+", repo)
                or not re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9._+-]*", folder)
                or folder.lower() in folders or repo.lower() in repos or pkg.get("removalOnly")
                or not isinstance(pkg["kind"], str) or pkg["kind"].startswith("wizard")
                or not re.fullmatch("[0-9a-f]{64}", pkg["sha256"])
                or type(pkg["bytes"]) is not int or not 0 < pkg["bytes"] <= 300 << 20
                or not isinstance(pkg["uninstall"], dict)):
            raise ValueError("module package")
        folders.add(folder.lower())
        repos.add(repo.lower())
        for labels in (entry, entry["en"], entry["de"]):
            if any(not isinstance(labels[field], str) for field in
                   ("name", "summary", "guide", "category", "notice")):
                raise ValueError("module labels")
    return revision, entries


CATALOG_ERRORS = (KeyError, TypeError, ValueError, RecursionError, OSError, subprocess.SubprocessError)
# END shared signed catalog reader.


def catalog_support(root, current):
    if not managed(root, current) or not os.access("/usr/bin/openssl", os.X_OK):
        return None
    # Inspect the inert marker only. Never import or execute the installed worker over SSH.
    try:
        check(current / "modules")
        worker = current / "modules/service.py"
        check(worker, directory=False)
        with worker.open("rb") as stream:
            marker = re.search(rb'^CATALOG_RELEASE = \(1, ([1-9][0-9]{0,15}), "([A-Za-z0-9+/=]{64,4096})"\)$',
                               stream.read(8192), re.M)
        if marker:
            return 1, int(marker[1]), marker[2].decode("ascii")
    except (Failure, OSError):
        pass
    return None


def catalog_state(root, release):
    if not release:
        return {}
    engine, minimum, _ = release
    try:
        data = read_catalog_file(root / "catalog.json")
        revision, _ = verify_catalog(data, release)
        digest = hashlib.sha256(data).hexdigest()
    except CATALOG_ERRORS:
        revision, digest = minimum, ""
    return dict(catalogEngine=engine, catalogBase=minimum, catalogRevision=revision, catalogDigest=digest)


def sync_catalog(home, root, current, request):
    release = catalog_support(root, current)
    if not release:
        raise Failure("unsupported")
    target, rollback = request.get("expectedRevision"), request.get("rollback")
    token, digest = request.get("token"), request.get("sha256")
    if type(target) is not int or type(rollback) is not bool or target < release[1]:
        raise Failure("invalid")
    if target == release[1]:
        if not rollback or token or digest:
            raise Failure("invalid")
        data = None
    else:
        if not (isinstance(token, str) and re.fullmatch("[0-9a-f]{32}", token)
                and isinstance(digest, str) and re.fullmatch("[0-9a-fA-F]{64}", digest)):
            raise Failure("invalid")
        try:
            data = read_catalog_file(home / (".fc-catalog-" + token + ".json"))
            if hashlib.sha256(data).hexdigest() != digest.lower() or verify_catalog(data, release)[0] != target:
                raise Failure("package")
        except CATALOG_ERRORS:
            raise Failure("package") from None

    # Serialize with deployment swaps, installations and other PCs. A rollback is only
    # valid for the exact revision the sender observed, never an intervening update.
    fd = os.open(root, os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC)
    try:
        exclusive(fd)
        if deployment(root) != current or current.name != request.get("previous"):
            raise Failure("conflict")
        state = catalog_state(root, release)
        previous = state["catalogRevision"]
        if (previous != request.get("previousRevision") or state["catalogDigest"] != request.get("previousDigest")
                or target == previous or (target < previous) != rollback):
            raise Failure("conflict")
        lock = os.open(home, os.O_RDONLY | os.O_DIRECTORY | os.O_CLOEXEC)
        try:
            exclusive(lock)
            path = root / "catalog.json"
            check(path, directory=False, optional=True)
            if data is None:
                path.unlink()
            else:
                with tempfile.TemporaryDirectory(dir=root, prefix=".catalog-") as work:
                    staged = Path(work) / "catalog.json"
                    with staged.open("xb") as stream:
                        staged.chmod(0o600)
                        stream.write(data)
                        stream.flush()
                        os.fsync(stream.fileno())
                    staged.replace(path)
        finally:
            os.close(lock)
        return dict(state, catalogRevision=target, catalogDigest=digest.lower() if data else "")
    finally:
        os.close(fd)


def idle_panel(root):
    # The panel writes this every four seconds. Never infer idle from silence.
    path = root / "session.status"
    if not check(path, directory=False, optional=True):
        return None
    info = path.stat()
    if info.st_size > 4096 or not 0 <= time.time() - info.st_mtime <= 10:
        return None
    fields = path.read_bytes().split()
    if fields[:1] != [b"ok"] or b"recording=0" not in fields or b"busy=0" not in fields:
        return None
    if b"handoff=1" not in fields:
        return 0  # Old builds keep running from their original, immutable directory.
    for field in fields:
        if re.fullmatch(rb"pid=[1-9][0-9]{0,9}", field):
            return int(field[4:])
    return None


def handoff(root, pid, token):
    # The VR loop checks busy again immediately before accepting. A rename
    # claims this exact request, so cancellation and acceptance cannot both win.
    request, accepted = root / "update.request", root / "update.accepted"
    content = f"{pid} {token}".encode("ascii")
    for path in (request, accepted):
        if check(path, directory=False, optional=True):
            path.unlink()
    with tempfile.NamedTemporaryFile(dir=root, delete=False) as tmp:
        tmp.write(content)
    os.replace(tmp.name, request)
    try:
        until = time.monotonic() + 2.5
        while request.exists() and time.monotonic() < until:
            time.sleep(0.1)
    finally:
        request.unlink(missing_ok=True)
    if not check(accepted, directory=False, optional=True):
        return False
    matches = accepted.stat().st_size == len(content) and accepted.read_bytes() == content
    accepted.unlink()
    if not matches:
        return False
    until = time.monotonic() + 6
    while time.monotonic() < until:
        if service() in (3, 4):
            return True
        time.sleep(0.2)
    return False


def exclusive(fd):
    import fcntl

    try:
        fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except BlockingIOError:
        raise Failure("busy") from None


def publish(root, current, stage, running_legacy):
    # For stopped panels take the same lock held by the native overlay.
    lock = root / "overlay.lock"
    check(lock, directory=False, optional=True)
    fd = os.open(lock, os.O_CREAT | os.O_WRONLY | os.O_CLOEXEC | os.O_NOFOLLOW | os.O_NONBLOCK, 0o600)
    with os.fdopen(fd, "wb") as stream:
        if not running_legacy:
            exclusive(stream)
            if service() not in (3, 4):
                raise Failure("busy")
        elif idle_panel(root) != 0:
            raise Failure("busy")
        if deployment(root) != current:
            raise Failure("conflict")
        link = stage / "current"
        relative = link.readlink()
        if not running_legacy and service() not in (3, 4):
            raise Failure("busy")
        (stage / relative).rename(root / relative)
        link.replace(root / "current")
        return root / relative


def update(home, request, root, current, running):
    automatic = request["action"] == "autoupdate"
    if running and not automatic:
        raise Failure("busy")
    # Serialize PC updaters separately from the overlay lifetime lock. Prepare
    # and verify all files before asking a running panel to relinquish that lock.
    fd = os.open(root, os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC)
    try:
        exclusive(fd)
        if (not (root / "current").is_symlink() or deployment(root) != current
                or current.name != request.get("previous")):
            raise Failure("conflict")
        release = installed_release(current)
        if automatic:
            target = release_tuple(request.get("release"))
            if (not managed(root, current) or (release and release_tuple(release) >= target)
                    or current.name.partition("-")[0] == str(request.get("sha256")).lower()):
                return current, running, False, False
        if not automatic and release and release_tuple(release) > release_tuple(request.get("release")):
            raise Failure("conflict")
        if running and idle_panel(root) is None:
            raise Failure("busy")
        with tempfile.TemporaryDirectory(dir=root, prefix=".update-") as tmp:
            stage = Path(tmp)
            unpack(home, request, stage)
            link = stage / "current"
            relative = link.readlink()
            if current == root / relative:
                return current, running, False, False
            select_fresh_version(root, stage, request["token"])
            resume = None
            if running:
                pid = idle_panel(root)
                if pid is None:
                    raise Failure("busy")
                if pid:
                    resume = vr_session()
                    if not resume or not handoff(root, pid, request["token"]):
                        raise Failure("busy")
            legacy = running and not resume
            try:
                selected = publish(root, current, stage, legacy)
            except (Failure, OSError):
                if resume and deployment(root) == current and vr_session() == resume and service() in (3, 4):
                    start(root, current)
                raise
            if resume:
                if vr_session() != resume:
                    return selected, None, False, False
                try:
                    running = start(root, selected)
                except (Failure, OSError):
                    running = False
                if running is False and service() in (3, 4) and deployment(root) == selected:
                    # Restore the previous target atomically, without touching user data.
                    link.symlink_to(current.relative_to(root))
                    link.replace(root / "current")
                    running = start(root, current) if vr_session() == resume else None
                    return current, running, False, True
            return selected, running, legacy, False
    finally:
        os.close(fd)


# A separate user service watches for SteamVR. The overlay itself remains a
# transient unit with Restart=no so Quit really ends it for this VR session.
WATCHER = UNIT + "-start.service"
WATCH_UNIT = f"""[Unit]
Description=Start Frame Commander Companion once per SteamVR session
ConditionPathExists=%h/.local/share/{UNIT}/current/companion

[Service]
Type=exec
ExecStart=/usr/bin/python3 -I -B %h/.local/share/{UNIT}/current/run-test --watch
Restart=on-failure
RestartSec=20
UMask=0077

[Install]
WantedBy=default.target
"""


def watcher_path(home, create=False):
    folder = home
    for name in (".config", "systemd", "user"):
        folder /= name
        if create:
            folder.mkdir(mode=0o700, exist_ok=True)
        check(folder)
    return folder / WATCHER


def watcher_active(home):
    try:
        path = watcher_path(home)
        return (check(path, directory=False) and path.read_bytes() == WATCH_UNIT.encode()
                and command("systemctl", "--user", "is-active", "--quiet", WATCHER) == 0)
    except (Failure, OSError):
        return False


def enable_watcher(home, current):
    # This is optional. A read-only config, a conflicting user unit, or a
    # missing user manager must leave manual start and PC fallback available.
    try:
        check(current / "run-test", directory=False)
        # A previous package may still contain the original shell-only launcher.
        if not (current / "run-test").read_bytes().startswith(b"#!/usr/bin/python3 -I\n"):
            return
        path = watcher_path(home, create=True)
        if check(path, directory=False, optional=True):
            if path.read_bytes() != WATCH_UNIT.encode():
                return
        else:
            with path.open("xb") as stream:
                stream.write(WATCH_UNIT.encode())
        # enable reloads the user manager before starting the watcher.
        command("systemctl", "--user", "enable", "--now", WATCHER)
    except (Failure, OSError):
        return


def watcher_files(home):
    # The watcher is optional. Do not stop a different unit with the same name.
    folder = home
    for name in (".config", "systemd", "user"):
        folder /= name
        if not check(folder, optional=True):
            return None, None
    path = folder / WATCHER
    enabled = folder / "default.target.wants" / WATCHER
    has_unit = check(path, directory=False, optional=True)
    if has_unit and (path.stat().st_size != len(WATCH_UNIT) or path.read_bytes() != WATCH_UNIT.encode()):
        raise Failure("conflict")
    if check(enabled.parent, optional=True) and os.path.lexists(enabled):
        if not has_unit or not enabled.is_symlink() or enabled.readlink() not in (path, Path("..") / WATCHER):
            raise Failure("conflict")
    else:
        enabled = None
    return path if has_unit else None, enabled


# Early previews installed one shared shell launcher in the root. Recognize
# only the original bytes, never execute a script found at this path.
LEGACY_LAUNCHER = "daaa55b229ae4f14271b5df1db00ace95debf0f46270f12d33a52788352bdb4e"
LEGACY_MANIFEST = "cd7f82a264a03fe242a0cfa6d07d02827741a2ad42ca322b24690f04444b8bdc"


def check_launcher(path):
    if path.is_symlink():
        if path.readlink() == Path("current/run-test"):
            return
    elif (check(path, directory=False) and path.stat().st_size == 525
          and hashlib.sha256(path.read_bytes()).hexdigest() == LEGACY_LAUNCHER):
        return
    raise Failure("conflict")


def package_present(version):
    manifest = version / "companion.vrmanifest"
    if not (check(version / "companion", directory=False, optional=True)
            and check(manifest, directory=False, optional=True)):
        return False
    if check(version / "run-test", directory=False, optional=True):
        return True
    # The first packages predate per-version launchers.
    return (manifest.stat().st_size == 253
            and hashlib.sha256(manifest.read_bytes()).hexdigest() == LEGACY_MANIFEST
            and check(version / "libopenvr_api.so", directory=False, optional=True))


def removal_files(root, current):
    # Only named package files. Never recursively remove a tree that may also
    # contain custom recording folders, incomplete captures, settings or mods.
    files, folders = [], []
    for version in (root / "versions").iterdir():
        if not re.fullmatch(VERSION_NAME, version.name):
            continue
        check(version)
        if not package_present(version):
            if version == current:
                raise Failure("conflict")
            continue
        for name in ("engine", "fit", "licenses", "modules", "ui"):
            if check(version / name, optional=True):
                folders.append(version / name)
        for name in sorted(FILES | {"commander.version"}):
            if check(version / name, directory=False, optional=True):
                files.append(version / name)
        folders.append(version)
    for name in ("session.status", "autostart.session", "list.result", "install.result",
                 "remove.result", "update.request", "update.accepted", "catalog.json"):
        if check(root / name, directory=False, optional=True):
            files.append(root / name)
    return files, folders


def uninstall(home, request, root, current, running):
    with locked_directory(root):
        launcher = root / "run-test"
        if (not managed(root, current) or current.name != request.get("previous")
                or deployment(root) != current):
            raise Failure("conflict")
        check_launcher(launcher)
        unit, enabled = watcher_files(home)
        marker = root / "uninstalled"
        check(marker, directory=False, optional=True)
        lock = root / "overlay.lock"
        check(lock, directory=False, optional=True)
        if running:
            pid = idle_panel(root)
            if pid is None:
                raise Failure("busy")
            if not pid:
                raise Failure("exit")
            if not handoff(root, pid, os.urandom(16).hex()):
                raise Failure("busy")
        # No other PC may publish a build or change the catalog while the
        # overlay is closed. Also exclude native startups and module installs.
        fd = os.open(lock, os.O_CREAT | os.O_WRONLY | os.O_CLOEXEC | os.O_NOFOLLOW | os.O_NONBLOCK, 0o600)
        with os.fdopen(fd, "wb") as stream, locked_directory(home):
            exclusive(stream)
            if service() not in (3, 4):
                raise Failure("busy")
            files, folders = removal_files(root, current)
            if unit:
                active = command("systemctl", "--user", "is-active", "--quiet", WATCHER)
                if active not in (0, 3, 4) or (active == 0 and command("systemctl", "--user", "stop", WATCHER)):
                    raise Failure("busy")
            if service() not in (3, 4):
                raise Failure("busy")
            if deployment(root) != current or watcher_files(home) != (unit, enabled):
                raise Failure("conflict")
            check_launcher(launcher)
            marker.touch(mode=0o600, exist_ok=True)
            if enabled:
                enabled.unlink()
            if unit:
                unit.unlink()
                command("systemctl", "--user", "daemon-reload")
            (root / "current").unlink()
            launcher.unlink()
            for path in files:
                path.unlink(missing_ok=True)
            for path in folders:
                try:
                    path.rmdir()
                except OSError as err:
                    if err.errno not in (errno.ENOTEMPTY, errno.EEXIST):
                        raise


def vr_session():
    # Keep the token identical to current/run-test. A PC launch just before
    # the watcher starts must also count, even if the user immediately quits.
    try:
        pid = int(subprocess.check_output(
            ["/usr/bin/pgrep", "-n", "-u", str(os.getuid()), "-x", "vrserver"],
            stdin=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=4))
        fields = Path(f"/proc/{pid}/stat").read_bytes().rsplit(b") ", 1)[1].split()
        boot = Path("/proc/sys/kernel/random/boot_id").read_text().strip()
        return f"{boot}:{pid}:{int(fields[19])}"
    except (OSError, ValueError, IndexError, subprocess.SubprocessError):
        return None


def already_started(root):
    marker = root / "autostart.session"
    if not check(marker, directory=False, optional=True):
        return False
    return marker.read_text() == vr_session()


def start(root, current, show_dashboard=False):
    key = vr_session()
    if not key or command("pgrep", "-u", str(os.getuid()), "-x", "vrcompositor") != 0:
        return None  # VR is not ready yet. No launch was attempted.
    check(root / "link", optional=True)
    check(current / "modules")
    for name in ("libopenvr_api.so", "modules/service.py", "modules/recipes.py"):
        check(current / name, directory=False)
    for name in ("session.status", "overlay.lock", "list.result", "install.result"):
        check(root / name, directory=False, optional=True)
    options = []
    # Only an explicit launch from Commander opens the dashboard. The legacy
    # package has no recorder or command-line switch and remains startable.
    if check(current / "engine", optional=True):
        for name in ("engine/capture.py", "engine/mirror.py"):
            check(current / name, directory=False)
        if show_dashboard:
            options.append("--show-dashboard")
    with tempfile.NamedTemporaryFile(dir=root, mode="w", delete=False) as marker:
        marker.write(key)
    os.replace(marker.name, root / "autostart.session")
    # An explicit PC launch never executes a pre-existing root script.
    command("systemd-run", "--user", "--collect", "--unit=" + UNIT, "--property=Type=exec",
            "--property=Restart=no", "--working-directory=" + str(current), "--", str(current / "companion"), *options)
    time.sleep(1)
    return service() == 0


def handle(request):
    if not isinstance(request, dict) or request.get("action") not in ("status", "install", "update", "autoupdate", "start", "autostart", "catalog", "uninstall"):
        raise Failure("invalid")
    action = request["action"]
    home = Path(os.environ.get("HOME", ""))
    state = service() if supported(home) else -1
    if state not in (0, 3, 4):
        if action == "status":
            return dict(installed=False, running=False, supported=False)
        raise Failure("unsupported")
    root = home / ".local/share" / UNIT
    current = deployment(root)
    running = state == 0
    if running and not current:
        raise Failure("conflict")
    if action in ("start", "update", "autoupdate", "autostart", "catalog", "uninstall") and not current:
        raise Failure("missing")
    if action == "uninstall":
        uninstall(home, request, root, current, running)
        return dict(installed=False, running=False, managed=False, supported=True, version="")
    if action == "catalog":
        return sync_catalog(home, root, current, request)
    if action == "autostart":
        # A concurrent update must not turn a background check into a launch of another build.
        digest = request.get("sha256")
        if not (isinstance(digest, str) and re.fullmatch(r"[a-fA-F0-9]{64}", digest)
                and current.name.partition("-")[0] == digest.lower()):
            raise Failure("conflict")
    disabled = current is not None and os.path.lexists(root / "autostart.disabled")
    headset_auto = bool(current and not disabled and watcher_active(home))
    skip = action == "autostart" and (disabled or headset_auto or already_started(root))
    configure = action == "update" or (action == "install" and not current)
    updated = pending = rolled_back = deferred = False
    if action in ("update", "autoupdate"):
        previous = current
        try:
            current, running, pending, rolled_back = update(home, request, root, current, running)
            updated = current != previous
        except Failure as err:
            if action != "autoupdate" or str(err) != "busy":
                raise
            deferred = True
    elif action == "status" and running:
        deferred = idle_panel(root) is None
    if not running and not skip and (action in ("start", "autostart") or (action == "install" and not current)):
        inbox = home / "Downloads/FrameCommander"
        check(inbox.parent, optional=True)
        check(inbox, optional=True)
        if not current:
            install(home, request, root, inbox)
            current = deployment(root)
            # Uninstall preserves the user's headset autostart preference.
            disabled = os.path.lexists(root / "autostart.disabled")
        running = start(root, current, show_dashboard=action == "start")
    if configure:
        enable_watcher(home, current)
        headset_auto = not disabled and watcher_active(home)
    return dict(installed=current is not None, running=bool(running), waitingForVR=running is None, supported=True,
                headsetAutostart=headset_auto,
                autostartDisabled=disabled, skipped=skip,
                managed=managed(root, current), release=installed_release(current),
                updated=updated, pendingRestart=pending, deferred=deferred, rolledBack=rolled_back,
                version=current.name if current else "",
                **catalog_state(root, catalog_support(root, current)))


if __name__ == "__main__":
    os.umask(0o077)
    try:
        result = handle(json.loads(base64.b64decode(sys.argv[1], validate=True)))
    except Failure as err:
        result = {"error": "companion." + str(err)}
    except (tarfile.TarError, gzip.BadGzipFile, zlib.error, EOFError):
        result = {"error": "companion.package"}
    except (ValueError, IndexError):
        result = {"error": "companion.invalid"}
    except OSError:
        result = {"error": "companion.io"}
    print(json.dumps(result))
