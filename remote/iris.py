"""SteamOS Qualcomm Iris H.264. No device reconfiguration outside our V4L2 session."""
import os
from pathlib import Path
import re
import select
import shutil
import signal
import subprocess
import sys
import time

class IrisUnavailable(Exception):
    """No bytes have been published. A different encoder may safely start."""

def iris_device(root=Path("/sys/class/video4linux")):
    if not shutil.which("v4l2-ctl") or not shutil.which("stdbuf"):return None
    for node in root.glob("video*/name"):
        try:
            if node.read_text().strip()!="qcom-iris-encoder":continue
            dev="/dev/"+node.parent.name
            if os.access(dev,os.R_OK|os.W_OK):return dev
        except OSError:continue
    return None

def iris_capture(plan):
    return ["ffmpeg","-hide_banner","-nostdin","-nostats","-loglevel","info","-filter_threads","2",
            *plan.video,"-an","-vf",plan.limit+plan.filters+",format=nv12",
            "-enc_time_base",f"1:{plan.fps}","-fps_mode","vfr","-c:v","rawvideo","-threads","1",
            "-pix_fmt","nv12","-f","rawvideo","pipe:1"]

def mirror_capture(plan):
    if plan.mode not in ("eye","eyeLeft","eyeRight") or "v4l2" not in plan.video:
        return None
    script=globals().get("MIRROR_SOURCE")
    if script is None:
        try:script=Path(__file__).with_name("mirror.py").read_text(encoding="utf-8")
        except (NameError,OSError):return None
    return [sys.executable,"-I","-u","-c",script,plan.video[-1],plan.mode,
            str(plan.width),str(plan.fps),"fcc-mirror"]

def mirror_size(log,plan):
    # The worker acknowledges only after processing the first real frame.
    if b"\n" not in log:return None
    width=plan.width if plan.mode=="eye" else plan.width//2
    height=plan.width*9//16
    if log.split(b"\n",1)[0]!=f"FCC_NV12 {width} {height}".encode():
        raise IrisUnavailable()
    return width,height

def iris_size(log):
    # Read the OUTPUT geometry after per-eye cropping and aspect fitting.
    # Neither the mirror nor an X11 window has a guaranteed aspect ratio.
    match=re.search(rb"Video: rawvideo[^\n]*?nv12[^\n]*?\b(\d+)x(\d+)(?=[\s,])",log.partition(b"Output #")[2])
    if match:return int(match[1]),int(match[2])

def iris_encode(plan,dev,width,height):
    # SteamOS Iris uses a 30 Hz rate-control clock (S_PARM unsupported).
    # Budget bits per submitted picture. GOP size counts P frames between IDRs.
    bitrate=round(plan.kbps*1000*30/plan.fps)
    fmt=f"width={width},height={height}"
    # v4l2-ctl packs visible NV12 rows into the padded Iris planes using crop.
    return ["stdbuf","-o0","v4l2-ctl","-d",dev,f"--set-fmt-video-out={fmt},pixelformat=NV12",
            f"--set-selection-output=target=crop,{fmt}",f"--set-fmt-video={fmt},pixelformat=H264",
            f"--set-ctrl=video_bitrate_mode=1,video_bitrate={bitrate},video_gop_size={plan.key-1},video_b_frames=0",
            "--stream-mmap=6","--stream-out-mmap=4","--stream-from=-","--stream-to=-"]

def iris_mux(plan,direct=False):
    # Annex B has no per-frame timestamps. Use arrival times so a slow mirror
    # doesn't run ahead of Pulse or turn a 30 Hz source into 60 Hz playback.
    args=["ffmpeg","-hide_banner","-nostdin","-v","error"]
    audio_first="pulse" in plan.audio
    if audio_first:args+=["-probesize","32","-analyzeduration","1",*plan.audio]
    args+=["-thread_queue_size","8","-fflags","+genpts","-probesize","32","-analyzeduration","1",
           "-use_wallclock_as_timestamps","1","-framerate",str(plan.fps),"-f","h264","-i","pipe:0"]
    if plan.audio and not audio_first:args+=["-re",*plan.audio]
    args+=["-map","1:v:0" if audio_first else "0:v:0"]
    if plan.audio:args+=["-map","0:a:0" if audio_first else "1:a:0","-shortest"]
    comment="comment=Qualcomm Iris"+(" (libyuv)" if direct else "")
    return args+["-c:v","copy","-metadata",comment,*plan.output]

def iris_ready(data):
    # Publish a single MP4 only after a complete first fragment. No software
    # fallback is allowed once a client has received the hardware header.
    offset=0
    for kind in (b"ftyp",b"moov",b"moof",b"mdat"):
        if offset+8>len(data):return False
        length=int.from_bytes(data[offset:offset+4],"big")
        if length<=8 or length>8<<20 or data[offset+4:offset+8]!=kind:raise IrisUnavailable()
        if offset+length>len(data):return False
        if kind==b"moov" and b"avcC" not in data[offset:offset+length]:raise IrisUnavailable()
        offset+=length
    return True

def stream_iris(plan):
    dev=iris_device()
    if not dev:raise IrisUnavailable()
    direct=mirror_capture(plan)
    if direct:
        # A missing libyuv or a different mirror ABI must not disable Iris.
        # Retry only during startup; never splice two MP4 streams together.
        try:return iris_session(plan,dev,direct,True)
        except IrisUnavailable:pass
    return iris_session(plan,dev,iris_capture(plan),False)

def iris_session(plan,dev,capture,direct):
    children=[]
    def spawn(args,stdin,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL):
        proc=subprocess.Popen(args,stdin=stdin,stdout=stdout,stderr=stderr,bufsize=0,
            env={**os.environ,"LC_ALL":"C","AV_LOG_FORCE_NOCOLOR":"1"})
        children.append(proc)
        return proc
    def stop(*_):
        raise SystemExit(0)
    handlers={sig:signal.signal(sig,stop) for sig in (signal.SIGHUP,signal.SIGINT,signal.SIGTERM)}
    started=False
    try:
        # The FFmpeg v4l2m2m wrapper cannot negotiate Iris planes on this OS.
        # Pipe the raw and compressed data locally. Only MP4 goes over SSH.
        # Open the audio monitor first. Otherwise probing Pulse while the
        # mirror is running can block the raw pipe and exhaust V4L2 buffers.
        mux=spawn(iris_mux(plan,direct),subprocess.PIPE)
        cap=spawn(capture,subprocess.DEVNULL,stderr=subprocess.PIPE)
        deadline=time.monotonic()+(5 if plan.duration else 3)
        log=bytearray()
        while not (size:=(mirror_size(log,plan) if direct else iris_size(log))):
            remaining=deadline-time.monotonic()
            if remaining<=0 or len(log)>65536 or not select.select([cap.stderr],[],[],remaining)[0]:
                raise IrisUnavailable()
            part=os.read(cap.stderr.fileno(),8192)
            if not part:raise IrisUnavailable()
            log.extend(part)
        spawn(iris_encode(plan,dev,*size),cap.stdout,mux.stdin)
        cap.stdout.close()
        mux.stdin.close()
        pending=bytearray()
        pipes=[mux.stdout,cap.stderr]
        while True:
            remaining=deadline-time.monotonic()
            if remaining<=0:raise TimeoutError()
            ready=select.select(pipes,[],[],remaining)[0]
            if cap.stderr in ready and not os.read(cap.stderr.fileno(),65536):pipes.remove(cap.stderr)
            if mux.stdout not in ready:continue
            data=os.read(mux.stdout.fileno(),65536)
            if not data:
                if not started:raise IrisUnavailable()
                if not plan.duration or mux.wait(timeout=1)!=0:raise RuntimeError("Iris stopped")
                return
            if not started:
                pending.extend(data)
                if len(pending)>10<<20:raise IrisUnavailable()
                if not iris_ready(pending):continue
                started=True
                data,pending=pending,None
            deadline=time.monotonic()+8
            view=memoryview(data)
            while view:view=view[os.write(1,view):]
    except (OSError,subprocess.SubprocessError) as err:
        if started:raise
        raise IrisUnavailable() from err
    finally:
        for sig,old in handlers.items():signal.signal(sig,old)
        # Once the SSH pipe is closed there is no consumer for a final flush.
        # Stop the mux first, including its independent Pulse/sine input.
        for p in children:
            if p.poll() is None:p.terminate()
        for p in reversed(children):
            try:p.wait(timeout=.5)
            except subprocess.TimeoutExpired:p.kill();p.wait()
            if p.stdin:p.stdin.close()
            if p.stdout:p.stdout.close()
            if p.stderr:p.stderr.close()
