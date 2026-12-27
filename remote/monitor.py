"""Read-only, unprivileged Linux sampler. One JSON line per sample over SSH."""
import json
import math
import os
import platform
import re
import select
import shutil
import sys
import time
from pathlib import Path

if "WifiSampler" not in globals():
    from wifi import WifiSampler


def read(path):
    try:
        return path.read_text(errors="replace").strip()
    except OSError:
        return ""


def num(path):
    try:
        return int(read(path))
    except ValueError:
        return None


def children(path):
    try:
        return list(path.iterdir())
    except OSError:
        return []


def fields(text):
    return {k.strip(): v.strip() for line in text.splitlines()
            for k, sep, v in [line.partition(":")] if sep}


def load_cpu(before, after):
    total = sum(after) - sum(before)
    idle = sum(after[3:5]) - sum(before[3:5])
    if total > 0 and 0 <= idle <= total:
        return 100 * (1 - idle / total)


def drm_delta(old, new, interval):
    # Count shared render handles once. Some msm kernels return invalid (>wall)
    # engine times, so never use such samples to manufacture a 100% reading.
    valid = [v - old[k] for k, v in new.items()
             if k in old and 0 <= v - old[k] <= interval]
    if valid and interval > 0:
        return min(100, 100 * sum(valid) / interval)


def fan_scale(root):
    # Read just the two top-level scalar fields from Valve's profile.
    config = read(root / "usr/share/deckard-fan-control/deckard-config.yaml")
    values = {}
    for line in config.splitlines():
        key, sep, value = line.partition("#")[0].partition(":")
        if sep:
            values[key.strip()] = value.strip().strip("'\"")
    chip = values.get("fan_hwmon_name", "")
    scale = values.get("fan_rpm_scale", "")
    if chip and re.fullmatch(r"[1-9]\d?(?:\.\d+)?", scale):
        return chip, float(scale)
    return "", 1


def battery_state(status, current, capacity, plugged):
    """Use the battery's net current. USB input current alone cannot show discharge."""
    if current is None:
        return "unknown"
    if current < 0:
        return "weak" if plugged or status == "Charging" else "discharging"
    if current > 0:
        return "charging"
    if plugged or status == "Charging" or status == "Full":
        return "full" if status == "Full" or capacity == 100 else "external"
    return "unknown"


# MAX1720x reports all bits set when it cannot supply an estimate. Older kernels
# convert that register to seconds (65535 ticks of 5.625 s = 368634 s truncated).
MAX1720X_NO_TIME = 0xffff * 45 // 8


def arcturus_status(sys_root):
    """Observe the two colour sensors without probing the bus or opening video devices."""
    devices = sys_root / "bus/i2c/devices"
    try:
        # Both I2C drivers may stay bound with the removable module absent.
        # Only the client with the detect GPIO reports its presence.
        present = None
        bound = 0
        declared = False
        for client in devices.iterdir():
            if not re.fullmatch(r"\d+-[0-9a-f]{4}", client.name):
                continue
            try:
                if (client / "name").read_text(errors="replace").strip() != "arcimx616":
                    continue
            except FileNotFoundError:
                continue  # The device disappeared during enumeration.
            declared = True
            try:
                if Path(os.readlink(client / "driver")).name == "arcimx616":
                    bound += 1
                    if (client / "of_node/detect-gpios").exists():
                        flag = re.search(r"(?:^|\s)present=([01])(?:\s|$)", read(client / "led_status"))
                        if flag:
                            present = flag[1] == "1"
            except FileNotFoundError:
                continue  # Unbound, or unplugged during this sample.
        if present is False:
            return "absent"
        if bound == 2:
            return "connected" if present else "unknown"
        if bound == 1:
            return "partial"
        return "unbound" if declared else "absent"
    except OSError:
        return "unknown"


# panel-deckard.c prints these same 13 bytes as JDI fields for every supplier.
# Do not export the serial number or interpret the tail as year/week/day.
_PANEL_MARKING = ("format", "vendor1", "vendor2", "mdlbasecode1", "mdlbasecode2",
                  "mdlbasecode3", "id", "serialization3", "serialization2", "serialization1",
                  "year", "week", "day")


def panel_marking(panel, raw, vendors):
    fields = [panel.pop(k, None) for k in _PANEL_MARKING]
    values = raw[27:40] if raw else fields
    vendor = values[1] if values[0] == 1 else values[0]
    if vendor in vendors:
        panel["vendor"] = vendors[vendor]
    if raw and any(a is not None and a != b for a, b in zip(fields, values)):
        return  # The two debugfs views disagree.
    model = values[3:6]
    if all(v is not None and v <= 255 for v in model) and model not in ([0]*3, [255]*3):
        panel.update(zip(_PANEL_MARKING[3:6], model))
    tail = values[-3:]
    if all(v is not None and v <= 255 for v in tail) and tail not in ([0]*3, [255]*3):
        panel["markingSuffix"] = tail


def display_panels(root):
    # debugfs can expose the same connector under multiple DRM aliases.
    panels = [{}, {}]
    vendors = {0x42: "BOE", 0x4A: "Japan Display (JDI)", 0x53: "Sharp"}
    for device in sorted(children(root / "sys/kernel/debug/dri")):
        folder = device / "DSI-1/panel"
        raw = read(folder / "panel_mfg_info").split()
        text = read(folder / "panel_info")
        if not raw and not text:
            continue
        if len(raw) == 80 and all(re.fullmatch(r"[0-9]{1,3}", s) and int(s) <= 255 for s in raw):
            raw = list(map(int, raw))
        else:
            raw = []
        # The driver's "JDI Panel info" heading is shared by all vendors.
        current = None
        allowed = {"supplierid", "drivericproductcode", "brightnessdataw255", "brightnessdataw32",
                   "contrast", "gamma", *_PANEL_MARKING}
        for line in text.lower().splitlines():
            if "panel info" in line:
                current = panels[0] if "left panel" in line else panels[1] if "right panel" in line else None
                continue
            if current is None:
                continue
            field = re.fullmatch(r"\s*((?:90|120)\s+vcom[12]|\w+)\s+(?:0x)?([a-f0-9]{1,4})\s*", line)
            if field:
                key = "".join(field[1].split())
                if key in allowed or re.fullmatch(r"colorpointof(red|green|blue|white)[xy]|(90|120)vcom[12]", key):
                    current[key] = int(field[2], 16)
        for panel, offset in zip(panels, (0, 40)):
            panel_marking(panel, raw[offset:offset+40], vendors)
            for hz in ("90", "120"):
                hi = panel.pop(hz + "vcom1", None)
                lo = panel.pop(hz + "vcom2", None)
                if hi is not None and lo is not None and max(hi, lo) <= 255:
                    panel["vcom" + hz] = hi * 256 + lo
        if any(panels):
            break
    if root == Path("/") and not all("vendor" in p for p in panels):
        try:
            import subprocess
            log = subprocess.run(["journalctl", "-k", "-b", "--no-pager", "-o", "cat", "-n", "5",
                                  "-g", "Displays match"], stdout=subprocess.PIPE,
                                 stderr=subprocess.DEVNULL, timeout=1, check=False).stdout
            for code in re.findall(rb"Displays match\s*\(\s*([BJS])\s*==\s*\1\s*\),\s*using\s+\1\b", log)[-1:]:
                if all(p.get("vendor", vendors[code[0]]) == vendors[code[0]] for p in panels):
                    for panel in panels:
                        panel["vendor"] = vendors[code[0]]
        except (OSError, subprocess.TimeoutExpired):
            pass
    return panels if any(panels) else []


def system_info(base):
    root = Path(base)
    tree = root / "sys/firmware/devicetree/base"
    if not tree.is_dir():
        tree = root / "proc/device-tree"
    soc = root / "sys/devices/soc0"
    if not soc.is_dir():
        soc = root / "sys/bus/soc/devices/soc0"
    dmi = root / "sys/class/dmi/id"
    cpu = fields(read(root / "proc/cpuinfo"))
    release = {}
    for line in (read(root / "etc/os-release") or read(root / "usr/lib/os-release")).splitlines():
        k, _, v = line.partition("=")
        release[k] = v.strip('"\'')

    def first(*paths):
        for path in paths:
            value = read(path).split("\0")[0].strip()
            if value and value.lower() not in ("unknown", "none", "default string", "to be filled by o.e.m."):
                return value[:256]
        return ""

    info = dict(host=platform.node(), kernel=platform.release(), arch=platform.machine(),
                os=release.get("PRETTY_NAME", "Linux"), version=release.get("VERSION_ID"),
                build=release.get("BUILD_ID"), variant=release.get("VARIANT_ID"),
                model=first(tree/"model", dmi/"product_name", soc/"machine"),
                vendor=first(dmi/"sys_vendor"), board=first(dmi/"board_name"),
                bios=first(dmi/"bios_version"), biosDate=first(dmi/"bios_date"),
                serial=first(tree/"board-info/unit_sn", tree/"serial-number", dmi/"product_serial", dmi/"chassis_serial"),
                soc=first(soc/"machine", soc/"family") or cpu.get("Hardware"),
                socId=first(soc/"soc_id"), socRevision=first(soc/"revision"),
                socSerial=first(soc/"serial_number") or cpu.get("Serial"),
                cpu=cpu.get("model name") or cpu.get("Processor"),
                gpu=first(root/"sys/class/kgsl/kgsl-3d0/gpu_model", root/"sys/class/drm/card0/device/product_name"))
    slot=re.search(r"(?:^|\s)rauc\.slot=([AB])(?:\s|$)",read(root/"proc/cmdline"))
    if slot:info["slot"]=slot[1]
    if not info["cpu"]:
        chips = {}
        for node in sorted((tree/"cpus").glob("cpu@*/compatible")):
            model = first(node).removeprefix("arm,")
            if model:
                chips[model] = chips.get(model, 0) + 1
        info["cpu"] = " · ".join(f"{n} × {chip}" for chip,n in chips.items())
    if not info["gpu"]:
        for gpu in sorted(tree.glob("soc*/gpu@*")) + sorted((root / "sys/class/devfreq").glob("*.gpu/device/of_node")):
            info["gpu"] = first(gpu/"compatible")
            if info["gpu"]:
                break
    info["panels"] = display_panels(root)
    revision = first(tree/"board-info/board_revision")
    minor = first(tree/"board-info/board_minor")
    if revision:
        info["boardRevision"] = revision.upper() + ("." + minor if minor else "")
    # 'modes' is a list of supported timings, not the current refresh rate.
    # Only use a per-eye resolution shared by all stereo modes.
    for connector in sorted((root/"sys/class/drm").glob("card*-DSI-*")):
        if first(connector/"status") != "connected":
            continue
        modes = read(connector/"modes").splitlines()
        timings = [re.fullmatch(r"2\*(\d{1,5})x(\d{1,5})(?:_\d+)?", m) for m in modes]
        if timings and all(timings) and len({m.groups() for m in timings}) == 1:
            info["displayPerEye"] = " × ".join(timings[0].groups())
            break
    return {k:v for k,v in info.items() if v}


def spmi_alarm_zones(sys_root):
    """Match threshold-only PMIC alarms to thermal zones via binary DT phandles."""
    tree = sys_root / "firmware/devicetree/base"
    if not tree.is_dir():
        tree = sys_root.parent / "proc/device-tree"
    # Without an ADC the driver returns 37 °C or a trip threshold, not a reading.
    # Limit discovery to the SPMI bus instead of walking the whole device tree.
    alarms = set()
    for node in tree.glob("soc*/spmi@*/pmic@*/temp-alarm@*"):
        if "qcom,spmi-temp-alarm" not in read(node / "compatible").split("\0"):
            continue
        try:
            handle = (node / "phandle").read_bytes()
            try:
                adc = (node / "io-channels").read_bytes()
            except FileNotFoundError:
                adc = b""
        except OSError:
            continue
        if len(handle) == 4 and any(handle) and not any(adc[:4]):
            alarms.add(handle)
    names = set()
    if alarms:
        for prop in (tree / "thermal-zones").glob("*/thermal-sensors"):
            try:
                # The alarm providers have #thermal-sensor-cells = <0>.
                if prop.read_bytes() in alarms:
                    names.add(prop.parent.name.replace("-", "_"))
            except OSError:
                continue
    return names


def discover_extra(sys_root):
    """Keep hardware indices out of dashboard IDs; rediscover paths with the other sensors."""
    root = sys_root / "class"
    devices = {}
    for hw in sorted((root / "hwmon").glob("hwmon*")):
        if read(hw / "name") == "slg4ax46073v":
            devices["fan"] = hw
            break
    for device in sorted((sys_root / "bus/i2c/devices").glob("*-006c")):
        if read(device / "name") == "als31300":
            devices["hall"] = device / "last_raw_sample"
            break
    for device in sorted((sys_root / "bus/iio/devices").glob("iio:device*")):
        if read(device / "name") == "vcnl4000":
            # Use the I2C parent's runtime state, not the IIO child's "unsupported".
            try:
                devices["optical"] = device.resolve(strict=True)
            except (OSError, RuntimeError):
                continue
            break
    for dev in sorted((root / "devfreq").glob("*")):
        if dev.name.endswith(".ufshc"):
            devices["ufs"] = dev / "device"
        elif dev.name.endswith(".gpu"):
            devices["ceiling.gpu"] = dev / "max_freq", "GPU", 1e6
    for policy in (sys_root / "devices/system/cpu/cpufreq").glob("policy*"):
        if match := re.fullmatch(r"policy(\d+)", policy.name):
            cores = ", ".join(read(policy / "related_cpus").split()) or match[1]
            devices["ceiling.cpu" + match[1]] = policy / "scaling_max_freq", "CPU " + cores, 1000
    for dev in (root / "thermal").glob("cooling_device*"):
        kind = read(dev / "type")
        if match := re.fullmatch(r"cpufreq-(cpu\d+)", kind):
            target = match[1]
        elif re.fullmatch(r"devfreq-[\da-fA-F]+\.gpu", kind):
            target = "gpu"
        elif kind == "ath12k_thermal":
            target = "wifi"
        else:
            continue
        maximum = num(dev / "max_state")
        if maximum and maximum > 0:
            devices["cooling." + target] = dev / "cur_state", maximum
    # The short summary avoids enumerating thousands of objects in debugfs/gem.
    for path in sorted((sys_root / "kernel/debug/dri").glob("[0-9]*/gemstat")):
        if path.parent.name.isdecimal():
            devices["gem"] = path
            break
    return devices


def extra_sensors(sampler, now):
    paths, add = sampler.extra, sampler.add
    for key, entry in paths.items():
        if key.startswith("ceiling."):
            path, label, scale = entry
            freq = num(path)
            if freq and 0 < freq / scale < 20000:
                add(key, label, "МГц", freq / scale, "clock", path)
        elif key.startswith("cooling."):
            path, maximum = entry
            value = num(path)
            if value is not None and 0 <= value <= maximum:
                add(key, str(maximum), "", value, "load", path)

    # SLG4AX46073V exports duty directly as a percentage, unlike hwmon's usual 0..255.
    if hw := paths.get("fan"):
        for key, name, unit, low, high in (
                ("fan.pwm", "pwm1", "%", 0, 100), ("fan.freq", "pwm1_freq", "Гц", 1, 1000000),
                ("fan.alarm", "fan1_alarm", "", 0, 15)):
            val = num(hw / name)
            if val is not None and low <= val <= high:
                add(key, name, unit, val, "power", hw / name)

    if hall := paths.get("hall"):
        sample = read(hall).split(";")
        if len(sample) == 5:
            try:
                stamp, _, _, _, temp = map(int, sample)
                # ktime_get_ns() is CLOCK_MONOTONIC. The kernel caches the last sample.
                if stamp > 0 and 0 <= time.monotonic_ns() - stamp <= 2_000_000_000 and -40000 <= temp <= 125000:
                    add("hall.temp", "ALS31300", "°C", temp / 1000, "temp", hall)
            except ValueError:
                pass

    if optical := paths.get("optical"):
        # A raw IIO read can wake the sensor. Do not query a suspended device.
        if read(optical.parent / "power/runtime_status") == "active":
            raw = num(optical / "in_illuminance_raw")
            try:
                scale = float(read(optical / "in_illuminance_scale"))
                if raw is not None and 0 <= raw <= 65535 and 0 < scale <= 1:
                    add("optical.lux", "VCNL4040", "лк", raw * scale, "system", optical / "in_illuminance_raw")
            except ValueError:
                pass
            try:
                signal = float(read(optical / "in_proximity_raw"))
                if 0 <= signal <= 65535:
                    add("optical.proximity", "VCNL4040", "", signal, "system", optical / "in_proximity_raw")
            except ValueError:
                pass

    if gem := paths.get("gem"):
        previous, deadline, resident = sampler.prev.get("gem", (None, 0, None))
        if previous != gem or now >= deadline:
            match = re.search(r"^Resident:\s+\d+ objects,\s+(\d{1,18}) bytes\s*$", read(gem), re.M)
            resident = int(match[1]) / 1048576 if match else None
            sampler.prev["gem"] = gem, now + 10, resident
        if resident is not None and gem.exists():
            add("gem.resident", "GEM", "МиБ", resident, "memory", gem)

    if ufs := paths.get("ufs"):
        # Health descriptors involve a controller query and change very slowly.
        previous, deadline, values = sampler.prev.get("ufs", (None, 0, {}))
        if previous != ufs or now >= deadline:
            values = {}
            for key, name, limit in (("ufs.eol", "eol_info", 3),
                                     ("ufs.lifeA", "life_time_estimation_a", 11),
                                     ("ufs.lifeB", "life_time_estimation_b", 11)):
                path = ufs / "health_descriptor" / name
                try:
                    code = int(read(path), 0)
                except ValueError:
                    continue
                if 1 <= code <= limit:
                    values[key] = path, code
            sampler.prev["ufs"] = ufs, now + (300 if values else 30), values
        for key, (path, code) in values.items():
            if path.exists():
                add(key, path.name, "", code, "system", path)
        count = num(ufs / "critical_health")
        if count is not None and count >= 0:
            add("ufs.critical", "critical_health", "", count, "system", ufs / "critical_health")


def battery_details(supply, add):
    # The fuel gauge exports charge in µAh. Compare full capacities, not state of charge.
    charges = {}
    for field in ("charge_now", "charge_full", "charge_full_design"):
        value = num(supply / field)
        if value is not None and (0 if field == "charge_now" else 1) <= value < 100_000_000:
            add("battery." + field, field, "мА·ч", value / 1000, "power", supply / field)
            charges[field] = value
    full, design = charges.get("charge_full"), charges.get("charge_full_design")
    if full and design:
        # Learned capacity may exceed the nominal value, especially on a new pack.
        loss = max(0, 100 * (design - full) / design)
        add("battery.wear", "charge_full / charge_full_design", "%", loss, "power",
            str(supply / "charge_full") + " / charge_full_design")

    for field in ("voltage_avg", "voltage_ocv", "current_avg"):
        value = num(supply / field)
        current = field == "current_avg"
        if value is not None and (-20_000_000 if current else 1) <= value <= 20_000_000:
            add("battery." + field, field, "А" if current else "В", value / 1e6, "power", supply / field)

    device = supply / "device"
    cells = fields(read(device / "cell"))
    volts = []
    for key in ("Cell_1", "Cell_2"):
        raw = cells.get(key, "")
        if re.fullmatch(r"\d{7}", raw) and 1_000_000 <= int(raw) <= 5_000_000:
            volts.append(int(raw))
            add("battery.cell" + key[-1], key, "В", int(raw) / 1e6, "power", device / "cell")
    if len(volts) == 2:
        add("battery.imbalance", "Δ Cell", "мВ", abs(volts[0] - volts[1]) / 1000, "power", device / "cell")
    temp = fields(read(device / "temp")).get("DieTemp", "")
    if re.fullmatch(r"-?\d{1,3}", temp) and -40 <= int(temp) <= 125:
        add("battery.die", "DieTemp", "°C", int(temp), "temp", device / "temp")
    health = read(supply / "health")
    if health and health != "Unknown":
        add("battery.health", health, "", int(health != "Good"), "power", supply / "health")
    path = device / "max17320_protstat"
    status = read(path)
    if status == "No Fault!" or status.startswith("Protection Alert:"):
        add("battery.protection", status, "", int(status != "No Fault!"), "power", path)


def charger_details(sampler, supplies):
    add = sampler.add
    charger = sampler.sys / "class/power_supply/pm8550b-charger"
    mode = read(charger / "charge_type")
    if mode in ("None", "Trickle", "Standard", "Bypass"):
        add("usb.mode", mode, "", 0, "power", charger / "charge_type")
    if num(charger / "online") != 1:
        return
    path = sampler.usb_adc
    if path:
        value = num(path)
        # Processed µV already includes the divider correction.
        if value is not None and 1_000_000 <= value <= 50_000_000:
            add("usb.voltage", "VBUS", "В", value / 1e6, "power", path)

    path = charger / "status_detailed"
    flags = fields(read(path))
    # Report the charger checks as one status, never infer a fault from a missing flag.
    checks = ("Input OK", "Temp OK", "BATT OK", "CHG Ctrl OK", "USB UV", "USB OV",
              "Die Temp Bad", "JEITA Cold", "JEITA Hot")
    if all(flags.get(k) in ("0", "1") for k in checks):
        mask = sum(1 << i for i, key in enumerate(checks) if flags[key] != ("1" if i < 4 else "0"))
        add("usb.checks", "PM8550B", "", mask, "power", path)
    # A negotiated input limit is distinct from actual battery or port current.
    ports = [s for s in supplies if s.name.startswith("tcpm-source-psy") and (num(s / "online") or 0) > 0]
    if len(ports) != 1:
        return
    limit = num(ports[0] / "current_max")
    if limit is not None and 0 < limit <= 5_000_000:
        add("usb.limit", "current_max", "А", limit / 1e6, "power", ports[0] / "current_max")
    port = sampler.sys / "class/typec/port0"
    for field, roles in (("power_role", ("sink", "source")), ("data_role", ("device", "host"))):
        match = re.search(r"\[(\w+)\]", read(port / field))
        if match and match[1] in roles:
            add("usb." + field, match[1], "", roles.index(match[1]), "power", port / field)
    if read(port / "power_operation_mode") == "usb_power_delivery":
        version = read(port / "usb_power_delivery_revision")
        if re.fullmatch(r"\d\.\d", version):
            add("usb.pd", version, "", float(version), "power", port / "usb_power_delivery_revision")


class Sampler:
    def __init__(self, base="/"):
        self.proc = Path(base) / "proc"
        self.sys = Path(base) / "sys"
        self.home = Path.home()
        self.prev = {}
        self.refresh = 0
        self.gpu_fds = []
        self.rescan = 0
        self.info = system_info(base)
        self.wifi = WifiSampler()

    def add(self, key, label, unit, value, group, source):
        if value is None or not math.isfinite(value):
            return
        if unit == "°C" and not -60 <= value <= 200:
            return
        if unit == "%" and not 0 <= value <= 100:
            return
        precision = 6 if unit in ("А", "Вт") or key.startswith(("battery.cell", "usb.voltage")) else 3
        self.metrics.append([key, label, unit, round(value, precision), group, str(source)])
        return True

    def discover(self):
        self.channels = []
        root = self.sys / "class"
        self.iio = []
        self.extra = discover_extra(self.sys)
        self.usb_adc = None
        for device in sorted((self.sys / "bus/iio/devices").glob("iio:device*")):
            # IIO numbers can change on reboot. Use the backing ADC and channel instead.
            chip = read(device / "name") or device.name
            if chip.endswith("vadc@9000"):
                self.usb_adc = device / "in_voltage_pm8550b_usb_sns_v_div_16_input"
            for path in sorted(device.glob("in_temp*_input")):
                match = re.fullmatch(r"in_(temp\d*)(?:_(\w+))?_input", path.name)
                if match:
                    raw = match[2] or match[1]
                    key = f"iio.{chip}.{path.name}"
                    self.iio.append((key, raw, path))

        def channel(path, label, unit, scale, group, fault=None, key=None):
            self.channels.append((path, label, unit, scale, group, fault, key or str(path)))

        # Linux also exports thermal zones and MAX1720x readings through hwmon.
        # Keep the original paths as aliases for existing dashboard selections.
        aliases = self.info["sensorAliases"] = {}
        alarm_zones = spmi_alarm_zones(self.sys)
        dies = {raw.removesuffix("_die_temp") + "_thermal": key
                for key, raw, _ in self.iio if raw.endswith("_die_temp")}

        def skip_alarm(name, path):
            if name not in alarm_zones:
                return False
            # Preserve pins, but never fall back to a threshold when IIO fails.
            if name in dies:
                aliases[str(path)] = dies[name]
            return True

        gauges = {s.name.replace("-", "_"): s for s in children(root / "power_supply")
                  if s.name.startswith("max1720") and read(s / "type") == "Battery"}
        zones = {}
        for zone in sorted((root / "thermal").glob("thermal_zone*")):
            label = read(zone / "type") or zone.name
            name = label.replace("-", "_")
            path = zone / "temp"
            if skip_alarm(name, path):
                continue
            if name in gauges:
                aliases[str(path)] = str(gauges[name] / "temp")
            elif name.endswith("_thermal"):
                zones[name] = None if name in zones else (path, label)
            channel(path, label, "°C", 1000, "temp")
        units = {"temp": ("°C", 1000, "temp"), "power": ("Вт", 1e6, "power"),
                 "in": ("В", 1000, "power"), "curr": ("А", 1000, "power"),
                 "fan": ("об/мин", 1, "power"), "freq": ("МГц", 1e6, "clock"),
                 "humidity": ("%", 1000, "power")}
        fan_chip, rpm_scale = fan_scale(self.sys.parent)
        for hw in sorted((root / "hwmon").glob("hwmon*")):
            chip = read(hw / "name") or hw.name
            for p in sorted(hw.glob("*_input")):
                match = re.fullmatch(r"([a-z]+)\d+_input", p.name)
                if not match or match[1] not in units:
                    continue
                tag = p.name[:-6]
                label = read(hw / (tag + "_label")) or tag
                if label.lower() == "unused":
                    continue
                # TCPM reports the negotiated current limit, not a measurement.
                if chip.startswith("tcpm_source_psy") and match[1] == "curr":
                    continue
                name = chip.replace("-", "_")
                if match[1] == "temp" and skip_alarm(name, p):
                    continue
                prop = {"temp1": "temp", "curr1": "current_now", "in0": "voltage_now"}.get(tag)
                if prop and name in gauges:
                    aliases[str(p)] = str(gauges[name] / prop)
                elif tag == "temp1" and zones.get(name) and not (hw / "temp2_input").exists():
                    aliases[str(p)] = str(zones[name][0])
                fault = hw / (tag + "_fault")
                caption = zones[name][1] if zones.get(name) and str(p) in aliases else chip + " · " + label
                if chip.startswith("tcpm_source_psy") and tag == "in0":
                    caption = "Согласованное напряжение USB"
                unit, divisor, group = units[match[1]]
                if tag == "fan1" and chip == fan_chip:
                    divisor = rpm_scale
                channel(p, caption, unit, divisor, group, fault if fault.exists() else None)
        for p in sorted((self.sys / "devices/system/cpu/cpufreq").glob("policy*")):
            cpus = read(p / "related_cpus").replace(" ", ", ") or p.name
            channel(p / "scaling_cur_freq", "CPU " + cpus, "МГц", 1000, "clock")
        for p in sorted((root / "devfreq").glob("*")):
            channel(p / "cur_freq", p.name, "МГц", 1e6, "clock")
            if (p / "load").exists():
                channel(p / "load", p.name, "%", 1, "load")
        for card in sorted((root / "drm").glob("card[0-9]*")):
            if not re.fullmatch("card[0-9]+", card.name):
                continue
            d = card / "device"
            if (d / "gpu_busy_percent").exists():
                channel(d / "gpu_busy_percent", "GPU · " + card.name, "%", 1, "load", key="gpu." + card.name)
            for prop, label, unit, div, group in [
                ("mem_busy_percent", "Контроллер памяти", "%", 1, "load"),
                ("mem_info_vram_used", "VRAM", "МиБ", 1048576, "memory")]:
                if (d / prop).exists():
                    channel(d / prop, label + " · " + card.name, unit, div, group)

    def sample_iio(self):
        # Processed temperature channels are already in millidegrees Celsius.
        # Expire previous graph samples without sending suspect temperatures.
        hidden = self.info["hiddenIio"] = []
        readings = [(key, raw, path, num(path)) for key, raw, path in self.iio]
        displays = {"display_left_therm", "display_right_therm"}
        warm = {path.parent for _, raw, path, value in readings
                if raw in displays and value is not None and 10000 <= value <= 200000}
        for key, raw, path, value in readings:
            if value is None:
                continue
            if ((raw in displays and path.parent in warm and value < 0) or
                    (raw == "pm8550b_lite_die_temp" and value == -60000)):
                hidden.append(key)
            else:
                self.add(key, raw, "°C", value / 1000, "temp", path)

    def batteries(self):
        # A USB power supply can appear or disappear between hardware rescans.
        supplies = sorted(children(self.sys / "class/power_supply"))
        cells = [s for s in supplies if read(s / "type") == "Battery"]
        # USB-PD can report fixed (1), PPS (2) or AVS (3) power.
        plugged = any((num(s / "online") or 0) > 0 and read(s / "scope") != "Device"
                      for s in supplies if s not in cells)
        charger_details(self, supplies)
        self.info["battery"] = None
        self.info["timeNotes"] = []
        for s in sorted(cells, key=lambda p: not p.name.startswith("max1720")):
            if num(s / "present") == 0:
                continue
            gauge = s.name.startswith("max1720")
            main = self.info["battery"] is None and (gauge or read(s / "scope") != "Device")
            status = read(s / "status")
            capacity = num(s / "capacity")
            if capacity is not None and not 0 <= capacity <= 100:
                capacity = None
            current, power = num(s / "current_now"), num(s / "power_now")
            net = current if current is not None else num(s / "current_avg")
            # On external power MAX1720x may alternate between Full and Not charging
            # near 99%. Ignore small fluctuations only for the status indicator.
            if main and gauge and plugged and net is not None and abs(net) <= 20000:
                net = 0
            if net is None and gauge:
                net = power
            # Some generic power supplies only report unsigned magnitudes.
            if not gauge and status == "Discharging" and net is not None:
                net = -abs(net)
            state = battery_state(status, net, capacity, plugged and main)
            if main:
                self.info["battery"] = dict(name=s.name, capacity=capacity, state=state)
                if gauge:
                    battery_details(s, self.add)

            for prop, label, unit, div, group, value in [
                ("capacity", "Заряд", "%", 1, "power", capacity),
                ("temp", "Батарея", "°C", 10, "temp", num(s / "temp")),
                ("voltage_now", "Напряжение", "В", 1e6, "power", num(s / "voltage_now")),
                ("current_now", "Ток", "А", 1e6, "power", current),
                ("power_now", "Мощность", "Вт", 1e6, "power", power),
                ("cycle_count", "Циклы", "", 1, "power", num(s / "cycle_count"))]:
                if value is not None:
                    self.add(str(s / prop), label + " · " + s.name, unit, value / div, group, s / prop)

            # Cached charge and discharge estimates can both look plausible.
            # When the current is unavailable, status may still rule one out.
            direction = state if state != "unknown" else status.lower()
            powered = state in ("charging", "full", "external")
            for prop, label in (("time_to_empty", "До разряда"), ("time_to_full", "До зарядки")):
                empty = prop == "time_to_empty"
                paths = [p for p in (s / (prop + "_now"), s / (prop + "_avg")) if p.exists()]
                if not paths and not (main and empty and powered):
                    continue
                # Preserve the pin when a transient read error forces an average.
                key = str(paths[0] if paths else s / (prop + "_now"))
                raw = label + " · " + s.name
                allowed = direction in ("discharging", "weak") if empty else direction == "charging"
                for path in paths if allowed else ():
                    seconds = num(path)
                    if seconds and seconds > 0 and not (gauge and seconds == MAX1720X_NO_TIME):
                        self.add(key, raw, "мин", seconds / 60, "power", path)
                        break
                else:
                    reason = "unavailable" if allowed or state == "unknown" else state
                    self.info["timeNotes"].append(dict(source=key, raw=raw, reason=reason))

    def gpu(self, now):
        if now >= self.rescan:
            self.rescan = now + 10
            self.gpu_fds = []
            for pid in children(self.proc):
                if not pid.name.isdecimal():
                    continue
                for fd in children(pid / "fd"):
                    try:
                        if os.readlink(fd).startswith(("/dev/dri/render", "/dev/kgsl", "/dev/dri/card")):
                            self.gpu_fds.append(pid / "fdinfo" / fd.name)
                    except OSError:
                        pass
        current = {}
        for fd in self.gpu_fds:
            data = fields(read(fd))
            val = data.get("drm-engine-gpu", "").split()
            if len(val) != 2 or val[1] != "ns" or not val[0].isdecimal():
                continue
            key = (data.get("drm-pdev", data.get("drm-driver")), data.get("drm-client-id", str(fd)))
            current[key] = max(current.get(key, 0), int(val[0]))
        stamp = time.monotonic_ns()
        interval = stamp - self.prev.get("drm_at", stamp)
        old = self.prev.get("drm", {})
        value = drm_delta(old, current, interval)
        # DRM fdinfo counters can temporarily regress. Retain the high-water
        # mark until they catch up. Discard impossible jumps rather than
        # retaining a corrupt timestamp for the lifetime of the client.
        self.prev["drm"] = {k: max(old.get(k, v), v) for k, v in current.items()
                            if k not in old or v - old[k] <= interval}
        self.prev["drm_at"] = stamp
        self.add("gpu.estimate", "GPU · оценка DRM", "%", value, "load", "/proc/*/fdinfo · drm-engine-gpu")

    def sample(self, previous_interval=2):
        now = time.monotonic()
        self.metrics = []
        if now >= self.refresh:
            self.discover()
            self.refresh = now + 30
        self.info["arcturus"] = arcturus_status(self.sys)
        if self.proc == Path("/proc"):
            self.info["wifi"], self.info["radios"] = self.wifi.sample(
                now, self.add, read(self.proc / "net/wireless"), previous_interval=previous_interval)
        uptime = read(self.proc / "uptime").split(".")[0]
        if uptime.isdecimal():
            self.info["uptime"] = int(uptime)
        self.batteries()
        recorded = {row[0] for row in self.metrics}
        aliases = self.info["sensorAliases"]
        for path, label, unit, scale, group, fault, key in self.channels:
            # Fall back to the mirror only when the preferred reading is missing.
            key = aliases.get(key, key)
            if key in recorded or (fault and num(fault)):
                continue
            v = num(path)
            if v is not None and self.add(key, label, unit, v / scale, group, path):
                recorded.add(key)
        self.sample_iio()
        extra_sensors(self, now)
        if not any(row[0].startswith("gpu.") for row in self.metrics):
            self.gpu(now)
        else:
            self.prev.pop("drm", None)
            self.prev.pop("drm_at", None)
        cpus = {}
        for row in read(self.proc / "stat").splitlines():
            if not row.startswith("cpu"):
                break
            key, *ticks = row.split()
            cpus[key] = list(map(int, ticks[:8]))  # guest time is already in user/nice
            if key in self.prev.get("cpus", {}):
                self.add(key, "CPU" if key == "cpu" else "Ядро " + key[3:], "%",
                         load_cpu(self.prev["cpus"][key], cpus[key]), "load", "/proc/stat · " + key)
        self.prev["cpus"] = cpus
        self.info["cores"] = max(0, len(cpus) - 1)

        mem = fields(read(self.proc / "meminfo"))
        for total, avail, key, name in [("MemTotal", "MemAvailable", "ram", "RAM"),
                                         ("SwapTotal", "SwapFree", "swap", "Подкачка")]:
            if total in mem and avail in mem:
                size, free = [int(mem[k].split()[0]) for k in (total, avail)]
                self.info[key] = size * 1024
                self.info[key+"Available"] = free * 1024
                if size:
                    self.add(key, name, "%", 100 * (1 - free / size), "load", "/proc/meminfo")
                    self.add(key + ".used", name + " · занято", "ГиБ", (size-free)/1048576, "memory", "/proc/meminfo")
        for kind in ("cpu", "memory", "io"):
            p = self.proc / "pressure" / kind
            m = re.search(r"some avg10=([\d.]+)", read(p))
            if m:
                self.add("psi." + kind, "Ожидание " + kind.upper() + " · 10 с", "%", float(m[1]), "load", p)
        self.info["storage"] = []
        media = Path("/run/media")
        mounts = [self.home] + [p for pattern in ("*", "*/*") for p in media.glob(pattern) if p.is_mount()]
        for path in mounts:
            try:
                total, _, free = shutil.disk_usage(path)
                self.info["storage"].append(dict(path=str(path), total=total, free=free))
                if total:
                    self.add("disk." + str(path), "Занято · " + str(path), "%", (total-free)*100/total, "memory", path)
            except OSError:
                continue
        # Wi-Fi queries and hardware discovery may vary in duration. Measure
        # throughput between reads of each counter source, not loop starts.
        counters = {}
        net = read(self.proc / "net/dev")
        net_at = time.monotonic_ns()
        for line in net.splitlines():
            dev, _, data = line.strip().partition(":")
            if dev != "lo" and len(data.split()) >= 16:
                for i, label in [(0, "Приём"), (8, "Отдача")]:
                    key = f"net.{dev}.{i}"
                    counters[key] = (int(data.split()[i]), net_at, label + " · " + dev, "/proc/net/dev", 1)
        disks = read(self.proc / "diskstats")
        disk_at = time.monotonic_ns()
        for row in disks.splitlines():
            parts = row.split()
            if len(parts) < 14 or not re.fullmatch(r"sd[a-z]+|nvme\d+n\d+|mmcblk\d+|vd[a-z]+", parts[2]):
                continue
            for i, label in [(5, "Чтение"), (9, "Запись"), (12, "Активность")]:
                key = f"disk.{parts[2]}.{i}"
                counters[key] = (int(parts[i]), disk_at, label + " · " + parts[2], "/proc/diskstats", 512 if i != 12 else 0)
        previous = self.prev.get("counters", {})
        for key, (count, stamp, label, source, scale) in counters.items():
            if key not in previous:
                continue
            diff = count - previous[key][0]
            elapsed = (stamp - previous[key][1]) / 1e9
            if diff < 0 or elapsed <= 0:
                continue
            if scale:
                self.add(key, label, "МиБ/с", diff * scale / elapsed / 1048576, "io", source)
            else:
                self.add(key, label, "%", min(100, diff / elapsed / 10), "load", source)
        self.prev["counters"] = counters
        return dict(info=self.info, metrics=self.metrics)


class VrScene:
    """Follow the headset's SteamVR scene locally, without opening a VR client."""
    start = re.compile(rb"StartSceneApplicationTransitionFromProcess\(\s*(\d+),.*,\s*([^\s)]+)\)")
    end = re.compile(rb"NoMoreSceneAppTransition because (\S+) exited")

    def __init__(self, home=None, proc=Path("/proc")):
        home = home or Path.home()
        self.logs = [home / root / "logs/vrserver.txt" for root in (".local/share/Steam", ".steam/steam")]
        self.proc = proc
        self.identity = self.scene = None
        self.offset = 0

    def active(self):
        try:
            path = next((p for p in self.logs if p.is_file()), None)
            if not path:
                return False
            with path.open("rb") as log:
                stat = os.fstat(log.fileno())
                identity = (stat.st_dev, stat.st_ino)
                if self.identity != identity or stat.st_size < self.offset:
                    self.identity, self.offset, self.scene = identity, 0, None
                # Bound the initial read, then consume only new complete lines.
                log.seek(max(self.offset, stat.st_size - 2*1024*1024))
                data = log.read(stat.st_size - log.tell())
                lines = data[:data.rfind(b"\n")+1]
                self.offset = log.tell() - (len(data)-len(lines))
                for line in lines.splitlines():
                    if b"SceneApp" not in line:
                        continue
                    if match := self.start.search(line):
                        pid, key = match.groups()
                        self.scene = None if key in (b"steam.app.250820", b"openvr.tool.steamvr_environments",
                                                      b"steamvr.home") else (pid.decode(), key)
                    elif self.scene and (match := self.end.search(line)) and self.scene[1] == match[1]:
                        self.scene = None
            if self.scene and not (self.proc / self.scene[0]).is_dir():
                self.scene = None
            return self.scene is not None
        except OSError:
            return False


def sample_interval(mode, scene):
    if mode == b"F":  # Original fixed rate, no log polling.
        return 2
    if mode == b"M":
        return 15
    if scene.active():  # Both native games and the Steam Link VR client.
        return 10
    return 1 if mode == b"G" else 2


def monitor(sampler, control=None, once=False):
    mode, scene, interval = b"F", VrScene(), 2
    while True:
        started = time.monotonic()
        packet = sampler.sample(interval)
        interval = sample_interval(mode, scene)
        packet["interval"] = interval
        print(json.dumps(packet, allow_nan=False, separators=(",", ":")), flush=True)
        if once:
            return
        deadline = max(started + interval, time.monotonic() + 0.1)
        if control is None:
            time.sleep(max(0, deadline - time.monotonic()))
            continue
        # A view change can wake a minimized sampler without reconnecting SSH.
        while select.select([control], [], [], max(0, deadline - time.monotonic()))[0]:
            changes = os.read(control, 256)
            if not changes:
                return
            new_mode = changes[-1:]
            if new_mode in (b"F", b"M", b"H", b"G") and mode != new_mode:
                mode = new_mode
                deadline = min(deadline, started + 1)


if __name__ == "__main__":
    monitor(Sampler(), sys.stdin.fileno() if "--interactive" in sys.argv else None, "--once" in sys.argv)
