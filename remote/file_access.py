"""Inspect or edit one SteamOS entry. Requests contain data only, never shell commands."""
import base64
import errno
import grp
import json
import os
import pwd
import re
import stat
import sys


class AccessError(Exception):
    pass


def open_entry(path):
    # Pin every component without following links, including during an elevated edit.
    parts = path.split("/")
    if parts[0] or len(parts) < 2 or any(p in ("", ".", "..") or "\0" in p for p in parts[1:]):
        raise AccessError("unsupported")
    flags = os.O_PATH | os.O_NOFOLLOW
    fd = os.open("/", flags | os.O_DIRECTORY)
    try:
        for index, part in enumerate(parts[1:], 1):
            required = os.O_DIRECTORY if index < len(parts) - 1 else 0
            child = os.open(part, flags | required, dir_fd=fd)
            os.close(fd)
            fd = child
        return fd
    except BaseException:
        os.close(fd)
        raise


def identity(value, user):
    error = "unknownOwner" if user else "unknownGroup"
    if not isinstance(value, str) or not 1 <= len(value) <= 256 or any(c in value for c in "\x00\n\r:/"):
        raise AccessError(error)
    if re.fullmatch("[0-9]+", value):
        number = int(value)
        if number >= 2**32-1:  # chown interprets -1 as "unchanged"
            raise AccessError(error)
        return number
    try:
        return pwd.getpwnam(value).pw_uid if user else grp.getgrnam(value).gr_gid
    except (KeyError, UnicodeError):
        raise AccessError(error) from None


def describe(s):
    try:
        owner = pwd.getpwuid(s.st_uid).pw_name
    except KeyError:
        owner = str(s.st_uid)
    try:
        group = grp.getgrgid(s.st_gid).gr_name
    except KeyError:
        group = str(s.st_gid)
    return dict(mode=f"{stat.S_IMODE(s.st_mode):04o}", uid=s.st_uid, gid=s.st_gid, owner=owner, group=group,
                revision=f"{s.st_dev}:{s.st_ino}:{s.st_ctime_ns}:{s.st_mode}:{s.st_uid}:{s.st_gid}")


def file_access(request):
    fd = open_entry(request["path"])
    try:
        s = os.fstat(fd)
        if not (stat.S_ISDIR(s.st_mode) or stat.S_ISREG(s.st_mode)):
            raise AccessError("unsupported")
        old = describe(s)
        if request["op"] == "read":
            return old
        if request["op"] != "apply" or request.get("revision") != old["revision"]:
            raise AccessError("changed")
        if not re.fullmatch("[0-7]{3,4}", request["mode"]):
            raise AccessError("badMode")
        mode = int(request["mode"], 8)
        uid = identity(request["owner"], True) if request["owner"] != old["owner"] else s.st_uid
        gid = identity(request["group"], False) if request["group"] != old["group"] else s.st_gid
        change_owner = (uid, gid) != (s.st_uid, s.st_gid)
        change_mode = mode != stat.S_IMODE(s.st_mode)
        # chown may drop special bits. Never silently re-enable setuid/setgid for a new owner.
        if change_owner and change_mode and mode & (stat.S_ISUID | stat.S_ISGID):
            raise AccessError("separateChanges")
        # O_PATH also works on mode 000. The procfs reference addresses the pinned inode.
        pinned = f"/proc/self/fd/{fd}"
        if change_owner:
            os.chown(pinned, uid if uid != s.st_uid else -1, gid if gid != s.st_gid else -1)
        if change_mode:
            try:
                os.chmod(pinned, mode)
            except OSError:
                if change_owner:
                    raise AccessError("partial") from None
                raise
        result = describe(os.fstat(fd))
        if (result["uid"], result["gid"], result["mode"]) != (uid, gid, f"{mode:04o}"):
            raise AccessError("partial")
        return result
    finally:
        os.close(fd)


def process(request):
    try:
        return file_access(request)
    except AccessError as error:
        return {"error": str(error)}
    except PermissionError:
        return {"error": "permissionDenied"}
    except OSError as error:
        if error.errno in (errno.ENOENT, errno.ELOOP, errno.ENOTDIR):
            return {"error": "changed"}
        return {"error": "readOnly" if error.errno == errno.EROFS else "accessFailed"}
    except (KeyError, ValueError, TypeError, OverflowError):
        return {"error": "accessFailed"}


if __name__ == "__main__":
    print(json.dumps(process(json.loads(base64.b64decode(sys.argv[1])))))
