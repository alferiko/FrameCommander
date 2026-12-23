"""Build a compact read-only snapshot from F-Droid's signed index."""
import gzip
import hashlib
import json
from pathlib import Path
import re
import sys
import zipfile

def main(folder, language):
    with zipfile.ZipFile(folder/"entry.jar") as signed:
        expected=json.loads(signed.read("entry.json"))["index"]["sha256"]
    raw=(folder/"index-v2.json").read_bytes()
    if hashlib.sha256(raw).hexdigest()!=expected:
        raise ValueError("Индекс изменился. Получите соответствующую пару entry.jar и index-v2.json.")
    source=json.loads(raw)
    def local(translations):
        preferred = ("ru", "ru-RU") if language == "ru" else ("en-US", "en", "en-GB")
        return next((translations[key] for key in preferred if translations.get(key)), "")
    categories={k:local(v["name"]) or k for k,v in source["repo"]["categories"].items()}
    if language == "ru":
        for key,label in list(categories.items()):
            categories[key]={"Clipboard":"Буфер обмена","Push":"Уведомления","OCR":"Распознавание текста"}.get(label,label)
    apps=[]
    for package, record in source["packages"].items():
        meta=record["metadata"]
        if not re.fullmatch(r"[a-zA-Z0-9._]+",package): continue
        def usable(v):
            m=v["manifest"]
            return not any(x.lower()=="beta" for x in v.get("releaseChannels",[])) and "KnownVuln" not in v.get("antiFeatures",{}) and (
                not m.get("nativecode") or "arm64-v8a" in m["nativecode"]) and v["file"]["name"].endswith(".apk")
        versions=[v for v in record["versions"].values() if usable(v)]
        if not versions: continue
        version=max(versions,key=lambda v:v["manifest"]["versionCode"])
        manifest=version["manifest"]
        name=meta.get("name",{})
        icon=meta.get("icon",{})
        f=version["file"]
        if not re.fullmatch(r"/[a-zA-Z0-9._-]+\.apk",f["name"]): continue
        apps.append(dict(id=package,name=local(name) or name.get("en-US") or next(iter(name.values()),package),
                         isGame=any(k.endswith(" Game") or k=="Visual Novel" for k in meta.get("categories",[])),
                         categories=[categories.get(k,k) for k in meta.get("categories",[])],
                         summary=local(meta.get("summary",{})), version=manifest.get("versionName",""),
                         minSdk=manifest.get("usesSdk",{}).get("minSdkVersion",1),
                         arm=bool(manifest.get("nativecode")), size=f["size"], file=f["name"], sha256=f["sha256"],
                         warnings=list(version.get("antiFeatures",{})),
                         icon=(local(icon) or icon.get("en-US") or next(iter(icon.values()),{})).get("name","")))
    apps.sort(key=lambda a:a["name"].casefold())
    data=json.dumps(dict(stamp=source["repo"]["timestamp"],sha256=expected,apps=apps),ensure_ascii=False,separators=(',',':'))
    Path(__file__).with_name("fdroid.gz" if language == "ru" else "fdroid.en.gz").write_bytes(gzip.compress(data.encode(),mtime=0))
    print(len(apps), "applications,", sum(bool(a["summary"]) for a in apps), language, "summaries")
if __name__=="__main__":
    for language in ("ru", "en"):
        main(Path(sys.argv[1]), language)
