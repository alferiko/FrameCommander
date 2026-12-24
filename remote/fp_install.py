"""Deploy a verified FramePort configuration to ONE Frame Commander Quest title.
No prepare/finalize, Steam restart, host-wide fixes or automatic game launches.
"""
import base64
import contextlib
import hashlib
import io
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import types
import zipfile


AGENT_HASH = "9B2891E82B6D1B27A7423340141B4C6E15750D00DD3B2C28A64FB0BAEC9712C7"
ENV = {"FRAMEPORT_SHARE", "FRAMEPORT_OFFLINE", "FRAMEPORT_FEATURES", "FRAMEPORT_FOLDER",
       "ENABLE_VULKAN_FDM_INJECTION_LAYER", "FDM_DEBUG", "FOVE_LEVEL", "VK_INSTANCE_LAYERS",
       "LEPTON_ENV_LIBGL_NOERROR"}
SIDECARS = ("-argv.json", "-settings.json", "-env.json")


def require(ok, message="Данные установки изменились. Обновите список игр."):
    if not ok:
        raise ValueError(message)


def plain(p):
    require(p.resolve() == p and not p.is_symlink(), "Небезопасный путь установки или ссылка.")
    return p


def read(path):
    require(plain(path).is_file() and path.stat().st_size <= 262144)
    return json.loads(path.read_bytes())


def digest(path):
    h = hashlib.sha256()
    with plain(path).open("rb") as f:
        for chunk in iter(lambda: f.read(1024*1024), b""):
            h.update(chunk)
    return h.hexdigest().upper()


def check_idle(*ids):
    ids = {str(n) for n in ids if n}
    if not ids:
        return
    proc = subprocess.run(["podman", "ps", "--format", "{{.Names}}"], capture_output=True, timeout=15, text=True)
    require(proc.returncode == 0, "Не удалось проверить запущенные контейнеры Lepton.")
    busy = "Сначала закройте игру на гарнитуре."
    require(not any("lepton-steamlaunch-"+n in proc.stdout.split() for n in ids), busy)
    for cmd in Path("/proc").glob("[0-9]*/cmdline"):
        try:
            args = cmd.read_bytes().split(b"\0")
        except OSError:
            continue
        if args and b"reaper" in args[0]:
            require(not any(arg.decode(errors="ignore").split("=")[-1] in ids for arg in args), busy)


@contextlib.contextmanager
def game_lock(root):
    # Share the agent's lock even during the interval before Podman starts.
    import fcntl
    lock = plain(root/".launch.lock")
    require(not lock.exists() or (lock.is_file() and lock.stat().st_nlink == 1))
    fd = os.open(lock, os.O_CREAT | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_RDONLY, 0o600)
    try:
        try:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise ValueError("Сначала закройте игру на гарнитуре.") from None
        yield
    finally:
        os.close(fd)


def validate(home, q):
    pkg, name, ident = q["package"], q["folder"], q["id"]
    require(re.fullmatch(r"[1-9][0-9]{0,21}", ident) and re.fullmatch(r"Meta_[a-zA-Z0-9_]{0,32}_"+ident, name))
    require(re.fullmatch(r"[a-zA-Z0-9_]+(?:\.[a-zA-Z0-9_]+)+", pkg) and len(pkg) <= 210)
    root = plain(home/"devkit-game"/name)
    anchor = plain(home/"Applications/quest-frame")/pkg
    runtime = plain(home/".local/share/frameport/agent/frameport_agent.py")
    require(not runtime.exists() or digest(runtime) == AGENT_HASH,
            "Установлена другая версия агента FramePort. Существующий агент не изменён.")
    if q["op"] == "check" and q.get("size"):
        require(shutil.disk_usage(home).free >= q["size"] + (128 << 20),
                "На гарнитуре недостаточно свободного места для установки и временных файлов.")
    receipt = {}
    if q["update"] or q["op"] == "apply":
        receipt = read(root/"fcc-quest.json")
        require(receipt["appId"] == ident and receipt["package"] == pkg and receipt["build"] == q["build"])
        require(plain(root/"base.apk").is_file())
        require(not (root/"assets").exists(), "Сначала исправьте расположение файлов данных игры в библиотеке.")
    fp = receipt.get("framePort") or {}
    if fp:
        require(q["update"] and anchor.is_symlink() and anchor.resolve() == root)
        dep = read(root/"deployment.json")
        require(dep["package"] == pkg and dep["base"] == str(root) and dep["appid"] == fp["appid"])
    else:
        require(not os.path.lexists(anchor), "Эта игра уже установлена через FramePort. Вторая установка не создана.")
        for path in ("launch.sh", "deployment.json", "lepton-app", "lepton-data"):
            require(not os.path.lexists(root/path))
    if q["update"]:
        launch = q["launchId"]
        require(launch.isdigit() and 2**31 <= int(launch) < 2**32, "Дождитесь регистрации игры в Steam.")
        require(read(root.with_name(name+"-settings.json")).get("compat_tool") == ("" if fp else "lepton"))
        require(read(root.with_name(name+"-argv.json")) == (["launch.sh"] if fp else ["base.apk"]))
        if q["op"] == "check":
            check_idle(launch, fp.get("appid"))
    else:
        require(not any(os.path.lexists(root.with_name(name+s)) for s in SIDECARS))
        require(q["op"] == "apply" or not root.exists())
    return root, anchor, runtime, receipt


def verified(stage, q):
    files = q["files"]
    require(files.get("agent.py") == AGENT_HASH and "configuration.json" in files)
    require({p.name for p in stage.iterdir()} == set(files) | ({"game.apk"} if q["update"] and not q.get("configureOnly") else set()))
    for name, sha in files.items():
        require(name in ("configuration.json", "agent.py", "fp_roomscan", "hevc.zip")
                or re.fullmatch(r"[a-zA-Z0-9_-]+\.png", name))
        require(digest(stage/name) == sha, "Загруженные файлы FramePort повреждены.")
    cfg = read(stage/"configuration.json")
    require(set(cfg) <= {"settings", "env", "files", "config_sync", "recipe", "configuration", "configuration_fp",
                         "source_version", "apk_recipe_fp", "flatscreen"})
    require(set(cfg["env"]) <= ENV and all(not re.search(r"[\n\r\x00]", str(v)) for v in cfg["env"].values()),
            "Для этого параметра запуска нужна новая версия Frame Commander.")
    require(cfg["recipe"]["alt"] == q["alternate"] and cfg.get("configuration_fp"))
    require(q["profile"] == "auto" or re.fullmatch(r"[a-f0-9]{64}", q["profile"]))
    require(q["title"].strip() and not re.search(r"[\x00-\x1f]", q["title"]))
    return cfg


def load_agent(stage, runtime, files):
    code = (stage/"agent.py").read_bytes()
    require(hashlib.sha256(code).hexdigest().upper() == AGENT_HASH)
    for name in files:
        if name == "agent.py":
            dest = runtime
        elif name == "fp_roomscan":
            dest = runtime.parents[1]/"bin"/name
        elif name.endswith(".png"):
            dest = runtime.parents[1]/"bin/roomscan-prompts"/name
        else:
            continue
        if plain(dest).exists():
            require(digest(dest) == files[name], "На гарнитуре установлена другая версия компонентов FramePort.")
        else:
            dest.parent.mkdir(parents=True, exist_ok=True)
            temp = stage/("verified-"+name)
            shutil.copyfile(stage/name, temp)
            require(digest(temp) == files[name])
            temp.chmod(0o755 if name == "fp_roomscan" else 0o644)
            os.link(temp, dest)
    module = types.ModuleType("frameport_agent")
    module.__file__ = str(runtime)
    sys.modules[module.__name__] = module
    exec(compile(code, str(runtime), "exec"), module.__dict__)
    require(module.AGENT_VERSION == 131)
    if "hevc.zip" in files:
        data = (stage/"hevc.zip").read_bytes()
        with zipfile.ZipFile(io.BytesIO(data)) as z:
            sha = hashlib.sha256(z.read("manifest.json")).hexdigest()
        module.cmd_install_video_codec(dict(bundle=base64.b64encode(data).decode(), digest=sha))
    return module


def register(root, migrate):
    wrapper, helper, shortcut = DEVKIT_SOURCES
    devkit = types.ModuleType("devkit")
    exec(compile(wrapper, "devkit.py", "exec"), devkit.__dict__)
    output = io.StringIO()
    with contextlib.redirect_stdout(output):
        devkit.run(dict(op="register", name=root.name, entry="launch.sh", runtime="frameport", migrate=migrate),
                   helper, shortcut)
    require("success" in json.loads(output.getvalue()), "Steam не подтвердил регистрацию игры.")


@contextlib.contextmanager
def backups(stage, paths):
    # Only managed files, never a recursive copy of the user's Android data.
    saved = {}
    for p in dict.fromkeys(paths):
        if plain(p).exists():
            require(p.is_file() and p.stat().st_nlink == 1 and p.stat().st_size < 32*1024*1024)
            saved[p] = stage/("backup-"+str(len(saved)))
            shutil.copy2(p, saved[p])
        else:
            saved[p] = None
    recovery = stage/"recovery.json"
    recovery.write_text(json.dumps({str(p): s.name if s else None for p,s in saved.items()}))
    try:
        yield
    except BaseException:
        for p, original in reversed(list(saved.items())):
            if original:
                os.replace(original, p)
            else:
                p.unlink(missing_ok=True)
        if not (stage/"previous-app").exists():
            recovery.unlink()
        raise
    else:
        recovery.unlink()


def save_directory(home, root, pkg, fp, legacy_id=None):
    local = plain(home/".local/share/frame-commander/saves"/pkg)
    compat = home/".local/share/Steam/steamapps/compatdata"
    if fp:
        link = root/"lepton-data"
        require(link.is_symlink())
        dest = link.resolve()
        require(dest == local or dest == plain(compat/str(fp["appid"])))
        return dest
    if legacy_id:
        legacy = plain(compat/legacy_id)
        # Keep using the exact prefix instead of copying/resetting a player's saves.
        if legacy.is_dir():
            return legacy
    return local


# The SSH payload includes the trusted helper. Local tests import from source.
if "ASSET_SOURCE" not in globals():
    ASSET_SOURCE = Path(__file__).with_name("fp_assets.py").read_text(encoding="utf-8")
assets = types.ModuleType("fp_assets")
exec(compile(ASSET_SOURCE, "fp_assets.py", "exec"), assets.__dict__)


LAUNCH_GUARD = r'''# Frame Commander: prepare this title only
python3 -IB "$app_dir/.fcc-sync.py"
# Frame Commander: this Lepton adds the SteamVR paths itself.
if [[ -n "${STEAM_COMPAT_MOUNTS:-}" ]] && command -v steamvr >/dev/null 2>&1 &&
   grep -Fq 'podman_mount_entry "${STEAMVR_PATH}" "${STEAMVR_PATH}"' "$HOME/.local/share/Steam/steamapps/common/Lepton/liblepton/mounting.sh"; then
    IFS=: read -r -a fc_mounts <<< "$STEAM_COMPAT_MOUNTS"
    fc_keep=''
    for fc_dir in "${fc_mounts[@]}"; do
        case "${fc_dir%/}" in
            /opt/steamvr|"$HOME/.config/openvr/config"|"$HOME/.local/share/Steam/logs") continue ;;
        esac
        fc_keep="${fc_keep:+$fc_keep:}$fc_dir"
    done
    export STEAM_COMPAT_MOUNTS="$fc_keep"
    unset fc_mounts fc_dir fc_keep
fi
# End Frame Commander
'''


# Lepton bind-mounts the game directory but cannot follow lepton-data
# outside it. Give this container only its own Commander save directory.
LIBRARY_EXPORT = 'export STEAM_COMPAT_LIBRARY_PATHS="$app_dir"\n'
SAVE_MOUNT = r'''# Frame Commander: mount this game's saves
fc_save="$(realpath -e -- "$app_dir/lepton-data")"
if [[ ! -d "$fc_save" || "$fc_save" == *:* || "$fc_save" != "$HOME/.local/share/frame-commander/saves/@PACKAGE@" ]]; then
    echo "Unexpected Frame Commander save directory" >&2
    exit 1
fi
case ":${STEAM_COMPAT_MOUNTS:-}:" in
    *":$fc_save:"*|*":$fc_save/:"*) ;;
    *) export STEAM_COMPAT_LIBRARY_PATHS="$STEAM_COMPAT_LIBRARY_PATHS:$fc_save" ;;
esac
unset fc_save
'''


# Exact helper shipped by the previous test build. Do not overwrite
# a locally modified script when repairing an existing installation.
PREVIOUS_SYNC = "5DC34B54CE7B6E67ECB5A16C4808225E174F9EAA60020E4A68462F9DB023D4B4"


def check_helper(root):
    target = plain(root/".fcc-sync.py")
    require(not target.exists() or digest(target) in (PREVIOUS_SYNC, hashlib.sha256(
        ASSET_SOURCE.encode("utf-8")).hexdigest().upper()), "Обнаружена другая версия проверки файлов игры.")
    return target


def prepare_launcher(root, stage, receipt):
    path = plain(root/"launch.sh")
    text = path.read_text(encoding="utf-8")
    # Keep FramePort's lock, per-game options, hooks and launcher logic intact.
    guard = 'exec 9>"$app_dir/.launch.lock"; flock -n 9 || '
    require(text.startswith("#!/usr/bin/env bash\n") and text.count(guard) == 1 and
            'export STEAM_COMPAT_INSTALL_PATH="$app_dir/lepton-app"\n' in text,
            "Неизвестный сценарий FramePort. Обновите профиль игры.")
    target = check_helper(root)
    original = text
    if LAUNCH_GUARD not in text:
        require("# Frame Commander: prepare this title only" not in text, "Обновите профиль игры.")
        pos = text.index("\n", text.index(guard)) + 1
        text = text[:pos]+LAUNCH_GUARD+text[pos:]
    # A previous Commander installation may already have the OBB guard.
    # Steam's legacy compatdata directory is mounted by Lepton itself.
    package, fp = receipt["package"], receipt["framePort"]
    require(re.fullmatch(r"[a-zA-Z0-9_]+(?:\.[a-zA-Z0-9_]+)+", package))
    home = root.parent.parent
    data = save_directory(home, root, package, fp)
    if data == home/".local/share/frame-commander/saves"/package:
        mount = SAVE_MOUNT.replace("@PACKAGE@", package)
        if mount not in text:
            require(text.count(LIBRARY_EXPORT) == 1 and "# Frame Commander: mount" not in text,
                    "Не удалось подключить сохранения. Обновите профиль игры.")
            text = text.replace(LIBRARY_EXPORT, LIBRARY_EXPORT+mount)
    changed = assets.sync(root, receipt, legacy=True)
    helper = stage/"sync.py"
    helper.write_bytes(ASSET_SOURCE.encode("utf-8"))
    os.replace(helper, target)
    if text != original:
        launcher = stage/"guarded.sh"
        launcher.write_bytes(text.encode("utf-8"))
        launcher.chmod(0o755)
        os.replace(launcher, path)
    return changed


def repair(q, root, receipt):
    # Reuse an existing installation without downloading, rebuilding or executing its APK.
    fp = receipt.get("framePort")
    check_idle(q["launchId"], fp["appid"])
    stage = Path(tempfile.mkdtemp(dir=root, prefix=".fcc-repair-"))
    try:
        with backups(stage, [root/"launch.sh", root/".fcc-sync.py"]):
            count = prepare_launcher(root, stage, receipt)
    finally:
        if not (stage/"recovery.json").exists():
            shutil.rmtree(stage, ignore_errors=True)
    return {"ok": True, "count": count, "title": receipt["title"]}


def configure(home, q, stage, root, anchor, receipt, cfg, agent, apk):
    pkg, title = q["package"], q["title"]
    fp = receipt.get("framePort") or {}
    lepton, _ = agent.lepton_path()
    require(lepton, "Установите Lepton на гарнитуре в библиотеке Steam.")
    appid = fp.get("appid") or (int(q["launchId"]) if q["update"] else agent.shortcut_appid(f'"{anchor}/launch.sh"', title))
    check_idle(appid, q.get("launchId"))
    data = save_directory(home, root, pkg, fp, q["launchId"] if q["update"] else None)
    data.mkdir(parents=True, exist_ok=True)
    files = plain(data/"external/Android/data"/pkg/"files")
    old = read(root/"deployment.json") if fp else {}
    managed = set(cfg["files"]) | set(old.get("managed_config_files", {})) | set(cfg["config_sync"])
    paths = [root/n for n in ("fcc-quest.json", ".fcc-sync.py", "settings.conf", "settings.conf.previous", "launch.sh", "deployment.json",
                              "deployment.json.tmp", "launch.sh.tmp")]
    paths += [files/n for n in ("framebridge.conf", "framebridge/controller_left.glb", "framebridge/controller_right.glb")]
    if "frame.static_openxr_loader" in cfg["recipe"]["patches"]:
        paths += [data/"external"/n for n in ("fp_openxr_runtime.json", "fp/1/active_runtime.json")]
    for rel in managed:
        require(not rel.startswith("/") and not re.search(r"[:\\\x00]", rel)
                and all(part not in ("", ".", "..") for part in rel.split("/")))
        paths.extend((files/rel, files/(rel+".frameport-config-backup")))
    if not fp:
        paths.append(root/".fcc-assets.json")
        paths.extend(root.with_name(root.name+s) for s in SIDECARS)
    # Hard links expose canonical Lepton filenames without a second 18 GiB copy.
    app = plain(root/"lepton-app")
    work = stage/"lepton-app"
    retain = q.get("configureOnly", False)
    if fp:
        # Reconcile both sides before a full rebuild can replace lepton-app.
        check_helper(root)
        assets.sync(root, receipt, legacy=True)
    if retain:
        require(q["update"] and fp.get("apk") == q["sha256"] and old.get("sha256") == q["sha256"].lower())
        require(plain(app/"game.apk").samefile(apk))
        paths.append(app/"lepton-show-flatscreen")
    else:
        (work/"obb").mkdir(parents=True)
        os.link(apk, work/"game.apk")
    manifest = {}
    for rel in receipt.get("assets", []):
        require(isinstance(rel, str) and Path(rel).name == rel and rel not in (".", "..") and "\\" not in rel)
        src = plain(root/"obb"/rel)
        require(src.is_file() and src.stat().st_size > 0, "Отсутствует файл данных игры. Проверьте папку obb.")
        if not retain:
            os.link(src, work/"obb"/rel)
        manifest[rel] = src.stat().st_size
    anchor.parent.mkdir(parents=True, exist_ok=True)
    old_app = stage/"previous-app"
    old_apk = stage/"previous.apk"
    if q["update"] and not retain:
        os.link(root/"base.apk", old_apk)
    with backups(stage, paths):
        try:
            if not fp:
                (root/"lepton-data").symlink_to(data, target_is_directory=True)
                anchor.symlink_to(root, target_is_directory=True)
            elif not retain:
                app.rename(old_app)
            if not retain:
                work.rename(app)
            prep = dict(base=str(root), anchor=str(root), appid=appid, lepton=lepton)
            args = dict(cfg, package=pkg, title=title, apk_sha256=q["sha256"].lower(), apk_name="game.apk",
                        obb_manifest=manifest, consume_artwork=False)
            result = agent.configure_install(args, prep, 0)
            dep = agent.deployment(pkg)
            require(result["ok"] and dep["configuration_fp"] == cfg["configuration_fp"] and
                    dep["apk_recipe_fp"] == cfg["apk_recipe_fp"] and dep["appid"] == appid and
                    plain(root/"launch.sh").is_file(), "FramePort не подтвердил параметры запуска.")
            if "frame.obb_mount_emul" in cfg["recipe"].get("patches", []):
                for image in agent.cmd_unpack_obb({"package": pkg})["pending"]:
                    agent.cmd_unpack_obb({"package": pkg, "image": image})
            receipt.update(title=title, patched=q["patched"], framePort=dict(
                appid=appid, profile=q["profile"], revision=q["revision"], version=q["version"], apk=q["sha256"],
                configuration=q["files"]["configuration.json"], alternate=q["alternate"]))
            if fp and not retain:
                assets.carry_extras(old_app/"obb", app/"obb", receipt)
            if q["update"] and not retain:
                os.replace(apk, root/"base.apk")
            prepare_launcher(root, stage, receipt)
            saved = stage/"receipt.json"
            saved.write_text(json.dumps(receipt), encoding="utf-8")
            os.replace(saved, root/"fcc-quest.json")
            if not fp:
                register(root, q["update"])
        except BaseException:
            if old_apk.exists():
                os.replace(old_apk, root/"base.apk")
            if not retain and not work.exists() and app.exists():
                app.rename(work)
            if old_app.exists():
                old_app.rename(app)
            if not fp:
                for link, dest in ((anchor, root), (root/"lepton-data", data)):
                    if link.is_symlink() and link.resolve() == dest:
                        link.unlink()
            raise
    return {"ok": True, "configuration": q["files"]["configuration.json"]}


def discard_fresh(root, anchor, stage, receipt, q):
    # Only remove files from our own new, unregistered upload. Keep anything unexpected.
    if (q["update"] or root.resolve() != root or os.path.lexists(anchor) or
            any(os.path.lexists(root.with_name(root.name+s)) for s in SIDECARS) or
            {p.name for p in root.iterdir()} - {"base.apk", "obb", "fcc-quest.json", stage.name, "lepton-shaders"} or
            read(root/"fcc-quest.json").get("framePort")):
        return
    obb = plain(root/"obb")
    if obb.exists():
        entries = list(obb.iterdir())
        if any(not f.is_file() or f.is_symlink() for f in entries) or {p.name for p in entries} != set(receipt.get("assets", [])):
            return
        for item in entries:
            item.unlink()
        obb.rmdir()
    shaders = plain(root/"lepton-shaders")
    if shaders.is_dir() and not any(shaders.iterdir()):
        shaders.rmdir()
    (root/"base.apk").unlink()
    (root/"fcc-quest.json").unlink()


def run(home, q):
    require(q["op"] in ("check", "apply", "repair"))
    root, anchor, runtime, receipt = validate(home, q)
    if q["op"] == "check":
        return {"ok": True}
    if q["op"] == "repair":
        require(q["update"] and receipt.get("framePort"))
        with game_lock(root):
            return repair(q, root, receipt)
    require(re.fullmatch(r"fcc-profile-[a-f0-9]{32}", q["stage"]))
    stage = plain(root/q["stage"])
    try:
        cfg = verified(stage, q)
        apk = stage/"game.apk" if q["update"] and not q.get("configureOnly") else root/"base.apk"
        require(digest(apk) == q["sha256"], "APK повреждён при передаче на гарнитуру.")
        if q["update"]:
            check_idle(q["launchId"], (receipt.get("framePort") or {}).get("appid"))
        agent = load_agent(stage, runtime, q["files"])
        with game_lock(root) if receipt.get("framePort") else contextlib.nullcontext():
            return configure(home, q, stage, root, anchor, receipt, cfg, agent, apk)
    except Exception:
        if (stage/"recovery.json").exists():
            raise RuntimeError("Не удалось завершить восстановление. Резервные файлы оставлены в "+str(stage))
        with contextlib.suppress(OSError, ValueError):
            discard_fresh(root, anchor, stage, receipt, q)
        raise
    finally:
        if stage.resolve() == stage and not (stage/"recovery.json").exists():
            shutil.rmtree(stage, ignore_errors=True)
            if not q["update"]:
                with contextlib.suppress(OSError):
                    root.rmdir()


if __name__ == "__main__":
    try:
        with contextlib.redirect_stdout(io.StringIO()):
            answer = run(Path.home(), json.loads(base64.b64decode(sys.argv[1])))
        print(json.dumps(answer))
    except Exception as exc:
        print(json.dumps({"error": "FramePort · "+str(exc)[:360]}))
