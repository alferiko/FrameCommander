"""Passive Wi-Fi readings for each headset interface. No scans or privileges."""
import os
import re
import subprocess
import time


def _radio_command(deadline, *args):
    remaining = deadline - time.monotonic()
    if remaining <= 0:
        return ""
    try:
        result = subprocess.run(args, env={**os.environ, "LC_ALL": "C"},
                                capture_output=True, timeout=min(remaining, 0.55),
                                encoding="utf-8", errors="replace")
        return result.stdout if result.returncode == 0 else ""
    except (OSError, subprocess.SubprocessError):
        return ""


def _field(text, name):
    match = re.search(r"^[ \t]*" + name + r":[ \t]*(-?\d+(?:\.\d+)?)\b", text, re.M)
    return float(match[1]) if match else None


def _dbm(value):
    # Some drivers return 0 for an unknown average or a disconnected peer.
    return value if value is not None and -127 <= value < 0 else None


def _survey(text, frequency):
    for block in re.split(r"(?m)^[ \t]*frequency:[ \t]*", text)[1:]:
        # A shared PHY can mark a *different interface's* channel as in use.
        first = block.split("\n", 1)[0]
        if "[in use]" in first and frequency and re.match(str(frequency) + r"(?:\.0+)? MHz\b", first):
            return block
    return ""


class WifiSampler:
    def __init__(self):
        self.previous = {}

    def sample(self, now, add, proc_wireless, run=_radio_command, previous_interval=2):
        deadline = now + 1.2
        interfaces = {}
        networks = {}
        for line in run(deadline, "nmcli", "-t", "-e", "no", "-f", "ACTIVE,DEVICE,SIGNAL,FREQ,SSID",
                        "device", "wifi", "list", "--rescan", "no").splitlines():
            parts = line.split(":", 4)
            if len(parts) != 5 or parts[0] != "yes":
                continue
            _, dev, strength, freq, ssid = parts
            interfaces[dev] = {}
            networks[dev] = dict(name=ssid, signal=strength if re.fullmatch(r"\d{1,3}", strength) else "",
                                 frequency=freq)
        fallback = {}
        for line in proc_wireless.splitlines():
            dev, sep, values = line.strip().partition(":")
            if sep and len(values.split()) >= 4:
                interfaces.setdefault(dev, {})
                try:
                    fallback[dev] = [_dbm(float(v)) for v in values.split()[2:4]]
                except ValueError:
                    pass
        for match in re.finditer(r"(?m)^[ \t]*Interface (\S+)([\s\S]*?)(?=^[ \t]*(?:Interface |Unnamed/non-netdev|phy#)|\Z)",
                                 run(deadline, "iw", "dev")):
            dev, data = match.groups()
            mode = re.search(r"(?m)^[ \t]*type (\S+)", data)
            if not mode or mode[1] not in ("managed", "AP", "P2P-client", "P2P-GO"):
                continue
            entry = interfaces.setdefault(dev, {})
            entry["ap"] = mode[1] in ("AP", "P2P-GO")
            channel = re.search(r"channel (\d+) \((\d+) MHz\)(?:, width: (\d+) MHz)?", data)
            if channel:
                entry.update(channel=int(channel[1]), frequency=int(channel[2]),
                             width=int(channel[3]) if channel[3] else None)

        current = {}
        radios = []
        for dev, entry in interfaces.items():
            if not re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9._-]{0,14}", dev):
                continue
            ap = entry.get("ap", dev == "wlanap")
            net = networks.get(dev, {})
            def iw(*args):
                return run(deadline, "iw", "dev", dev, *args)

            link = "" if ap else iw("link")
            if "Not connected" in link or (ap and not entry.get("frequency")):
                continue
            peers = re.split(r"(?m)^Station ", iw("station", "dump"))[1:]
            station = peers[0] if len(peers) == 1 else ""
            if not (net or station or entry.get("frequency") or dev in fallback or "Connected to" in link):
                continue
            freq = _field(link, "freq")
            if freq and entry.get("frequency") != freq:
                entry = dict(frequency=int(freq))
            if not entry.get("frequency"):
                mhz = re.match(r"(\d+) MHz", net.get("frequency", ""))
                if mhz:
                    entry["frequency"] = int(mhz[1])
            frequency = entry.get("frequency")
            radios.append(dict(entry, dev=dev, ap=ap))
            prefix = "wifi.hmd." + dev + "."
            def emit(key, unit, value, source):
                if value is not None:
                    add(prefix + key, dev, unit, value, "wifi", source + " · " + dev)

            if net.get("signal") and net.get("frequency", "").split(" ")[0] == str(frequency):
                emit("quality", "%", int(net["signal"]), "NetworkManager · SIGNAL")
            emit("frequency", "МГц", frequency, "iw / NetworkManager")
            emit("width", "МГц", entry.get("width"), "iw dev")
            proc_signal, proc_noise = fallback.get(dev, (None, None))
            signal = _dbm(_field(link, "signal")) or _dbm(_field(station, "signal"))
            emit("signal", "дБм", signal or proc_signal, "iw" if signal else "/proc/net/wireless")
            emit("average", "дБм", _dbm(_field(station, "signal avg")), "iw station dump")
            for key in ("rx", "tx"):
                rate = _field(link, key+" bitrate") or _field(station, key+" bitrate")
                if rate and rate > 0:
                    emit(key, "Мбит/с", rate, "iw · bitrate")
            survey = _survey(iw("survey", "dump"), frequency) if frequency else ""
            noise = _dbm(_field(survey, "noise"))
            emit("noise", "дБм", noise or proc_noise, "iw survey dump" if noise else "/proc/net/wireless")
            if (signal or proc_signal) and (noise or proc_noise):
                emit("snr", "дБ", (signal or proc_signal) - (noise or proc_noise), "RSSI − шум")

            # Intervals never cross association changes, counter resets or channel switches.
            peer = station.split(" ", 1)[0] if station else ""
            key = (dev, frequency, peer)
            active, busy = (_field(survey, "channel "+name+" time") for name in ("active", "busy"))
            retries, failed = (_field(station, "tx "+name) for name in ("retries", "failed"))
            current[key] = (now, active, busy, retries, failed)
            if key not in self.previous:
                continue
            then, old_active, old_busy, old_retries, old_failed = self.previous[key]
            if not 0 < now - then < max(8, previous_interval + 5):
                continue
            if (None not in (active, busy, old_active, old_busy) and active > old_active
                    and 0 <= busy-old_busy <= active-old_active):
                emit("busy", "%", 100*(busy-old_busy)/(active-old_active), "iw survey dump · busy / active")
            for metric, value, old in (("retry", retries, old_retries), ("failed", failed, old_failed)):
                if value is not None and old is not None and value >= old:
                    emit(metric, "кадр/с", (value-old)/(now-then), "iw station dump")
        self.previous = current
        return next((networks[r["dev"]] for r in radios if r["dev"] in networks and not r["ap"]), {}), radios
