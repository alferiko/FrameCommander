"""Panoramic playback and desktop mirroring in a normal SteamOS SDL window."""
import base64
import json
import math
import os
from pathlib import Path
import re
import select
import shutil
import signal
import stat
import subprocess
import sys
import tempfile
import threading
import time


def picture_filter(angle,stereo,fov,yaw=0,pitch=0):
    if angle not in (180,360) or stereo not in ("mono","tb","sbs") or not 60<=fov<=120:
        raise ValueError("Проверьте формат видео.")
    # Show the left eye when the input contains two views. A rectilinear
    # viewport needs the vertical field of view of the same perspective.
    vertical=math.degrees(2*math.atan(math.tan(math.radians(fov/2))*9/16))
    crop={"sbs":"crop=iw/2:ih:0:0,","tb":"crop=iw:ih/2:0:0,"}.get(stereo,"")
    projection="he" if angle==180 else "e"
    return (f"fps=24,{crop}v360=input={projection}:output=flat:w=960:h=540:"
            f"h_fov={fov}:v_fov={vertical:.3f}:yaw={yaw}:pitch={pitch},setsar=1")


def turn(angle,yaw,pitch,key):
    if key=="c":return 0,0
    yaw+={"l":-20,"r":20}.get(key,0)
    pitch+={"u":15,"d":-15}.get(key,0)
    yaw=max(-90,min(90,yaw)) if angle==180 else (yaw+180)%360-180
    return yaw,max(-90,min(90,pitch))


def signal_status(**fields):
    print("FCC "+json.dumps(fields),flush=True)


def temporary_video(size):
    cache=Path.home()/".cache"
    if size<=0 or not cache.is_dir() or shutil.disk_usage(cache).free<size+(256<<20):
        raise RuntimeError("Для временного видео недостаточно места в домашней папке гарнитуры.")
    # An unnamed file is released even when the SSH process terminates.
    result=tempfile.TemporaryFile(dir=cache)
    while size:
        block=sys.stdin.buffer.read(min(1<<18,size))
        if not block:raise EOFError("Передача прервана.")
        result.write(block)
        size-=len(block)
    result.seek(0)
    return result


def open_video(req):
    if req["source"]=="upload":return temporary_video(int(req["size"]))
    path=Path(req["remote"])
    if not path.is_absolute() or path.suffix.lower() not in (".mp4",".m4v",".mov",".webm",".mkv") or not path.is_file():
        raise ValueError("Укажите полный путь к видео на гарнитуре.")
    video=os.fdopen(os.open(path,os.O_RDONLY|os.O_NOFOLLOW|os.O_NONBLOCK),"rb")
    if not stat.S_ISREG(os.fstat(video.fileno()).st_mode):
        video.close()
        raise ValueError("Выберите обычный видеофайл.")
    return video


def environment():
    env=os.environ.copy()
    lines=subprocess.run(["systemctl","--user","show-environment"],capture_output=True,timeout=4,text=True).stdout
    for line in lines.splitlines():
        key,_,value=line.partition("=")
        if key in ("DISPLAY","XAUTHORITY","PULSE_SERVER","XDG_RUNTIME_DIR","XDG_CURRENT_DESKTOP"):env[key]=value
    if not re.fullmatch(r":\d+(\.\d+)?",env.get("DISPLAY","")):
        raise RuntimeError("Нет доступного экрана SteamOS. Откройте сеанс рабочего стола на гарнитуре.")
    env.update(SDL_VIDEODRIVER="x11",SDL_RENDER_DRIVER="software")
    return env


def shutdown(child):
    if child.poll() is not None:return
    try:
        child.send_signal(signal.SIGCONT)
        child.terminate()
        try:child.wait(timeout=2)
        except subprocess.TimeoutExpired:
            child.kill()
            child.wait()
    except ProcessLookupError:pass


def player():
    return ["ffplay","-hide_banner","-loglevel","error","-nostats","-autoexit","-cpucount","2",
            "-window_title","Frame Commander","-x","1280","-y","720","-framedrop"]


def desktop_args(title):
    # The stream is consecutive JPEGs with no container or external audio clock.
    # Convert before SDL uploads the texture rather than relying on YUV support.
    return ["ffplay","-hide_banner","-loglevel","info","-nostats","-autoexit","-cpucount","2",
            "-window_title",title,"-x","1280","-y","720","-an","-sync","video","-noframedrop",
            "-probesize","32768","-analyzeduration","100000","-framerate","12","-f","mjpeg",
            "-vf","format=bgra,showinfo=checksum=0","-i","pipe:0"]


def xprop(env,*args):
    try:
        result=subprocess.run(["xprop",*args],env=env,stdin=subprocess.DEVNULL,
                              capture_output=True,text=True,timeout=1,errors="replace")
        return result.stdout if result.returncode==0 else ""
    except (OSError,subprocess.TimeoutExpired):return ""


def number(props,name):
    match=re.search(r"^"+re.escape(name)+r"(?:\([^)]*\))?\s*=\s*(\d+)",props,re.M)
    return int(match[1]) if match else None


def tag_player(env,title,pid,app_id):
    # Only the window just created by this child is eligible. Never change root
    # properties, the Steam client, a game or the user's desktop session.
    target=("-name",title)
    props=xprop(env,*target,"_NET_WM_PID","STEAM_GAME")
    if number(props,"_NET_WM_PID")!=pid:return False
    current=number(props,"STEAM_GAME")
    if current==app_id:return True
    if current:return False
    xprop(env,*target,"-f","STEAM_GAME","32c","-set","STEAM_GAME",str(app_id))
    updated=xprop(env,*target,"_NET_WM_PID","STEAM_GAME")
    return number(updated,"_NET_WM_PID")==pid and number(updated,"STEAM_GAME")==app_id


def decoded_frames(log,counts):
    # ffplay stays alive even when it never receives a decodable frame.
    # Drain stderr continuously. Forward counts only, never raw diagnostic text.
    for line in log:
        if b"showinfo" in line and re.search(rb"\bn:\s*\d+\s+pts:",line):
            counts[0]+=1


def desktop(env,pattern=False):
    env=env.copy()
    env.pop("SDL_RENDER_DRIVER",None)
    env["SDL_VIDEO_X11_NET_WM_BYPASS_COMPOSITOR"]="0"
    root=xprop(env,"-root","GAMESCOPE_FOCUSED_APP","GAMESCOPE_FOCUS_DISPLAY")
    gamescope=("gamescope" in env.get("XDG_CURRENT_DESKTOP","").lower()
               or bool(re.search(r"^GAMESCOPE_FOCUS(?:ED_APP|_DISPLAY)\(",root,re.M)))
    title="Frame Commander - "+str(os.getpid())
    child=subprocess.Popen(desktop_args(title),stdin=sys.stdin.buffer,stdout=subprocess.DEVNULL,
                           stderr=subprocess.PIPE,env=env)
    counts=[0]
    monitor=threading.Thread(target=decoded_frames,args=(child.stderr,counts),daemon=True)
    monitor.start()
    app_id=0x46430000 | (child.pid & 0xffff)
    registered=False
    focused=None
    last_frame=last_report=time.monotonic()
    deadline=last_frame+15 if pattern else None
    next_check=0
    previous=reported=0
    try:
        while child.poll() is None:
            time.sleep(.1)
            now=time.monotonic()
            if deadline and now>=deadline:return
            frames=counts[0]
            if frames!=previous:
                previous=frames
                last_frame=now
            elif now-last_frame>10:
                raise RuntimeError("Гарнитура не получает новые кадры с ПК. Проверьте соединение и выбранный монитор.")
            if not frames:continue
            if gamescope and now>=next_check:
                if not registered:registered=tag_player(env,title,child.pid,app_id)
                current=number(xprop(env,"-root","GAMESCOPE_FOCUSED_APP"),"GAMESCOPE_FOCUSED_APP")
                focused=None if current is None else current==app_id
                next_check=now+(3 if registered else 1)
            if frames>reported and (not reported or now-last_report>=.8):
                fps=round((frames-reported)/(now-last_report),1) if reported else 0
                signal_status(playing=True,frames=frames,fps=fps,gamescope=gamescope,
                              registered=registered,focused=focused)
                reported=frames
                last_report=now
        if child.returncode or not reported:
            raise RuntimeError("Не удалось вывести кадры в окно SteamOS. Проверьте доступность экрана и ffplay.")
    finally:
        shutdown(child)
        monitor.join(timeout=1)
        child.stderr.close()


def play(req,env,video):
    fd=video.fileno()
    src=f"/proc/self/fd/{fd}"
    local=["-protocol_whitelist","file","-format_whitelist","mov,matroska,webm"]
    probe=subprocess.run(["ffprobe","-v","error",*local,"-select_streams","v:0","-show_entries",
                          "stream=index:format=duration","-of","json",src],pass_fds=(fd,),capture_output=True,
                          stdin=subprocess.DEVNULL,timeout=12)
    data=json.loads(probe.stdout or b"{}")
    if probe.returncode or not data.get("streams"):raise ValueError("Видеодорожка не найдена или формат не поддерживается.")
    duration=float(data.get("format",{}).get("duration",0))
    if not math.isfinite(duration) or duration<0:duration=0
    paused=False
    pos=yaw=pitch=0
    angle=int(req["angle"])
    while True:
        vf=picture_filter(angle,req["stereo"],int(req["fov"]),yaw,pitch)
        args=player()+local+["-vf",vf]
        if pos>0:args+=["-ss",f"{pos:.3f}"]
        if not req.get("sound"):args.append("-an")
        child=subprocess.Popen([*args,"-i",src],stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL,
                               stderr=subprocess.DEVNULL,env=env,pass_fds=(fd,))
        stamp=time.monotonic()
        try:
            time.sleep(.25)
            while child.poll() is None:
                now=time.monotonic()
                if not paused:pos+=now-stamp
                stamp=now
                signal_status(playing=True,duration=int(duration),position=int(pos),paused=paused,yaw=yaw,pitch=pitch)
                if not select.select([sys.stdin],[],[],.65)[0]:continue
                command=os.read(sys.stdin.fileno(),128)
                if not command:return
                changed=False
                for key in command.decode("ascii","ignore"):
                    if key=="q":return
                    if key in ("p","s"):
                        paused=key=="p"
                        child.send_signal(signal.SIGSTOP if paused else signal.SIGCONT)
                        stamp=time.monotonic()
                    if not paused and key in "lrudc<>":
                        if key in "<>":pos=max(0,min(max(0,duration-1),pos+(15 if key==">" else -15)))
                        else:yaw,pitch=turn(angle,yaw,pitch,key)
                        changed=True
                if changed:break
            else:
                if child.returncode:raise RuntimeError("Окно видео недоступно. Проверьте сеанс SteamOS и поддержку v360 в FFmpeg.")
                return
        finally:shutdown(child)


def main(req):
    def interrupted(*args):raise SystemExit(0)
    for sig in (signal.SIGINT,signal.SIGTERM,signal.SIGHUP):signal.signal(sig,interrupted)
    env=environment()
    if not shutil.which("ffplay"):raise RuntimeError("В этой версии SteamOS нет проигрывателя ffplay.")
    signal_status(ready=True)
    if req["source"]=="desktop":desktop(env,req.get("pattern",False))
    else:
        with open_video(req) as f:play(req,env,f)
    signal_status(ended=True)


if __name__=="__main__":
    try:main(json.loads(base64.b64decode(sys.argv[1])))
    except (RuntimeError,EOFError) as exc:signal_status(error=str(exc))
    except ValueError:signal_status(error="Проверьте путь, параметры видео и формат файла.")
    except (OSError,subprocess.SubprocessError):signal_status(error="Не удалось открыть видео. Проверьте доступ к файлу и экрану SteamOS.")
