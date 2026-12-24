"""Reconcile one game's OBB hard links after atomic file replacements.

Installed beside launch.sh. No SSH, Steam, or Commander process is needed.
Keep user mods separate from purchased assets and their deployment manifest.
"""
import json
import os
from pathlib import Path
import shutil
import tempfile


def regular(p):
    if p.is_symlink() or p.resolve() != p or not p.is_file():
        raise ValueError(f"Missing or unsafe FramePort file: {p.name}")
    return p


def stamp(p):
    st = regular(p).stat()
    if not st.st_size:
        raise ValueError(f"Empty FramePort asset: {p.name}")
    # Replacing the other hard link changes ctime even when our data is intact.
    return [st.st_dev, st.st_ino, st.st_size, st.st_mtime_ns]


MODS = "/mods"  # not a valid single filename in a store receipt
LIMIT = 8 << 20


def mod_name(name):
    return bool(name and not name.startswith(".") and "\\" not in name
                and not name.lower().endswith((".part", ".tmp", ".crdownload")))


def extras(folder, purchased, *, preserve=False):
    """Walk only loose files, never the contents of unpacked store images."""
    if not os.path.lexists(folder):
        return
    if folder.resolve() != folder or folder.is_symlink() or not folder.is_dir():
        raise ValueError(f"Unsafe OBB folder: {folder.name}")
    pending = [folder]
    while pending:
        parent = pending.pop()
        if parent.resolve() != parent or parent.is_symlink():
            raise ValueError("Unsafe mod directory")
        for item in parent.iterdir():
            if parent == folder and item.name in purchased:
                continue
            if not preserve and not mod_name(item.name):
                continue
            if item.is_symlink():
                raise ValueError(f"Unexpected link in OBB folder: {item.name}")
            if item.is_dir():
                pending.append(item)
            elif item.is_file():
                yield item.relative_to(folder).as_posix()
            else:
                raise ValueError(f"Unsupported mod file: {item.name}")


def carry_extras(old, new, receipt):
    # A full profile rebuild replaces lepton-app. Preserve files added on
    # either side, including user data which was never managed by Commander.
    for name in extras(old, set(receipt.get("assets", [])), preserve=True):
        src, dst = regular(old/name), new/name
        if dst.resolve() != dst or os.path.lexists(dst):
            raise ValueError(f"Cannot safely carry over mod: {name}")
        dst.parent.mkdir(parents=True, exist_ok=True)
        os.link(src, dst)


def plan_mods(folder, target, purchased, tracked, pairs):
    if not isinstance(tracked, dict):
        raise ValueError("Invalid mod index")
    current = {}
    seen = set(extras(folder, purchased))
    for name in sorted(seen | tracked.keys()):
        parts = name.split("/")
        if parts[0] in purchased or not all(mod_name(p) for p in parts):
            raise ValueError("Invalid mod path")
        a, b = folder/name, target/name
        if a.resolve() != a or b.resolve() != b or a.is_symlink() or b.is_symlink():
            raise ValueError(f"Unsafe mod path: {name}")
        old = tracked.get(name)
        if name not in seen:
            if os.path.lexists(a):
                raise ValueError(f"Mod changed during synchronization: {name}")
            if os.path.lexists(b):
                if stamp(b) != old:
                    raise ValueError(f"Mod removed from obb but changed in Lepton: {name}")
                # Keep the last link recoverable outside Lepton's active tree.
                pairs.append((a, b, None, old, name))
            continue
        left = stamp(a)
        if not os.path.lexists(b):
            if a.stat().st_nlink != 1:
                raise ValueError(f"Unexpected hard links: {name}")
            pairs.append((a, b, left, None, None))
        else:
            right = stamp(b)
            if left != right:
                if old is None:
                    # An unrelated file already occupied this path before
                    # tracking began. Do not silently take ownership of it.
                    continue
                if old == left:
                    a, b, left, right = b, a, right, left
                elif old != right:
                    raise ValueError(f"Conflicting mod changes: {name}")
                if a.stat().st_nlink != 1 or b.stat().st_nlink != 1:
                    raise ValueError(f"Unexpected hard links: {name}")
                pairs.append((a, b, left, right, None))
        current[name] = left
    return current


def sync(root, receipt, *, legacy=False):
    state = root/".fcc-assets.json"
    app = root/"lepton-app"
    if not regular(root/"base.apk").samefile(regular(app/"game.apk")):
        raise ValueError("FramePort APK link changed")
    names = receipt.get("assets", [])
    if not isinstance(names, list) or len(names) != len(set(names)):
        raise ValueError("Invalid asset list")
    previous = {}
    if os.path.lexists(state):
        if regular(state).stat().st_size > LIMIT:
            raise ValueError("Invalid FramePort asset index")
        previous = json.loads(state.read_bytes())
        if not isinstance(previous, dict):
            raise ValueError("Invalid FramePort asset index")
    pairs, after = [], {}
    for name in names:
        if not isinstance(name, str) or name in ("", ".", "..") or Path(name).name != name or "\\" in name:
            raise ValueError("Unsafe FramePort asset path")
        a, b = root/"obb"/name, app/"obb"/name
        # Some FramePort recipes expand an OBB disk image into a directory.
        # Its contents are managed by the agent, never replace it with a file.
        if name.lower().endswith(".obb") and b.is_dir():
            marker = regular(b/".frameport-obb-image.json")
            if marker.stat().st_size > 65536 or json.loads(marker.read_bytes()).get("size") != stamp(a)[2]:
                raise ValueError(f"Unpacked OBB changed, reapply the game profile: {name}")
            continue
        left, right = stamp(a), stamp(b)
        if left != right:
            old = previous.get(name)
            if old == left:
                a, b, left, right = b, a, right, left
            elif old != right and not (legacy and old is None):
                raise ValueError(f"Conflicting changes in obb and lepton-app/obb: {name}")
            if a.stat().st_nlink != 1 or b.stat().st_nlink != 1:
                raise ValueError(f"Unexpected extra hard links: {name}")
            pairs.append((a, b, left, right, name if old is None else None))
        after[name] = left
    mods = plan_mods(root/"obb", app/"obb", set(names), previous.get(MODS, {}), pairs)
    if mods:
        after[MODS] = mods
    if not pairs and after == previous and state.exists():
        return 0
    payload = json.dumps(after, ensure_ascii=False).encode("utf-8")
    if len(payload) > LIMIT:
        raise ValueError("FramePort asset index is too large")
    # Stage on the same filesystem. A missing left stamp means retirement,
    # a missing right stamp means a new link. Never truncate either inode.
    work = Path(tempfile.mkdtemp(prefix=".fcc-links-", dir=root))
    restore, created = [], []
    keep = False
    try:
        index = work/"index"
        index.write_bytes(payload)
        for i, (src, dst, left, right, archive) in enumerate(pairs):
            new, backup = work/str(i), work/("old-"+str(i))
            if left is not None:
                os.link(regular(src), new)
                if stamp(new) != left:
                    raise ValueError("Asset changed during synchronization")
            if right is not None:
                os.link(regular(dst), backup)
                if stamp(backup) != right:
                    raise ValueError("Asset changed during synchronization")
            if archive:
                saved = work/"previous-obb"/archive
                saved.parent.mkdir(parents=True, exist_ok=True)
                os.link(backup, saved)
        for i, (src, dst, left, right, archive) in enumerate(pairs):
            if (stamp(src) if os.path.lexists(src) else None) != left or \
               (stamp(dst) if os.path.lexists(dst) else None) != right:
                raise ValueError("Asset changed during synchronization")
            backup = work/("old-"+str(i)) if right is not None else None
            if left is None:
                dst.unlink()
            elif right is None:
                if dst.parent.resolve() != dst.parent:
                    raise ValueError("Unsafe mod directory")
                pending = []
                base = dst.parent
                while not base.exists():
                    pending.append(base)
                    base = base.parent
                for directory in reversed(pending):
                    directory.mkdir()
                    created.append(directory)
                os.link(work/str(i), dst)  # refuses a concurrent creator
            else:
                os.replace(work/str(i), dst)
            restore.append((backup, dst, left))
        os.replace(index, state)
    except BaseException:
        for backup, dst, linked in reversed(restore):
            try:
                if linked is None:
                    if dst.parent.resolve() != dst.parent:
                        raise ValueError("Unsafe mod directory")
                    os.link(backup, dst)
                elif stamp(dst) != linked:
                    raise ValueError("Concurrent replacement")
                elif backup is None:
                    dst.unlink()
                else:
                    os.replace(backup, dst)
            except (OSError, ValueError):
                keep = True
        if keep:
            raise RuntimeError(f"Asset recovery files: {work}")
        for directory in reversed(created):
            try:
                directory.rmdir()
            except OSError:
                pass  # never remove a concurrent writer's files
        if (work/"previous-obb").is_dir():
            shutil.rmtree(work/"previous-obb")
        raise
    finally:
        if not keep:
            for file in work.iterdir():
                if file.is_file():
                    file.unlink()
            if not (work/"previous-obb").exists():
                work.rmdir()
    return len(pairs)


if __name__ == "__main__":
    folder = Path(__file__).resolve().parent
    receipt = json.loads(regular(folder/"fcc-quest.json").read_bytes())
    sync(folder, receipt)
