"""Read the SteamVR loopback or the selected user display, never a camera."""
import base64
import json
import os
from pathlib import Path
import subprocess
import sys

if "displays" not in globals():
    from display_targets import displays,parse_displays
if "stream_iris" not in globals():
    from iris import stream_iris, IrisUnavailable

def source(mode,fps=24):
    if mode.startswith("eye"):
        for node in Path("/sys/class/video4linux").glob("video*/name"):
            if node.read_text().strip()=="SteamVR":
                return ["-f","v4l2","-i","/dev/"+node.parent.name]
        raise RuntimeError("Видеовыход SteamVR недоступен. Запустите SteamVR.")
    if mode not in ("desktop","app"):raise ValueError("Укажите источник изображения.")
    targets=displays()
    args=["-f","x11grab","-framerate",str(fps)]
    if mode=="app" and "window" in targets:
        return args+["-window_id",targets["window"],"-i",targets["desktop"]]
    if mode not in targets:raise RuntimeError("Источник изображения недоступен.")
    return args+["-i",targets[mode]]

def crop_filter(mode):
    return {"eyeLeft":"crop=iw/2:ih:0:0,","eyeRight":"crop=iw/2:ih:iw/2:0,"}.get(mode,"")

class VideoPlan:
    """Capture, geometry and audio are the same for either H.264 encoder."""
    def __init__(self,req):
        mode=req["source"]
        self.mode=mode
        self.encoder=req.get("encoder","auto")
        if self.encoder not in ("auto","iris","cpu"):
            raise ValueError("Недопустимый кодировщик.")
        self.duration=0 if req.get("broadcast") else max(1,min(10800,int(req["seconds"])))
        silent=not self.duration and req.get("silent",False)
        if self.duration:
            fps,width,kbps=(30 if mode.startswith("eye") else 24),1920,10000
        else:
            fps,width,kbps=(req.get(k,v) for k,v in (("fps",60),("width",1920),("bitrate",10000)))
            if any(type(n) is not int for n in (fps,width,kbps)) or fps not in (15,30,45,60) or width not in (960,1280,1920) or kbps not in (2400,5000,10000):
                raise ValueError("Недопустимые параметры трансляции.")
        self.fps,self.width,self.kbps=fps,width,kbps
        self.key=45 if self.duration else fps//(5 if silent else 2)
        self.audio=[]
        self.video=["-thread_queue_size","8",*source(mode,fps)]
        if not silent:
            sink=subprocess.check_output(["pactl","get-default-sink"],text=True,timeout=4).strip()
            if not sink:raise RuntimeError("Выход звука гарнитуры недоступен.")
            self.audio=["-thread_queue_size","32","-f","pulse","-fragment_size","3840","-i",sink+".monitor"]
        # VFR caps the rate without padding a slow or sleeping SteamVR mirror.
        self.limit=f"select='isnan(prev_selected_t)+gt(round(t*{fps}),round(prev_selected_t*{fps}))'," if mode.startswith("eye") else ""
        scale=f"scale={width}:{width*9//16}:force_original_aspect_ratio=decrease:force_divisible_by=2:flags=fast_bilinear,setsar=1"
        self.filters=crop_filter(mode)+("scale=trunc(iw/2)*2:trunc(ih/2)*2" if self.duration else scale)
        self.output=["-t",str(self.duration)] if self.duration else []
        if self.audio:self.output+=["-c:a","aac","-ac","2","-ar","48000","-af","aresample=async=1:first_pts=0","-b:a","128k"]
        self.output+=["-movflags","+frag_keyframe+empty_moov+default_base_moof","-flush_packets","1","-f","mp4","pipe:1"]

    def software(self):
        fps,width,kbps=self.fps,self.width,self.kbps
        args=["ffmpeg","-v","error","-nostdin","-hide_banner","-filter_threads","2"]
        # Open Pulse before the live capture. Waiting for Pulse with V4L2
        # already open ties up the mirror's buffers and starves video.
        audio_first="pulse" in self.audio
        args+=self.audio+self.video if audio_first else self.video+self.audio
        args+=["-map","1:v:0" if audio_first else "0:v:0"]
        if self.audio:args+=["-map","0:a:0" if audio_first else "1:a:0"]
        if self.duration:
            return args+["-vf",self.filters,"-c:v","libx264","-preset","ultrafast","-pix_fmt","yuv420p",
                         "-threads","4","-g",str(self.key),*self.output]
        level=("4.2" if fps>30 else "4.0") if width==1920 else ("3.2" if fps>30 else "3.1")
        key=str(self.key)
        return args+["-vf",self.limit+self.filters,"-enc_time_base",f"1:{fps}","-fps_mode","vfr",
               "-c:v","libx264","-preset","ultrafast","-tune","zerolatency","-profile:v","baseline","-level:v",level,
               "-threads","3","-pix_fmt","yuv420p","-g",key,"-keyint_min",key,"-sc_threshold","0",
               "-x264-params",f"fps={fps}/1:force-cfr=0",
               "-force_key_frames","expr:if(isnan(prev_forced_t),1,gte(t,prev_forced_t+0.6))",
               "-b:v",f"{kbps}k","-maxrate",f"{kbps}k","-bufsize",f"{kbps//2}k",*self.output]

def broadcast(req):
    return VideoPlan({**req,"broadcast":True}).software()

def command(req):
    if req.get("broadcast") or req.get("record"):return VideoPlan(req).software()
    mode=req["source"]
    return ["ffmpeg","-v","error","-hide_banner","-thread_queue_size","8",*source(mode),
            "-vf",crop_filter(mode)+"fps=12,scale=960:-2","-threads","2","-q:v","5","-f","mjpeg","pipe:1"]

def stream(req):
    if not (req.get("broadcast") or req.get("record")):
        return os.execvp("ffmpeg",command(req))
    plan=VideoPlan(req)
    if plan.encoder!="cpu":
        try:return stream_iris(plan)
        except IrisUnavailable:
            if plan.encoder=="iris":sys.exit(72)
    os.execvp("ffmpeg",plan.software())

if __name__=="__main__":
    try:
        request=json.loads(base64.b64decode(sys.argv[1]))
        if request.get("action")=="sources":
            result=displays()
            print(json.dumps({"desktop":"desktop" in result,"app":"app" in result or "window" in result}))
        else:stream(request)
    except Exception as exc:sys.exit(str(exc))
