"""Apply metadata or set up FramePort launch options on a verified Steam Devkit shortcut."""
import base64
import json
from pathlib import Path
import re
import sys
import time
import types


def shortcut_id(home, folder, library):
    """Match the actual Devkit registration. Never derive an AppID from a title or a caller."""
    folder_path = home / "devkit-game" / folder
    receipt = folder_path/"fcc-quest.json"
    launcher = (receipt.is_file() and not receipt.is_symlink() and
                bool(json.loads(library.read(receipt, 262144)).get("framePort")))
    entry = folder_path/("launch.sh" if launcher else "base.apk")
    ids = set()
    existing = set()
    for path in (home / ".local/share/Steam/userdata").glob("*/config/shortcuts.vdf"):
        if path.resolve() != path or not path.is_file():
            continue
        shortcuts = library.binary_vdf(library.read(path)).get("shortcuts", {})
        for item in shortcuts.values():
            if not isinstance(item, dict) or (item.get("devkitgameid") or item.get("devkit_gameid")) != folder:
                continue
            appid = item.get("appid")
            if (type(appid) is not int or not 2**31 <= appid < 2**32 or
                    str(item.get("exe")).strip('"') != str(entry)):
                raise ValueError("Ярлык Steam изменён. Проверьте путь запуска игры.")
            ids.add(appid)
            for kind, suffix in ((0, "p"), (3, "")):
                if any((path.parent / "grid").glob(str(appid)+suffix+".*")):
                    existing.add(kind)
    if len(ids) > 1:
        raise ValueError("Найдено несколько ярлыков. Проверьте текущий аккаунт Steam.")
    return next(iter(ids), None), sorted(existing)


# Steam flushes shortcuts.vdf asynchronously. Before the first flush, only a unique
# non-Steam entry with the exact generated Devkit name can be a new registration.
# This expression is fixed. All parameters, including the title, are JSON data.
APPLY = r"""(async ({id, original, title, cover, existing})=>{
 const apps=globalThis.SteamClient?.Apps, store=globalThis.appStore
 if (!apps?.SetShortcutName || !store?.GetAppOverviewByAppID) return {state:'unavailable'}
 if (!id) {
   const matches=Array.from(store.allApps||[]).filter(a=>a.app_type===1073741824 && a.display_name===original)
   if(matches.length!==1)return {state:'waiting'}
   id=matches[0].appid
 }
 const lookup=()=>store.GetAppOverviewByAppID(id)
 const app=lookup()
 if (!app) return {state:'waiting'}
 if (!(Number.isInteger(id)&&id>=2147483648&&id<=4294967295) || app.app_type!==1073741824 ||
     app.appid!==id || ![original,title].includes(app.display_name))return {state:'custom'}
 if (app.display_name!==title) await apps.SetShortcutName(id,title)
 let artwork=existing.length===2
 if (!artwork && cover && apps.SetCustomArtworkForApp) {
   let image
   try {
     const bytes=Uint8Array.from(atob(cover.split(',')[1]),c=>c.charCodeAt(0))
     image=await createImageBitmap(new Blob([bytes],{type:cover.slice(5,cover.indexOf(';'))}))
     const draw=(w,h)=>{
       const canvas=document.createElement('canvas')
       canvas.width=w; canvas.height=h
       const ctx=canvas.getContext('2d',{alpha:false})
       ctx.imageSmoothingQuality='high'
       const k=Math.max(w/image.width,h/image.height)
       ctx.drawImage(image,(w-k*image.width)/2,(h-k*image.height)/2,k*image.width,k*image.height)
       return canvas.toDataURL('image/jpeg',.92).split(',')[1]
     }
     if(!existing.includes(0))await apps.SetCustomArtworkForApp(id,draw(600,900),'jpg',0)
     if(!existing.includes(3))await apps.SetCustomArtworkForApp(id,draw(920,430),'jpg',3)
     artwork=true
   } catch {} finally { image?.close() }
 }
 for(let i=0;i<12 && lookup()?.display_name!==title;i++)await new Promise(r=>setTimeout(r,80))
 return {state:lookup()?.display_name===title?'ok':'unconfirmed',artwork,appId:String(id)}
})"""


# Unlike artwork, launch options must never be applied to a name-only match.
# All arguments come from validated local metadata, not client-supplied commands.
LAUNCH = r"""(async ({id, account, folder, title, options, change})=>{
 const apps=globalThis.SteamClient?.Apps, store=globalThis.appStore
 if (!store?.GetAppOverviewByAppID || !apps?.SpecifyCompatTool || !apps?.SetShortcutLaunchOptions)
   return {state:'unavailable'}
 const check=()=>{
   const accountId=globalThis.g_SteamConfig?.ACCOUNTID
   if(accountId && String(accountId)!==account)return 'waiting'
   const app=store.GetAppOverviewByAppID(id)
   if(!app)return 'waiting'
   if(app.app_type!==1073741824 || app.appid!==id ||
      ![title,folder,'Devkit Game: '+folder].includes(app.display_name) ||
      (app.devkit_gameid && app.devkit_gameid!==folder))return 'custom'
   if(typeof app.launch_options==='string' && app.launch_options && app.launch_options!==options)return 'custom'
 }
 let state=check()
 if(state)return {state}
 if(change){
   try {
     if(await apps.SpecifyCompatTool(id,'')===false)return {state:'unconfirmed'}
     state=check()
     if(state)return {state:'unconfirmed'}
     if(await apps.SetShortcutLaunchOptions(id,options)===false)return {state:'unconfirmed'}
   } catch {return {state:'unconfirmed'}}
 }
 return {state:'ok',appId:String(id)}
})"""


def launch_entry(root, receipt, library):
    """The FramePort prefix ID need not be the Devkit shortcut ID on a fresh install."""
    fp = receipt.get("framePort")
    entry = root/"launch.sh"
    argv = root.with_name(root.name+"-argv.json")
    deployment = root/"deployment.json"
    # Steam expands %command% through a shell. Only simple absolute POSIX path
    # components are allowed in the part before that single, fixed placeholder.
    if (not isinstance(fp, dict) or type(fp.get("appid")) is not int or not 2**31 <= fp["appid"] < 2**32
            or not re.fullmatch(r"(?:/[A-Za-z0-9_][A-Za-z0-9_.-]*)+", str(entry))
            or any(p.is_symlink() or not p.is_file() for p in (entry, argv, deployment))
            or json.loads(library.read(argv, 262144)) != ["launch.sh"]):
        raise ValueError()
    dep = json.loads(library.read(deployment, 262144))
    if (not isinstance(dep, dict) or dep.get("base") != str(root) or dep.get("appid") != fp["appid"]
            or not re.fullmatch(r"[a-zA-Z0-9_]+(?:\.[a-zA-Z0-9_]+)+", receipt.get("package", ""))
            or dep.get("package") != receipt["package"]):
        raise ValueError()
    return str(entry)


def registered_shortcut(steam_root, folder, entry, library):
    """Read the exact record again after Steam flushes it. Ambiguity is never safe."""
    matches = []
    ids = {}
    for path in (steam_root/"userdata").glob("*/config/shortcuts.vdf"):
        if path.resolve() != path or not path.is_file():
            raise ValueError()
        for item in library.binary_vdf(library.read(path))["shortcuts"].values():
            if not isinstance(item, dict):
                continue
            appid = item.get("appid")
            ids[appid] = ids.get(appid, 0) + 1
            names = {item.get(k) for k in ("devkitgameid", "devkit_gameid") if item.get(k)}
            if folder in names:
                if names != {folder} or type(appid) is not int or not 2**31 <= appid < 2**32:
                    raise ValueError()
                matches.append((path, appid, item))
    if not matches:
        return None
    if len(matches) != 1 or ids[matches[0][1]] != 1:
        raise ValueError()
    path, appid, item = matches[0]
    if item.get("exe") not in (entry, '"'+entry+'"'):
        # The previous base.apk record can still be visible during migration.
        apk = entry.removesuffix("launch.sh")+"base.apk"
        if item.get("exe") in (apk, '"'+apk+'"'):
            return None
        raise ValueError()
    return path, appid, item.get("launchoptions", "")


def forced_tool(steam_root, appid, library):
    config = steam_root/"config/config.vdf"
    if config.resolve() != config:
        raise ValueError()
    if not config.exists():
        return None
    data = library.text_vdf(library.read(config))
    if not data:
        raise ValueError()
    for key in ("installconfigstore", "software", "valve", "steam"):
        if "compattoolmapping" in data:
            break
        data = data.get(key, {})
    mapping = data.get("compattoolmapping", {}).get(str(appid), {})
    return "custom" if mapping.get("config") else mapping.get("name", "")


def configure_launch(home, root, receipt, library, steam):
    entry = launch_entry(root, receipt, library)
    options = "/usr/bin/env -u LD_PRELOAD -u LD_LIBRARY_PATH /usr/bin/bash " + entry + " %command%"
    steam_root = home/".local/share/Steam"
    # Registration and subsequent Steam writes are asynchronous. Never edit VDF
    # files directly or repeat a setter just because its disk flush is pending.
    state = "waiting"
    for attempt in range(15):
        if attempt:
            time.sleep(.4)
        try:
            match = registered_shortcut(steam_root, root.name, entry, library)
            if not match:
                continue
            path, appid, current = match
            tool = forced_tool(steam_root, appid, library)
        except (OSError, ValueError, KeyError):
            if attempt < 2:
                continue
            raise
        if current not in ("", options) or tool not in (None, "", "lepton"):
            return {"state":"custom"}
        params = dict(id=appid, account=path.parent.parent.name, folder=root.name, title=receipt["title"],
                      options=options, change=current != options or bool(tool))
        result = steam.request(LAUNCH+"("+json.dumps(params)+")")
        state = result.get("state")
        if state == "waiting" or (state == "unavailable" and attempt < 2):
            continue
        if state in ("custom", "unavailable", "unconfirmed"):
            return {"state":state}
        if state != "ok" or result.get("appId") != str(appid):
            return {"state":"unconfirmed"}
        break
    else:
        return {"state":state}
    for attempt in range(18):
        if attempt:
            time.sleep(.4)
        try:
            saved = registered_shortcut(steam_root, root.name, entry, library)
            if saved != (path, appid, options):
                continue
            persisted = forced_tool(steam_root, appid, library)
            # If config.vdf existed, its temporary disappearance is not proof
            # that Steam removed a previous compatibility override.
            if persisted == "" or (tool is None and persisted is None):
                return {"state":"ok", "appId":str(appid)}
        except (OSError, ValueError, KeyError, AttributeError, TypeError):
            # One file may be getting replaced as the other is flushed.
            continue
    return {"state":"unconfirmed"}


def apply(home, data, library, steam):
    if data.get("launchOnly") is True:
        try:
            return apply_checked(home, data, library, steam)
        except (ValueError, KeyError, TypeError, AttributeError, OSError, RuntimeError):
            return {"state":"unavailable"}
    return apply_checked(home, data, library, steam)


def apply_checked(home, data, library, steam):
    ident, folder, title = (data[key] for key in ("id", "folder", "title"))
    if (not re.fullmatch(r"[1-9][0-9]{0,21}", ident) or
            not re.fullmatch(r"Meta_[A-Za-z0-9_]{0,32}_" + ident, folder) or not title.strip() or
            len(title.encode("utf-8")) > 512 or any(ord(c) < 32 for c in title)):
        raise ValueError("Проверьте название игры Meta.")
    root = home / "devkit-game" / folder
    receipt = root / "fcc-quest.json"
    settings = root.with_name(folder+"-settings.json")
    apk = root / "base.apk"
    if root.resolve() != root or any(p.is_symlink() or not p.is_file() for p in (receipt, settings, apk)):
        raise ValueError("Установка Meta изменилась. Обновите список игр.")
    record = json.loads(library.read(receipt, 262144))
    if record.get("appId") != ident:
        raise ValueError("Установка Meta изменилась. Обновите список игр.")
    launcher = bool(record.get("framePort"))
    if (json.loads(library.read(settings, 262144)).get("compat_tool") != ("" if launcher else "lepton") or
            launcher and (not (root/"launch.sh").is_file() or (root/"launch.sh").is_symlink())):
        raise ValueError("Установка Meta изменилась. Обновите список игр.")
    if data.get("launchOnly") is True:
        if not launcher or record.get("title") != title:
            return {"state":"unavailable"}
        return configure_launch(home, root, record, library, steam)
    cover = data.get("cover")
    if cover and (len(cover) > (4 << 20)+32 or not re.fullmatch(r"data:image/(?:jpeg|png|webp);base64,[A-Za-z0-9+/]+=*", cover)):
        raise ValueError("Не удалось прочитать обложку Meta.")
    for attempt in range(5):
        appid, existing = shortcut_id(home, folder, library)
        params = dict(id=appid, original="Devkit Game: "+folder, title=title, cover=cover, existing=existing)
        result = steam.request(APPLY+"("+json.dumps(params)+")")
        if result.get("state") != "waiting":
            return result
        time.sleep(0.35)
    return {"state":"waiting"}


def helper(name, arg):
    module = types.ModuleType(name)
    exec(compile(base64.b64decode(arg), name, "exec"), module.__dict__)
    return module


if __name__ == "__main__":
    try:
        payload = json.loads(sys.stdin.buffer.readline(5 << 20))
        result = apply(Path.home(), payload, helper("library", sys.argv[1]), helper("steam_library", sys.argv[2]))
    except Exception:
        result = {"state":"unavailable"}
    print(json.dumps(result))
