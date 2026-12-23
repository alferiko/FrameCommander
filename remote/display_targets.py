"""Shared source selection for the capture and input helpers."""
import os
import re
import subprocess

def displays(env=None):
    if env is None:env=subprocess.run(["systemctl","--user","show-environment"],capture_output=True,text=True,timeout=4).stdout
    match=re.search(r"^DISPLAY=(:\d+(?:\.\d+)?)$",env,re.MULTILINE)
    auth=re.search(r"^XAUTHORITY=(/.+)$",env,re.MULTILINE)
    if auth:os.environ["XAUTHORITY"]=auth[1]
    root=match[1] if match else ":0"
    try:
        props=subprocess.run(["xprop","-display",root,"-root","GAMESCOPE_FOCUS_DISPLAY","GAMESCOPE_FOCUSED_APP",
                              "_NET_ACTIVE_WINDOW","_NET_SUPPORTING_WM_CHECK"],capture_output=True,text=True,timeout=3,check=True).stdout
    except (OSError,subprocess.SubprocessError):return {}
    return parse_displays(env,props,root)

def parse_displays(env,props,root):
    if re.search(r"^XDG_CURRENT_DESKTOP=.*gamescope",env,re.I|re.M) or "GAMESCOPE_FOCUS_DISPLAY(" in props:
        app=re.search(r"GAMESCOPE_FOCUSED_APP\(\w+\)\s*=\s*([0-9]+)",props)
        if not app or int(app[1]) in (0,769,250820):return {}
        found=re.search(r'GAMESCOPE_FOCUS_DISPLAY\(\w+\)\s*=\s*("?[^"\n]+)',props)
        if not found:return {}
        raw=found[1].strip('" ')
        if raw.split(",")[0].isdigit():
            value=int(raw.split(",")[0])
            if value>0xffffffff:return {}
            raw=value.to_bytes(4,"little").split(b"\0")[0].decode("ascii","ignore")
        return {"app":raw} if re.fullmatch(r":\d{1,3}",raw) else {}
    if "_NET_SUPPORTING_WM_CHECK(WINDOW)" not in props and not re.search(r"^XDG_CURRENT_DESKTOP=.+",env,re.M):return {}
    result={"desktop":root}
    active=re.search(r"_NET_ACTIVE_WINDOW\(WINDOW\).*# (0x[\da-fA-F]+)",props)
    if active and int(active[1],16)>0:result["window"]=str(int(active[1],16))
    return result
