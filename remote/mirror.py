"""NV12 frames from the SteamVR RGB loopback. Run in an isolated child of iris.py."""
import ctypes as C
import mmap
import os
from pathlib import Path
import select
import stat
import struct
import sys
import time

# Only this loopback layout is known to work. All others use the FFmpeg reader.
WIDTH, HEIGHT = 1920, 1080
STRIDE = WIDTH * 3
IMAGE_SIZE = STRIDE * HEIGHT
CAPTURE, MMAP, ERROR_FRAME = 1, 1, 0x40
# Linux 64-bit little-endian video4linux ABI. No S_FMT or S_PARM on the mirror.
G_FMT, REQBUFS, QUERYBUF = 0xc0d05604, 0xc0145608, 0xc0585609
QBUF, DQBUF, STREAMON, STREAMOFF = 0xc058560f, 0xc0585611, 0x40045612, 0x40045613

class Buffer(C.Structure):
    _fields_ = [
        ("index", C.c_uint), ("type", C.c_uint), ("used", C.c_uint),
        ("flags", C.c_uint), ("field", C.c_uint),
        ("seconds", C.c_long), ("micros", C.c_long), ("timecode", C.c_byte * 16),
        ("sequence", C.c_uint), ("memory", C.c_uint), ("offset", C.c_uint),
        ("padding", C.c_uint), ("length", C.c_uint), ("reserved", C.c_uint),
        ("request_fd", C.c_int),
    ]

def geometry(mode, width):
    if mode not in ("eye", "eyeLeft", "eyeRight") or width not in (960, 1280, 1920):
        raise ValueError("Unsupported mirror geometry")
    half = mode != "eye"
    return (WIDTH // 2 if half else WIDTH, STRIDE // 2 if mode == "eyeRight" else 0,
            width // 2 if half else width, width * 9 // 16)

def address(buf):
    return C.addressof(C.c_ubyte.from_buffer(buf))

def load_yuv():
    lib = C.CDLL("libyuv.so")
    ptr, num = C.c_void_p, C.c_int
    lib.RAWToI420.argtypes = [ptr, num] * 4 + [num, num]
    lib.RAWToI420.restype = num
    lib.I420Scale.argtypes = ([ptr, num] * 3 + [num, num]) * 2 + [num]
    lib.I420Scale.restype = num
    lib.MergeUVPlane.argtypes = [ptr, num] * 3 + [num, num]
    lib.MergeUVPlane.restype = None
    return lib

class Converter:
    """Allocate once per session. At native size write luma directly to NV12."""
    def __init__(self, mode, width):
        sw, self.offset, w, h = geometry(mode, width)
        self.width, self.height = w, h
        self.lib = load_yuv()
        self.frame = bytearray(w*h*3//2)
        self.chroma = bytearray(w*h//2)
        y, u = address(self.frame), address(self.chroma)
        self.dest = (y, w, u, w//2, u+w*h//4, w//2, w, h)
        self.merge = (*self.dest[2:6], y+w*h, w, w//2, h//2)
        self.src = self.dest
        if sw != w:
            size = sw*HEIGHT
            self.full = bytearray(size*3//2)
            a = address(self.full)
            self.src = (a, sw, a+size, sw//2, a+size+size//4, sw//2, sw, HEIGHT)

    def convert(self, rgb):
        if len(rgb) < IMAGE_SIZE:
            raise ValueError("Incomplete RGB frame")
        # RGB3 is RGB in memory (libyuv RAW). Keep the original row stride for one eye.
        if self.lib.RAWToI420(address(rgb)+self.offset, STRIDE, *self.src):
            raise RuntimeError("RGB conversion failed")
        if self.src is not self.dest and self.lib.I420Scale(*self.src, *self.dest, 2):  # bilinear
            raise RuntimeError("I420 scale failed")
        self.lib.MergeUVPlane(*self.merge)

class FrameClock:
    """Choose one frame per output interval, without duplicating slow input."""
    def __init__(self, fps):
        if fps not in (15, 30, 45, 60):
            raise ValueError("Unsupported mirror frame rate")
        self.fps, self.base, self.last = fps, None, -1

    def accept(self, timestamp):
        if self.base is None or timestamp < self.previous:
            self.base, self.last = timestamp, -1
        self.previous = timestamp
        tick = ((timestamp-self.base)*self.fps+500000)//1000000
        if tick <= self.last:
            return False
        self.last = tick
        return True

def check_format(fmt):
    w, h, pix, _, stride, size = struct.unpack_from("=II4sIII", fmt, 8)
    if (w, h, pix, stride, size) != (WIDTH, HEIGHT, b"RGB3", STRIDE, IMAGE_SIZE):
        raise ValueError("Unsupported loopback format")

def open_mirror(dev):
    if sys.platform != "linux" or sys.byteorder != "little" or C.sizeof(Buffer) != 88:
        raise OSError("Unsupported capture ABI")
    name = Path(dev).name
    if dev != "/dev/"+name or not name.startswith("video") or not name[5:].isdigit():
        raise ValueError("Invalid input node")
    node = Path("/sys/class/video4linux")/name
    if (node/"name").read_text().strip() != "SteamVR":
        raise ValueError("Not the SteamVR mirror")
    fd = os.open(dev, os.O_RDWR | os.O_NONBLOCK | os.O_CLOEXEC | os.O_NOFOLLOW)
    try:
        # Revalidate the open character device in case nodes changed during lookup.
        device = os.fstat(fd)
        identity = f"{os.major(device.st_rdev)}:{os.minor(device.st_rdev)}"
        if (not stat.S_ISCHR(device.st_mode) or (node/"dev").read_text().strip() != identity
                or (node/"name").read_text().strip() != "SteamVR"):
            raise OSError("Mirror changed")
        return fd
    except BaseException:
        os.close(fd)
        raise

def capture(fd, clock, converter):
    import fcntl
    def io(code, buf):
        fcntl.ioctl(fd, code, buf, True)

    fmt = bytearray(208)
    struct.pack_into("=I", fmt, 0, CAPTURE)
    io(G_FMT, fmt)
    check_format(fmt)
    pool = bytearray(struct.pack("=5I", 8, CAPTURE, MMAP, 0, 0))
    io(REQBUFS, pool)
    count = struct.unpack_from("=I", pool)[0]
    if not 2 <= count <= 32:
        raise OSError("Invalid mirror buffer count")
    stream_type = bytearray(struct.pack("=I", CAPTURE))
    buffers = []
    streaming = False
    try:
        for i in range(count):
            buf = Buffer(index=i, type=CAPTURE, memory=MMAP)
            io(QUERYBUF, buf)
            if not IMAGE_SIZE <= buf.length <= IMAGE_SIZE+65536:
                raise OSError("Invalid mirror buffer length")
            buffers.append(mmap.mmap(fd, buf.length, flags=mmap.MAP_SHARED,
                                     prot=mmap.PROT_READ | mmap.PROT_WRITE, offset=buf.offset))
            io(QBUF, buf)
        io(STREAMON, stream_type)
        streaming = True
        first = True
        while select.select([fd], [], [], 3)[0]:
            buf = Buffer(type=CAPTURE, memory=MMAP)
            try:
                io(DQBUF, buf)
            except BlockingIOError:
                continue
            try:
                if buf.index >= count or buf.used < IMAGE_SIZE or buf.flags & ERROR_FRAME:
                    continue
                stamp = buf.seconds*1000000 + buf.micros
                if not clock.accept(stamp if stamp > 0 else time.monotonic_ns()//1000):
                    continue
                converter.convert(buffers[buf.index])
            finally:
                # The producer must get its buffer back even if Iris or SSH is blocked.
                io(QBUF, buf)
            if first:
                print("FCC_NV12", converter.width, converter.height, file=sys.stderr, flush=True)
                first = False
            data = memoryview(converter.frame)
            while data:
                data = data[os.write(1, data):]
    finally:
        if streaming:
            try: io(STREAMOFF, stream_type)
            except OSError: pass
        for buf in buffers:
            buf.close()

def main(dev, mode, width, fps):
    import fcntl
    converter = Converter(mode, width)
    clock = FrameClock(fps)
    try: fcntl.fcntl(1, fcntl.F_SETPIPE_SZ, 512*1024)
    except (AttributeError, OSError): pass
    fd = open_mirror(dev)
    try: capture(fd, clock, converter)
    finally: os.close(fd)

if __name__ == "__main__":
    try: main(sys.argv[1], sys.argv[2], int(sys.argv[3]), int(sys.argv[4]))
    except BrokenPipeError: pass
    except Exception: sys.exit(1)
