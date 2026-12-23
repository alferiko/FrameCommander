"""One screen, no audio. stdout carries a little-endian length and one JPEG per frame."""
import os
import secrets
import struct
import sys

import gi

gi.require_version("Gst", "1.0")
from gi.repository import Gio, GLib, Gst

PORTAL = "org.freedesktop.portal.Desktop"
PATH = "/org/freedesktop/portal/desktop"
CAST = "org.freedesktop.portal.ScreenCast"
FLAGS = Gio.DBusCallFlags.NONE
V = GLib.Variant


def request(bus, method, signature, *args, **options):
    # Subscribe to the predictable per-request path *before* calling the portal:
    # some compositors answer CreateSession immediately.
    token = "fcc_" + secrets.token_hex(16)
    sender = bus.get_unique_name()[1:].replace(".", "_")
    path = f"{PATH}/request/{sender}/{token}"
    options["handle_token"] = V("s", token)
    loop = GLib.MainLoop()
    response = []

    def done(_bus, _name, _path, _iface, _signal, params):
        response.extend(params.unpack())
        loop.quit()

    sub = bus.signal_subscribe(PORTAL, "org.freedesktop.portal.Request", "Response",
                               path, None, Gio.DBusSignalFlags.NONE, done)
    try:
        handle = bus.call_sync(PORTAL, PATH, CAST, method,
                               V(signature, (*args, options)), None, FLAGS, 15000, None)
        if handle.unpack()[0] != path:
            raise SystemExit(11)
        if not response:
            loop.run()
    finally:
        bus.signal_unsubscribe(sub)
    code, data = response
    if code:
        raise SystemExit(10 if code == 1 else 11)
    return data


def portal_source(bus):
    session = request(bus, "CreateSession", "(a{sv})",
                      session_handle_token=V("s", "fcc_" + secrets.token_hex(16)))["session_handle"]
    closed = False

    def on_close(*_args):
        nonlocal closed
        closed = True

    def check():
        if closed or bus.is_closed():
            raise SystemExit(10)

    bus.signal_subscribe(PORTAL, "org.freedesktop.portal.Session", "Closed", session,
                         None, Gio.DBusSignalFlags.NONE, on_close)
    props = bus.call_sync(PORTAL, PATH, "org.freedesktop.DBus.Properties", "GetAll",
                          V("(s)", (CAST,)), None, FLAGS, 10000, None).unpack()[0]
    types = props.get("AvailableSourceTypes", 1) & 3  # monitor or window
    if not types:
        raise SystemExit(11)
    opts = {"types": V("u", types), "multiple": V("b", False)}
    if props.get("AvailableCursorModes", 0) & 2:
        opts["cursor_mode"] = V("u", 2)
    request(bus, "SelectSources", "(oa{sv})", session, **opts)
    result = request(bus, "Start", "(osa{sv})", session, "")
    streams = result.get("streams", [])
    if len(streams) != 1:
        raise SystemExit(11)
    reply, fds = bus.call_with_unix_fd_list_sync(
        PORTAL, PATH, CAST, "OpenPipeWireRemote", V("(oa{sv})", (session, {})),
        GLib.VariantType.new("(h)"), FLAGS, 10000, None, None)
    fd = fds.get(reply.unpack()[0])
    node = int(streams[0][0])
    return f"pipewiresrc name=src fd={fd} path={node} do-timestamp=true", check


def x11_source(source):
    gi.require_version("Gdk", "3.0")
    from gi.repository import Gdk
    _, left, top, width, height = source.split(":")
    bounds = x, y, w, h = tuple(map(int, (left, top, width, height)))
    if min(x, y) < 0 or min(w, h) <= 1:
        raise SystemExit(12)
    display = Gdk.Display.get_default()
    if not display:
        raise SystemExit(12)

    def geometry(monitor):
        rect = monitor.get_geometry()
        scale = monitor.get_scale_factor()
        return tuple(v * scale for v in (rect.x, rect.y, rect.width, rect.height))

    # Never silently fall back to another monitor after hotplug.
    for index in range(display.get_n_monitors()):
        monitor = display.get_monitor(index)
        if geometry(monitor) == bounds:
            break
    else:
        raise SystemExit(12)

    def check():
        if geometry(monitor) != bounds or monitor not in (
                display.get_monitor(i) for i in range(display.get_n_monitors())):
            raise SystemExit(12)

    return (f"ximagesrc use-damage=false show-pointer=true startx={x} starty={y} "
            f"endx={x+w-1} endy={y+h-1} ! video/x-raw,framerate=12/1"), check


def run(source):
    Gst.init(None)
    check = None
    if source == "pattern":
        # Intentional isolation: no GDK display or D-Bus portal is opened.
        start = "videotestsrc is-live=true pattern=smpte ! video/x-raw,width=1280,height=720,framerate=12/1"
    elif source == "portal":
        if not Gst.ElementFactory.find("pipewiresrc"):
            raise SystemExit(11)
        # Keep the session bus alive for exactly as long as the stream.
        bus = Gio.bus_get_sync(Gio.BusType.SESSION, None)
        start, check = portal_source(bus)
    elif source.startswith("x11:") and not os.getenv("WAYLAND_DISPLAY") and os.getenv("XDG_SESSION_TYPE") != "wayland":
        start, check = x11_source(source)
    else:
        raise SystemExit(12)

    pipeline = Gst.parse_launch(
        start + " ! queue max-size-buffers=1 leaky=downstream "
        "! videorate ! video/x-raw,framerate=12/1 "
        "! videoconvert ! videoscale add-borders=true "
        "! video/x-raw,format=I420,width=1280,height=720,pixel-aspect-ratio=1/1 "
        "! jpegenc quality=80 ! appsink name=frames sync=false drop=true max-buffers=1")
    if source == "portal":
        # Static desktops may only produce a frame on changes.
        src = pipeline.get_by_name("src")
        if src.find_property("keepalive-time"):
            src.set_property("keepalive-time", 100)
    frames = pipeline.get_by_name("frames")
    events = pipeline.get_bus()
    context = GLib.MainContext.default()
    try:
        pipeline.set_state(Gst.State.PLAYING)
        while True:
            sample = frames.emit("try-pull-sample", Gst.SECOND)
            while context.pending():
                context.iteration(False)
            if check:
                check()
            if events.pop_filtered(Gst.MessageType.ERROR | Gst.MessageType.EOS):
                raise SystemExit(11 if source == "portal" else 1)
            if sample is None:
                continue
            buf = sample.get_buffer()
            size = buf.get_size()
            sys.stdout.buffer.write(struct.pack("<I", size))
            sys.stdout.buffer.write(buf.extract_dup(0, size))
            sys.stdout.buffer.flush()
    finally:
        pipeline.set_state(Gst.State.NULL)


if __name__ == "__main__":
    try:
        run(sys.argv[1])
    except GLib.Error:
        raise SystemExit(11 if sys.argv[1] == "portal" else 1)
