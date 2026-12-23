"""Apply public store metadata to a verified Meta Devkit shortcut in the running Steam client."""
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


def apply(home, data, library, steam):
    ident, folder, title = (data[key] for key in ("id", "folder", "title"))
    if (not re.fullmatch(r"[1-9][0-9]{0,21}", ident) or
            not re.fullmatch(r"Meta_[A-Za-z0-9_]{0,32}_" + ident, folder) or not title.strip() or
            len(title.encode("utf-8")) > 512 or any(ord(c) < 32 for c in title)):
        raise ValueError("Проверьте название игры Meta.")
    root = home / "devkit-game" / folder
    receipt = root / "fcc-quest.json"
    settings = root.with_name(folder+"-settings.json")
    apk = root / "base.apk"
    if (root.resolve() != root or any(p.is_symlink() or not p.is_file() for p in (receipt, settings, apk)) or
            json.loads(library.read(receipt, 262144)).get("appId") != ident):
        raise ValueError("Установка Meta изменилась. Обновите список игр.")
    launcher = bool(json.loads(library.read(receipt, 262144)).get("framePort"))
    if (json.loads(library.read(settings, 262144)).get("compat_tool") != ("" if launcher else "lepton") or
            launcher and (not (root/"launch.sh").is_file() or (root/"launch.sh").is_symlink())):
        raise ValueError("Установка Meta изменилась. Обновите список игр.")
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
