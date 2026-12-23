"""Pointer, key chords and clipboard for a user session."""
import base64
import ctypes as C
import json
import os
import re
import shutil
import subprocess
import sys
import time

if "displays" not in globals():
    from display_targets import displays

def run(*a,**kw):
    return subprocess.run(a,capture_output=True,encoding="utf-8",timeout=6,check=True,**kw).stdout

def clipboard(data):
    read=data["action"]=="read"
    if shutil.which("wl-paste") and shutil.which("wl-copy") and os.getenv("WAYLAND_DISPLAY"):
        if read:return run("wl-paste","--no-newline")[:32000]
        run("wl-copy",input=data["text"])
    elif shutil.which("xclip"):
        if read:return run("xclip","-selection","clipboard","-out")[:32000]
        subprocess.run(["xclip","-selection","clipboard","-in"],input=data["text"].encode(),timeout=5,check=True)
    else:
        import dbus
        service=dbus.SessionBus().get_object("org.kde.klipper","/klipper")
        if read:return str(service.getClipboardContents())[:32000]
        service.setClipboardContents(data["text"])
    return True

def execute(d):
    env=run("systemctl","--user","show-environment")
    for k in ("DISPLAY","WAYLAND_DISPLAY","XAUTHORITY"):
        m=re.search("^"+k+"=(.+)$",env,re.M)
        if m:os.environ[k]=m[1]
    if d["action"] in ("read","write"):
        try:return clipboard(d)
        except Exception:raise RuntimeError("Буфер обмена недоступен. Откройте рабочий стол KDE на гарнитуре.")
    x=C.CDLL("libX11.so.6")
    test=C.CDLL("libXtst.so.6")
    x.XOpenDisplay.restype=C.c_void_p
    display=None
    window=None
    if d.get("source")=="app":
        targets=displays(env)
        window=targets.get("window")
        name=targets.get("desktop") if window else targets.get("app")
        if not name:raise RuntimeError("Окно приложения недоступно.")
        display=name.encode("ascii")
    ptr=C.c_void_p(x.XOpenDisplay(display))
    if not ptr:raise RuntimeError("Не удалось открыть сеанс X11.")
    def keycode(name):
        sym=x.XStringToKeysym(name.encode("ascii"))
        code=x.XKeysymToKeycode(ptr,sym)
        if not code:raise ValueError("Клавиша не поддерживается.")
        return code
    def send(code,down):
        test.XTestFakeKeyEvent(ptr,code,int(down),0)
    def chord(keys):
        codes=[keycode(s) for s in keys]
        for c in codes:send(c,True)
        for c in reversed(codes):send(c,False)
        x.XSync(ptr,0)
    try:
        if d["action"]=="key":
            if not 1<=len(d["keys"])<=6:raise ValueError("Проверьте сочетание.")
            chord(d["keys"])
        elif d["action"]=="type":
            text=d["text"][:4096]
            # Temporary X11 mapping for characters absent from the active layout.
            x.XGetKeyboardMapping.restype=C.POINTER(C.c_ulong)
            width=C.c_int()
            original=x.XGetKeyboardMapping(ptr,255,1,C.byref(width))
            if not original or not 1<=width.value<=64:raise RuntimeError("Не удалось прочитать раскладку.")
            try:
                for ch in text:
                    if ch in "\n\t":
                        chord(["Return" if ch=="\n" else "Tab"])
                        continue
                    sym=ord(ch) if ord(ch)<256 else 0x1000000+ord(ch)
                    keys=(C.c_ulong*width.value)(*([sym]*width.value))
                    x.XChangeKeyboardMapping(ptr,255,width.value,keys,1)
                    x.XSync(ptr,0)
                    send(255,1);send(255,0)
                    x.XSync(ptr,0)
                    time.sleep(.012)
            finally:
                x.XChangeKeyboardMapping(ptr,255,width.value,original,1)
                x.XFree(original)
        elif d["action"]=="pointer":
            n=x.XDefaultScreen(ptr)
            if "x" in d:
                pos=lambda key,amount: int(max(0,min(1,float(d[key])))*(amount-1))
                if window:
                    win=C.c_ulong(int(window))
                    root,child=C.c_ulong(),C.c_ulong()
                    left,top=C.c_int(),C.c_int()
                    width,height,border,depth=C.c_uint(),C.c_uint(),C.c_uint(),C.c_uint()
                    if not x.XGetGeometry(ptr,win,C.byref(root),C.byref(left),C.byref(top),C.byref(width),
                                          C.byref(height),C.byref(border),C.byref(depth)):
                        raise RuntimeError("Окно приложения недоступно.")
                    if not x.XTranslateCoordinates(ptr,win,root,pos("x",width.value),pos("y",height.value),
                                                   C.byref(left),C.byref(top),C.byref(child)):
                        raise RuntimeError("Не удалось определить положение окна.")
                    test.XTestFakeMotionEvent(ptr,n,left.value,top.value,0)
                else:test.XTestFakeMotionEvent(ptr,n,pos("x",x.XDisplayWidth(ptr,n)),pos("y",x.XDisplayHeight(ptr,n)),0)
            elif "dx" in d:
                test.XTestFakeRelativeMotionEvent(ptr,int(d["dx"]),int(d["dy"]),0)
            button=int(d.get("button",0))
            if button in (1,2,3,4,5):
                test.XTestFakeButtonEvent(ptr,button,1,0)
                test.XTestFakeButtonEvent(ptr,button,0,0)
        else:raise ValueError("Неизвестный способ ввода.")
        x.XSync(ptr,0)
        return True
    finally:x.XCloseDisplay(ptr)

if __name__=="__main__":
    try:print(json.dumps(execute(json.loads(base64.b64decode(sys.argv[1])))))
    except Exception as e:print(json.dumps({"error":str(e)[:250]}))
