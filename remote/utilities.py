"""Short lived, typed SteamOS requests from FCC. No services are installed."""
import base64
import hashlib
import json
import os
from pathlib import Path
import re
import select
import shutil
import signal
import struct
import subprocess
import sys
import time
import xml.etree.ElementTree as ET

HOME=Path.home()
STEAM=next((x.resolve() for x in (HOME/".local/share/Steam",HOME/".steam/root",HOME/".steam/steam") if x.is_dir()),HOME/".local/share/Steam")
MEDIA=Path("/run/media")
ID=re.compile(r"[A-Za-z0-9_][A-Za-z0-9_.-]{0,184}")

def run(*args,timeout=12):
    result=subprocess.run(args,stdin=subprocess.DEVNULL,capture_output=True,timeout=timeout,text=True,errors="replace")
    if result.returncode:
        raise RuntimeError(result.stderr.strip()[:360] or "Команда не выполнена.")
    return result.stdout.strip()

def safe(p,root=HOME):
    return not p.is_symlink() and p.is_file() and p.resolve().is_relative_to(root.resolve())

def steamapps():
    roots={STEAM/"steamapps",HOME/"SteamLibrary/steamapps"}
    for cfg in [STEAM/"steamapps/libraryfolders.vdf",STEAM/"config/libraryfolders.vdf"]:
        if cfg.is_file():
            for value in re.findall(r'"path"\s+"(/[^"]+)"',cfg.read_text(errors="replace")):
                roots.add(Path(value)/"steamapps")
    for p in MEDIA.glob("*/*"):
        if p.is_mount():
            roots.update([p/"steamapps",p/"SteamLibrary/steamapps"])
    for p in sorted(roots):
        if p.is_dir(): yield p

def manifests():
    for root in steamapps():
        for path in root.glob("appmanifest_*.acf"):
            try:
                fields={k.lower():v for k,v in re.findall(r'"(\w+)"\s+"([^"]*)"',path.read_text(errors="replace"))}
                app=path.stem.split("_")[-1]
                if not app.isdecimal(): continue
                yield dict(id=app,name=fields.get("name","Steam "+app),directory=str(root),
                    size=int(fields.get("sizeondisk",0)),done=int(fields.get("bytesdownloaded",0)),
                    total=int(fields.get("bytestodownload",0)),installed=bool(int(fields.get("stateflags",0))&4))
            except (OSError,ValueError): pass

def storage():
    libraries=[]
    items=list(manifests())
    for p in dict.fromkeys([HOME,*steamapps()]):
        total,used,free=shutil.disk_usage(p)
        libraries.append(dict(path=str(p),free=free,used=used,total=total,apps=[a for a in items if a["directory"]==str(p)]))
    return libraries

def processes():
    games={}
    for proc in Path("/proc").glob("[0-9]*"):
        try:
            if proc.stat().st_uid!=os.getuid(): continue
            args=(proc/"cmdline").read_bytes().split(b"\0")
            if args[0].rsplit(b"/",1)[-1]!=b"reaper" or b"SteamLaunch" not in args: continue
            app=next((v[6:].decode("ascii") for v in args if re.fullmatch(rb"AppId=\d{1,10}",v)),None)
            if app and 0<int(app)<2**32 and app not in ("250820","1009850"):
                games[app]=int(proc.name)
        except (OSError,ValueError): pass
    return games

def containers():
    if not shutil.which("podman"):return []
    return [s for s in run("podman","ps","--format","{{.Names}}").splitlines() if s.startswith("lepton-") and ID.fullmatch(s)]

def radios():
    rows=[]
    for link in json.loads(run("ip","-j","-4","addr","show","up")):
        interface=link.get("ifname","")
        if not re.fullmatch(r"wl[A-Za-z0-9._-]{1,14}",interface):continue
        try:info=run("iw","dev",interface,"info",timeout=3)
        except (OSError,RuntimeError,subprocess.TimeoutExpired):info=""
        channel=re.search(r"channel (\d+) \((\d+) MHz\)(?:, width: (\d+) MHz)?",info)
        ap=bool(re.search(r"\btype AP\b",info)) or interface=="wlanap"
        for entry in link.get("addr_info",[]):
            if entry.get("family")!="inet" or entry.get("scope")!="global":continue
            rows.append(dict(name=interface,ap=ap,ip=entry["local"],channel=int(channel[1]) if channel else None,
                frequency=int(channel[2]) if channel else None,width=int(channel[3]) if channel and channel[3] else None))
    return rows

def running():
    names={m["id"]:m["name"] for m in manifests()}
    games=[dict(appId=app,name=names.get(app,"Steam "+app),source="Steam" if int(app)<2**31 else "Ярлыки Steam",runtime="") for app in processes()]
    try:
        for c in containers():
            if c.rsplit("-",1)[-1] in {row["appId"] for row in games}: continue
            games.append(dict(appId="container:"+c,name=c.removeprefix("lepton-steamlaunch-"),source="Lepton",runtime="lepton"))
    except (OSError,RuntimeError,subprocess.TimeoutExpired): pass
    return games

def game_children(pid):
    """Take a snapshot of the user's processes below one Steam launcher."""
    children={}
    for path in Path("/proc").glob("[0-9]*/stat"):
        try:
            if path.stat().st_uid!=os.getuid():continue
            data=path.read_text(errors="replace").rsplit(")",1)[1].split()
            parent=int(data[1])
            children.setdefault(parent,[]).append((int(path.parent.name),data[19]))
        except (OSError,ValueError,IndexError):continue
    result={}
    stack=[pid]
    while stack:
        for child,born in children.get(stack.pop(),[]):
            if child not in result and child!=pid:
                result[child]=born
                stack.append(child)
    return result

def stop_steam_game(app):
    pid=processes().get(app)
    if not pid:raise ValueError("Игра уже завершилась.")
    handles={}
    launcher=os.pidfd_open(pid)
    try:
        # Pin the process identities before sending anything. Ignore processes
        # that have exited, detached or been replaced since the first scan.
        for child,born in game_children(pid).items():
            try:handles[child]=(os.pidfd_open(child),born)
            except ProcessLookupError:pass
        current=game_children(pid)
        if processes().get(app)!=pid:raise ValueError("Список запущенных игр изменился.")
        group=[fd for child,(fd,born) in handles.items() if current.get(child)==born]
        group.append(launcher)
        wait=select.poll()
        for fd in group:wait.register(fd,select.POLLIN)
        pending=set(group)
        def finish(sig,seconds):
            for fd in group:
                if fd in pending:
                    try:signal.pidfd_send_signal(fd,sig)
                    except ProcessLookupError:pass
            end=time.monotonic()+seconds
            while pending and (left:=end-time.monotonic())>0:
                for fd,_ in wait.poll(int(left*1000)+1):
                    pending.discard(fd)
                    wait.unregister(fd)
        finish(signal.SIGTERM,5)
        if pending:finish(signal.SIGKILL,2)
        if pending:raise RuntimeError("Игра пока не завершилась. Обновите список.")
    finally:
        os.close(launcher)
        for fd,_ in handles.values():os.close(fd)

def quit_game(app):
    if app.startswith("container:") and app[10:] in containers():
        run("podman","stop","--time","8",app[10:],timeout=16)
    elif app.isdecimal() and app not in ("250820","1009850"):
        stop_steam_game(app)
    else: raise ValueError("Игра уже завершилась.")
    return True

def media_id(p,stat):
    return hashlib.sha256(f"{p}:{stat.st_mtime_ns}:{stat.st_size}".encode()).hexdigest()

def media():
    result={}
    locations=[(STEAM/"userdata","*/760/remote/*/screenshots/*"),(STEAM/"userdata","*/gamerecordings/clips/**/*"),
               (STEAM/"userdata","*/gamerecordings/video/**/*"),(HOME/"Videos","SteamFrame/*"),(HOME/"Pictures","SteamFrame/*"),
               (HOME/"Videos","FrameCommanderRecords/FCVID_*.mp4"),(HOME/"Videos","FrameCommanderRecords/FCVID_*.mkv")]
    for root,pattern in locations:
        for p in root.glob(pattern):
            ext=p.suffix.lower()
            if ext not in (".png",".jpg",".jpeg",".mp4",".mkv",".webm",".mpd",".m3u8") or not safe(p,root): continue
            if "thumbnails" in p.parts:continue
            if p.name=="thumbnail.jpg" and (p.parent/"clip.pb").is_file():continue
            try:stat=p.stat()
            except FileNotFoundError:continue
            kind="shot" if ext in (".png",".jpg",".jpeg") else "video"
            ident=media_id(p,stat)
            result[ident]=dict(id=ident,kind=kind,name=p.name if ext not in (".mpd",".m3u8") else p.parent.name+".mp4",
                path=str(p),size=stat.st_size,time=int(stat.st_mtime),convert=ext not in (".mp4",".png",".jpg",".jpeg"))
    return sorted(result.values(),key=lambda x:-x["time"])

MEDIA_CHANGED="Файл изменился или исчез. Обновите список снимков и записей."
MEDIA_UNSAFE="Нельзя безопасно отделить эту запись от других файлов. Удалите её в Steam."
MEDIA_ACTIVE="Запись ещё не завершена. Остановите её и обновите список."

def recording_files(manifest):
    """Only take fragments in one recording. Never follow paths supplied by a playlist."""
    folder=manifest.parent
    if manifest.stat().st_size>8*1024*1024:
        raise ValueError(MEDIA_UNSAFE)
    if manifest.suffix.lower()==".mpd":
        try:mpd=ET.parse(manifest).getroot()
        except ET.ParseError:raise ValueError(MEDIA_UNSAFE)
        if mpd.get("type")=="dynamic":raise ValueError(MEDIA_ACTIVE)
        if manifest.name!="session.mpd" or mpd.tag.split("}")[-1]!="MPD" or \
                not manifest.is_relative_to(STEAM/"userdata") or "gamerecordings" not in folder.parts:
            raise ValueError(MEDIA_UNSAFE)
        # Steam stores a private stream in each session folder.
        parts=[p for p in folder.iterdir() if p!=manifest]
        if any(not re.fullmatch(r"(?:init|chunk)-stream[0-9]+(?:-[0-9]+)?[.]m4s",p.name) for p in parts):
            raise ValueError(MEDIA_UNSAFE)
    else:
        playlist=manifest.read_text(encoding="utf-8-sig").splitlines()
        if "#EXT-X-ENDLIST" not in playlist:raise ValueError(MEDIA_ACTIVE)
        names={s.strip() for s in playlist if s.strip() and not s.startswith("#")}
        for s in playlist:
            if s.startswith("#EXT-X-MAP:"):
                match=re.search(r'URI="([^"]+)"',s)
                if not match:raise ValueError(MEDIA_UNSAFE)
                names.add(match[1])
        if not names or any(not re.fullmatch(r"[a-zA-Z0-9_.-]+[.](?:ts|m4s)",n) for n in names):
            raise ValueError(MEDIA_UNSAFE)
        parts=[folder/n for n in names]
        if any(p!=manifest and p.suffix.lower() in (".mpd",".m3u8") for p in folder.iterdir()):
            raise ValueError(MEDIA_UNSAFE)
    dirs=[]
    if manifest.is_relative_to(STEAM/"userdata"):
        rel=manifest.relative_to(STEAM/"userdata").parts
        if len(rel)==7 and rel[1:3]==("gamerecordings","clips") and rel[4]=="video":
            # Never sweep a parent tree or a sibling recording. Recognize the
            # Steam clip wrapper only when it belongs to this single session.
            video=folder.parent
            clip=video.parent
            timelines=clip/"timelines"
            if set(video.iterdir())!={folder} or not (clip/"clip.pb").is_file() or \
                    any(p.name not in ("video","clip.pb","thumbnail.jpg","timelines") for p in clip.iterdir()):
                raise ValueError(MEDIA_UNSAFE)
            parts.extend(p for p in (clip/"clip.pb",clip/"thumbnail.jpg") if p.exists())
            dirs.extend([folder,video])
            if timelines.exists():
                if timelines.is_symlink() or not timelines.is_dir():raise ValueError(MEDIA_UNSAFE)
                markers=list(timelines.iterdir())
                if any(p.suffix!=".json" for p in markers):raise ValueError(MEDIA_UNSAFE)
                parts.extend(markers)
                dirs.append(timelines)
            dirs.append(clip)
    return parts,dirs

def delete_media(d):
    # The client supplies an inventory ID, never a path. Re-enumerate after
    # confirmation so an old card cannot delete a new file with the same name.
    if d.get("confirmed") is not True:raise ValueError(MEDIA_CHANGED)
    item=next((x for x in media() if x["id"]==d.get("id")),None)
    if not item:raise ValueError(MEDIA_CHANGED)
    p=Path(item["path"])
    if p.resolve(strict=True)!=p:raise ValueError(MEDIA_UNSAFE)
    parts,dirs=[],[]
    if p.suffix.lower() in (".mpd",".m3u8"):
        parts,dirs=recording_files(p)
    elif item["kind"]=="shot" and p.parent.name=="screenshots":
        thumb=p.parent/"thumbnails"/p.name
        if thumb.exists():parts.append(thumb)
    if any(not f.is_file() or f.resolve(strict=True)!=f for f in parts):
        raise ValueError(MEDIA_UNSAFE)
    if media_id(p,p.stat())!=item["id"] or p.is_symlink():raise ValueError(MEDIA_CHANGED)
    p.unlink()
    for f in parts:f.unlink(missing_ok=True)
    for folder in dirs:
        # A concurrent write must never cause new files to be deleted.
        try:folder.rmdir()
        except OSError:pass
    return True

def convert(d):
    item=next((x for x in media() if x["id"]==d["id"]),None)
    if not item or item["kind"]!="video":raise ValueError("Обновите список записей.")
    root=HOME/".cache/fcc"
    root.mkdir(exist_ok=True,parents=True,mode=0o700)
    dest=root/(item["id"]+".mp4")
    if safe(dest,root):return str(dest)
    tmp=dest.with_name(os.urandom(16).hex()+".mp4")
    try:
        run("ffmpeg","-v","error","-nostdin","-n","-protocol_whitelist","file,crypto,data","-i",item["path"],
            "-map","0:v:0","-map","0:a?","-c","copy","-movflags","+faststart",str(tmp),timeout=7200)
        tmp.rename(dest)
    finally:tmp.unlink(missing_ok=True)
    return str(dest)

def video_preview(d):
    item=next((x for x in media() if x["id"]==d["id"] and x["kind"]=="video"),None)
    if not item:raise ValueError("Запись недоступна. Обновите список.")
    width=480 if d.get("small") else 1280
    result=subprocess.run(["ffmpeg","-v","error","-nostdin","-protocol_whitelist","file,crypto,data",
        "-i",item["path"],"-frames:v","1","-an","-vf",f"scale={width}:-2","-threads","2","-f","mjpeg","pipe:1"],
        capture_output=True,timeout=18)
    if result.returncode or not result.stdout.startswith(b"\xff\xd8"):
        raise ValueError("Не удалось получить первый кадр записи.")
    return base64.b64encode(result.stdout).decode("ascii")

def flatpaks(d):
    task=d.get("task","list")
    if task=="list":
        data=run("flatpak","list","--app","--columns=application,name,version,options")
    elif task=="search":
        if not d["query"].strip():return []
        data=run("flatpak","search","--columns=application,name,version","--",d["query"],timeout=45)
    else:
        app=d["app"]
        if not ID.fullmatch(app) or task not in ("install","uninstall","run"):raise ValueError("Недопустимый идентификатор.")
        if task=="install":
            run("flatpak","--user","remote-add","--if-not-exists","flathub",
                "https://dl.flathub.org/repo/flathub.flatpakrepo",timeout=60)
            return run("flatpak","--user","install","--noninteractive","flathub",app,timeout=1800)
        scope=d.get("scope","user")
        if not any(row["id"]==app and row["scope"]==scope for row in flatpaks({})):
            raise ValueError("Приложение не найдено. Обновите список.")
        if task=="run":return run("systemd-run","--user","--collect","--","flatpak","run","--"+scope,app)
        return run("flatpak","--"+scope,"uninstall","--noninteractive",app,timeout=1800)
    rows=[dict(id=a[0],name=a[1],version=a[2] if len(a)>2 else "",
               scope="system" if len(a)>3 and "system" in a[3].split(",") else "user")
          for line in data.splitlines() if len(a:=line.split("\t"))>=2 and ID.fullmatch(a[0])]
    return rows if task=="list" else rows[:140]

def display(d):
    apps=containers()
    if not d.get("app"):return apps
    if d["app"] not in apps: raise ValueError("Откройте приложение на гарнитуре.")
    def wm(*args):return run("podman","exec",d["app"],"wm",*args)
    if d.get("reset"):
        wm("size","reset")
        wm("density","reset")
    elif "width" in d:
        w,h,dpi=(int(d[k]) for k in ("width","height","dpi"))
        if min(w,h)<320 or max(w,h)>8192 or not 80<=dpi<=800:raise ValueError("Проверьте разрешение и масштаб.")
        wm("size",f"{w}x{h}")
        wm("density",str(dpi))
    return [wm("size"),wm("density")]

def android_files(d):
    app=d["app"]
    title=d["title"]
    if app not in containers() or not re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9_-]{0,62}",title):
        raise ValueError("Проверьте выбранное приложение.")
    root=HOME/"devkit-game"/title
    settings=root.with_name(title+"-settings.json")
    if root.resolve()!=root or not safe(settings) or json.loads(settings.read_text()).get("compat_tool")!="lepton":
        raise ValueError("Папка игры Lepton не найдена.")
    apks=[f for f in root.rglob("*.apk") if safe(f,root)]
    obbs=[f for f in root.rglob("*.obb") if safe(f,root)]
    if len(apks)<2 and not obbs:raise ValueError("В папке нет дополнительных пакетов.")
    def inside(*args):return run("podman","exec",app,*args,timeout=240)
    if len(apks)>1:
        receipt=inside("pm","install-create","-r")
        number=re.search(r"\[(\d+)\]",receipt)
        if not number:raise RuntimeError("Lepton не открыл сеанс установки.")
        sid=number[1]
        try:
            for idx,file in enumerate(sorted(apks)):
                with file.open("rb") as stream:
                    job=subprocess.run(["podman","exec","-i",app,"pm","install-write","-S",str(file.stat().st_size),sid,str(idx)+".apk","-"],
                        stdin=stream,capture_output=True,timeout=600,check=True)
                    if b"Success" not in job.stdout:raise RuntimeError("Android отклонил пакет.")
            if "Success" not in inside("pm","install-commit",sid):raise RuntimeError("Android отклонил набор APK.")
        except Exception:
            inside("pm","install-abandon",sid)
            raise
    for file in obbs:
        package=re.fullmatch(r"(?:main|patch)\.\d+\.([a-zA-Z0-9_.]+)\.obb",file.name)
        if not package or ".." in file.name or not inside("pm","path",package[1]).startswith("package:"):
            raise ValueError("OBB не соответствует установленной игре.")
        folder="/sdcard/Android/obb/"+package[1]
        inside("mkdir","-p",folder)
        run("podman","cp",str(file),app+":"+folder+"/"+file.name,timeout=1200)
    return True

def quest_assets(d):
    """Repair the pre-obb layout in place, while Lepton is stopped. Never merge or overwrite."""
    ident=d.get("id","")
    title=d.get("folder","")
    launch=d.get("launchId","")
    if (not re.fullmatch(r"[1-9][0-9]{0,21}",ident) or not re.fullmatch(r"Meta_[a-zA-Z0-9_]{0,32}_"+ident,title)
        or not re.fullmatch(r"\d{10}",launch) or not 2**31<=int(launch)<2**32):
        raise ValueError("Выберите игру из библиотеки Meta.")
    root=HOME/"devkit-game"/title
    receipt=root/"fcc-quest.json"
    settings=root.with_name(title+"-settings.json")
    if (root.resolve()!=root or not safe(receipt,root) or receipt.stat().st_size>262144 or
        not safe(root/"base.apk",root) or not safe(settings,HOME) or settings.stat().st_size>262144 or
        json.loads(settings.read_text()).get("compat_tool")!="lepton"):
        raise ValueError("Обновите список установленных игр.")
    info=json.loads(receipt.read_text())
    package=info["package"]
    if info.get("appId")!=ident or not re.fullmatch(r"[A-Za-z0-9_]+(?:\.[A-Za-z0-9_]+)+",package):
        raise ValueError("Пакет Android не совпал с установленной игрой.")
    assets=info.get("assets")
    if not isinstance(assets,list) or not 1<=len(assets)<=500:
        raise ValueError("Не найдены дополнительные файлы игры.")
    source,target=root/"assets",root/"obb"
    if not source.is_dir() or source.is_symlink() or source.is_mount() or os.path.lexists(target):
        raise ValueError("Проверьте папки assets и obb. Существующие данные не заменены.")
    if sorted(assets)!=sorted(p.name for p in source.iterdir()):
        raise ValueError("Список файлов отличается от исходной установки. Папка не изменена.")
    for name in assets:
        if not re.fullmatch(r"[A-Za-z0-9_][a-zA-Z0-9_. +()-]{0,216}",name) or not safe(source/name,source) or not (source/name).stat().st_size:
            raise ValueError("Проверьте папку с файлами игры.")
    if launch in processes() or "lepton-steamlaunch-"+launch in containers():
        raise ValueError("Закройте игру в Steam и дождитесь завершения Lepton.")
    if sys.platform.startswith("linux"):
        import ctypes
        fd=os.open(root,os.O_DIRECTORY|os.O_NOFOLLOW)
        try:
            # RENAME_NOREPLACE prevents even an empty directory from being overwritten.
            if ctypes.CDLL(None,use_errno=True).renameat2(fd,b"assets",fd,b"obb",1)!=0:
                raise OSError(ctypes.get_errno(),"Не удалось безопасно переименовать папку игры.")
        finally:
            os.close(fd)
    else:
        source.rename(target)
    return len(assets)

def steam_metadata(data):
    """Read the per-bucket string table and selected public game fields."""
    if len(data)<44: return
    magic,_,_,_,count,header,words,names,size=struct.unpack_from("<9I",data)
    if magic!=0x0756442a or count>4096 or header!=count*80 or words>150000:return
    offset=44+header
    if offset+names+size>len(data):return
    keys=data[offset:offset+names].split(b"\0")
    if len(keys)<words:return
    for i in range(count):
        app,start,length=struct.unpack_from("<III",data,44+80*i)
        if start+length>size:continue
        blob=data[offset+names+start:offset+names+start+length]
        fields={}
        ptr=20 # Per-entry header precedes the binary KeyValues root.
        def parse(path):
            nonlocal ptr
            if len(path)>48:raise ValueError()
            while ptr<len(blob):
                typ=blob[ptr]
                ptr+=1
                if typ==8:return
                key=keys[struct.unpack_from("<I",blob,ptr)[0]]
                ptr+=4
                if typ==0:
                    parse(path+(key,))
                    continue
                if typ==1:
                    end=blob.index(b"\0",ptr)
                    value=blob[ptr:end].decode(errors="replace")
                    ptr=end+1
                elif typ in (2,3,4,6,7,10):
                    width=8 if typ in (7,10) else 4
                    value=str(int.from_bytes(blob[ptr:ptr+width],"little"))
                    ptr+=width
                else:raise ValueError()
                if path and path[-1]==b"common" and key in (b"name",b"type"):
                    fields[key.decode()]=value
                if b"steam_frame_compatibility" in path and key==b"category":fields["rating"]=value
        try:parse(())
        except (ValueError,IndexError,struct.error):pass
        if fields.get("name") and fields.get("type","game").lower() in ("game","demo","application"):
            yield dict(id=str(app),name=fields["name"],rating=fields.get("rating","0"))

def steam_cache():
    known={m["id"]:m for m in manifests()}
    ids={p.name for p in (STEAM/"appcache/librarycache").glob("*") if p.name.isdecimal() and p.is_dir()}
    for p in STEAM.glob("userdata/*/config/librarycache/*.json"):
        if p.stem.isdecimal(): ids.add(p.stem)
    cache=[]
    for path in (STEAM/"appcache/appinfo").glob("appinfo_*.vdf"):
        try:
            if path.stat().st_size<64*1024**2:cache.extend(steam_metadata(path.read_bytes()))
        except OSError:pass
    return dict(items=list(known.values()),cache=[x for x in cache if x["id"] in ids or x["id"] in known])

def android_checks():
    active=[]
    for instance in containers()[:12]:
        try:
            lines=run("podman","exec",instance,"dumpsys","activity","activities",timeout=4)
            match=re.search(r"(?:mResumedActivity|topResumedActivity|ResumedActivity):.*?\bu\d+\s+([A-Za-z0-9_.]+)/",lines)
            if not match or not ID.fullmatch(match[1]):continue
            package=match[1]
            details=run("podman","exec",instance,"dumpsys","package",package,timeout=4)
            version=re.search(r"versionName=([^\r\n]+)",details)
            sdk=run("podman","exec",instance,"getprop","ro.build.version.sdk",timeout=3)
            if version:active.append(dict(id=package,version=version[1].strip(),sdk=int(sdk)))
        except (ValueError,OSError,RuntimeError,subprocess.TimeoutExpired):continue
    return active

def extra_saves():
    """Find saves in user-owned game data, excluding symlinks, caches and game binaries."""
    titles={m["id"]:m["name"] for m in manifests()}
    simple=lambda text:re.sub(r"[\W_]+","",text.casefold())
    names={simple(title) for title in titles.values()}
    known={"stardewvalley","terraria","factorio","godot","dolphinemu","dusk","celeste","renpy",
           "deadcells","starbound","supergiantgames","slaythespire","unity3d","feralinteractive"}
    blocked={"cache","webcache","cef","logs","temp","tmp","crashes","crashdumps","shadercache","plugins","node_modules"}
    result=[]
    def scan(path,title):
        if not path.is_dir() or path.resolve()!=path:return
        for root,dirs,files in os.walk(path,followlinks=False):
            folder=Path(root)
            dirs[:]=[d for d in dirs if not d.startswith(".") and d.lower() not in blocked and
                     not (folder/d).is_symlink() and len(folder.relative_to(path).parts)<12]
            for name in files:
                if name.startswith(".") or not re.search(r"\.(?:sav\d*|save|savegame|ess|fos|sl2|rpgsave|srm|dat|bin|json|xml|db|vdf|plr|wld|state|zip)$",name,re.I) and not re.fullmatch(r"SaveGameInfo|.+_\d{5,}",name):continue
                p=folder/name
                try:
                    if not p.is_file() or p.is_symlink():continue
                    result.append(dict(path=p.relative_to(HOME).as_posix(),size=p.stat().st_size,title=title or folder.name))
                    if len(result)>80000:raise ValueError("Слишком много сохранений. Выберите меньше игр.")
                except OSError:pass
    for steam in (HOME/".local/share/Steam/steamapps",HOME/"SteamLibrary/steamapps"):
        for prefix in steam.glob("compatdata/*/pfx/drive_c/users/steamuser"):
            app=prefix.parents[3].name
            if not app.isdecimal() or prefix.resolve()!=prefix:continue
            for folder in ("Saved Games","Documents","AppData/Local","AppData/LocalLow","AppData/Roaming"):
                scan(prefix/folder,titles.get(app,"Steam "+app))
    for path in (HOME/".local/share",HOME/".config"):
        if not path.is_dir() or path.resolve()!=path:continue
        for game in path.iterdir():
            if simple(game.name) in known|names and game.name.casefold()!="steam":
                scan(game,game.name)
    return result

def handle(d):
    op=d["action"]
    if op=="radios":return radios()
    if op=="running":return running()
    if op=="quit":return quit_game(d["id"])
    if op=="media":return media()
    if op=="deleteMedia":return delete_media(d)
    if op=="videoPreview":return video_preview(d)
    if op=="convert":return convert(d)
    if op=="storage":return storage()
    if op=="steamCache":return steam_cache()
    if op=="extraSaves":return extra_saves()
    if op=="androidChecks":return android_checks()
    if op=="downloads":return [x for x in manifests() if x["total"]>x["done"]>0]
    if op=="flatpaks":return flatpaks(d)
    if op=="androidDisplay":return display(d)
    if op=="androidFiles":return android_files(d)
    if op=="questAssets":return quest_assets(d)
    raise ValueError("Неизвестный запрос.")

if __name__=="__main__":
    try: print(json.dumps(handle(json.loads(base64.b64decode(sys.argv[1])))))
    except Exception as e: print(json.dumps({"error":str(e)[:480]}))
