"""Fixed, typed operations for a SteamOS user session. All changes require an explicit request."""
import base64
import ctypes as C
import json
import math
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys

LIB = Path("/opt/steamvr/bin/linuxarm64/libopenvr_api.so")
DEFAULTS = Path("/opt/steamvr/resources/settings/default.vrsettings")
INT = C.c_int32
UINT = C.c_uint32
ERROR = C.POINTER(INT)
TEXT = C.c_char_p


class OpenVR:
    # Valve openvr_capi.h, version-specific function tables (Linux ARM64).
    def __init__(self):
        self.vr = vr = C.CDLL(str(LIB))
        vr.VR_InitInternal2.restype = UINT
        vr.VR_InitInternal2.argtypes = [ERROR, INT, TEXT]
        vr.VR_GetGenericInterface.restype = C.c_void_p
        vr.VR_GetGenericInterface.argtypes = [TEXT, ERROR]
        err = INT()
        vr.VR_InitInternal2(C.byref(err), 3, None)  # VRApplication_Background
        if err.value:
            raise OSError("SteamVR недоступен (" + str(err.value) + ").")
        self.system = self.table("IVRSystem_026")
        self.settings = self.table("IVRSettings_003")

    def table(self, name):
        err = INT()
        ptr = self.vr.VR_GetGenericInterface(("FnTable:" + name).encode(), C.byref(err))
        return C.cast(ptr, C.POINTER(C.c_void_p)) if ptr and not err.value else None

    def close(self):
        self.vr.VR_ShutdownInternal()

    def property_text(self, index, prop):
        # IVRSystem_026::GetStringTrackedDeviceProperty
        get = C.CFUNCTYPE(UINT, UINT, INT, TEXT, UINT, ERROR)(self.system[28])
        buf, err = C.create_string_buffer(1024), INT()
        get(index, prop, buf, len(buf), C.byref(err))
        return "" if err.value else buf.value.decode("utf-8", "replace").strip()

    def headset(self):
        if not self.system:
            return {}
        values = {key: self.property_text(0, prop) for key, prop in (
            ("model", 1001), ("serial", 1002), ("manufacturer", 1005),
            ("firmware", 1006), ("revision", 1007), ("tracking", 1000))}
        # Read all three from the same background session. The timing property
        # is the panel's configured interval, not measured streaming latency.
        number = C.CFUNCTYPE(C.c_float, UINT, INT, ERROR)(self.system[23])
        for prop, key, scale, low, high, digits in (
                (2002, "hz", 1, 0, 1000, 2),
                (2003, "ipdMm", 1000, 30, 100, 3),
                (2001, "vsyncToPhotonsMs", 1000, 0, 100, 3)):
            err = INT()
            value = number(0, prop, C.byref(err)) * scale
            if not err.value and low < value < high:
                values[key] = round(value, digits)
        return {k:v for k,v in values.items() if v}

    def controllers(self):
        if not self.system:
            return []
        role = C.CFUNCTYPE(INT, UINT)(self.system[19])
        device_type = C.CFUNCTYPE(INT, UINT)(self.system[20])
        connected = C.CFUNCTYPE(C.c_bool, UINT)(self.system[21])
        flag = C.CFUNCTYPE(C.c_bool, UINT, INT, ERROR)(self.system[22])
        number = C.CFUNCTYPE(C.c_float, UINT, INT, ERROR)(self.system[23])
        integer = C.CFUNCTYPE(INT, UINT, INT, ERROR)(self.system[24])
        found = []
        seen = set()
        for i in range(1, 64):
            if device_type(i) != 2 or not connected(i):
                continue
            err = INT()
            serial = self.property_text(i, 1002)
            if serial and serial in seen:
                continue
            seen.add(serial)
            hand = role(i)
            source = "role"
            # Only Invalid (0) permits inference. OptOut, Treadmill and Stylus
            # must never displace a hand, even if the model mentions a side.
            if hand == 0:
                hint = integer(i, 3007, C.byref(err))  # Prop_ControllerRoleHint_Int32
                hand = 0 if err.value else hint
                source = "hint"
            if hand == 0:
                source = "model"
                model = " ".join(self.property_text(i, prop) for prop in (1001, 1003, 7000))
                words = set(re.findall(r"[a-z]+", model.lower()))
                if ("left" in words) != ("right" in words):
                    hand = 1 if "left" in words else 2
            charge = active = None
            # Older drivers can supply readings without publishing this capability.
            provides = flag(i, 1026, C.byref(err))  # Prop_DeviceProvidesBatteryStatus_Bool
            if provides or err.value:
                value = number(i, 1012, C.byref(err))
                if not err.value and 0 <= value <= 1:
                    charge = round(value * 100)
                charging = flag(i, 1011, C.byref(err))
                if not err.value:
                    active = charging
            found.append(dict(side={1:"left",2:"right"}.get(hand,"other"), sideSource=source,
                              index=i, capacity=charge, charging=active))
        return found

    def value(self, section, key, kind, value=None, reset=False):
        if not self.settings:
            raise OSError("SteamVR не предоставляет IVRSettings.")
        index, tp = {"bool":(1,C.c_bool),"int":(2,INT),"float":(3,C.c_float)}[kind]
        err = INT()
        args = (section.encode(),key.encode())
        if reset:
            C.CFUNCTYPE(None,TEXT,TEXT,ERROR)(self.settings[10])(*args,C.byref(err))
        elif value is not None:
            C.CFUNCTYPE(None,TEXT,TEXT,tp,ERROR)(self.settings[index])(*args,value,C.byref(err))
        else:
            result = C.CFUNCTYPE(tp,TEXT,TEXT,ERROR)(self.settings[index+4])(*args,C.byref(err))
            if not err.value:
                return round(result,4) if kind=="float" else result
        if err.value:
            raise OSError(f"SteamVR не принял {key} (код {err.value}).")


# Limit writes to supported public scalar settings. No driver, security, safety
# boundary, firmware, diagnostic or authentication settings are changed here.
VR = {
    "steamvr": {
        "showFloor": "Показывать пол", "showGridCircles":"Окружности на сетке",
        "showStage":"Показывать площадку", "showSkydome":"Небо окружения",
        "drawTrackingReferences":"Показывать базовые станции", "enableHomeApp":"SteamVR Home",
        "saveRecenterStandingZeroPose":"Запоминать центр стоя", "saveRecenterSeatedZeroPose":"Запоминать центр сидя",
        "contrast":("Контраст", -0.5, 0.5, .01), "showPerfGraph":"График производительности в VR",
        "supersampleManualOverride":"Задавать масштаб рендеринга вручную",
        "supersampleScale":("Масштаб рендеринга",.5,2,.05),
        "allowSupersampleFiltering":"Фильтрация при масштабировании", "motionSmoothing":"Сглаживание движения",
        "showAdvancedSettings":"Расширенные настройки SteamVR", "hwSharpening":"Аппаратное повышение резкости",
        "enableLinuxVulkanAsync":"Асинхронный Vulkan", "noEdgeExitHaptics":"Отключить вибрацию на границе",
        "ipdHUD":"Показывать межзрачковое расстояние", "highlightFoveatedArea":"Показывать область фовеации",
        "hmdDisplayColorGainR":("Красный канал",.5,1.5,.01),
        "hmdDisplayColorGainG":("Зелёный канал",.5,1.5,.01),
        "hmdDisplayColorGainB":("Синий канал",.5,1.5,.01),
        "contentAwareAuroraColor":"Подбирать цвет окружения по содержимому",
        "contentAwareRoomviewMonochromeTint":"Адаптивный оттенок окружающего мира",
        "videoCaptureViewStabilize":"Стабилизация записи", "videoCaptureViewRemoveRoll":"Выравнивать горизонт при записи",
        "videoCaptureViewSmoothingTime":("Сглаживание записи, с",0,2,.05),
        "videoCaptureViewFillFromOtherEye":"Дополнять кадр со второго глаза"
    },
    "power":{
        "turnOffScreensTimeout":("Отключение дисплея без активности, с",1,600,1),
        "turnOffControllersTimeout":("Отключение контроллеров, с",30,3600,30),
        "pauseCompositorOnStandby":"Приостанавливать композитор в ожидании",
        "powerOffOnExit":"Выключать устройства при выходе", "autoLaunchSteamVROnButtonPress":"Запускать SteamVR кнопкой"
    },
    "dashboard":{
        "allowCurvature":"Изгиб панели", "classicDashboardLayout":"Классическая панель",
        "dashboardScale":("Масштаб панели",.5,2,.05), "desktopScale":("Масштаб рабочего стола",.5,2,.05),
        "cursorScale":("Размер указателя",.5,3,.1), "cursorOpacity":("Непрозрачность указателя",.1,1,.05),
        "laserLength":("Длина луча",.1,2,.05), "laserRayWidthScale":("Ширина луча",.5,3,.1),
        "autoShowGameTheater":"Кинозал для обычных игр",
        "theaterModeBrightness":("Яркость кинозала",0,1,.05),
        "theaterModeReflection":("Отражения в кинозале",0,1,.05),
        "theaterModeSharpness":("Резкость в кинозале",0,1,.05),
        "showDesktop":"Показывать рабочий стол", "enableWindowView":"Режим отдельных окон",
        "showPowerOptions":"Показывать меню питания", "allowAppQuitting":"Выход из приложений через панель"
    },
    "camera":{"showOnController":"Окружающий мир на контроллере",
              "monochromeTintHue":("Оттенок монохромного изображения",0,360,1)},
    "audio":{"muteMicMonitor":"Отключить прослушивание микрофона", "dualSpeakerAndJackOutput":"Динамики и наушники одновременно"}
}
GROUPS={"steamvr":"SteamVR","dashboard":"Панель и кинозал","camera":"Окружающий мир","power":"Режим ожидания","audio":"Аудио"}


def cmd(*args, required=False):
    try:
        proc=subprocess.run(args, stdin=subprocess.DEVNULL, capture_output=True, timeout=5,
                            env={**os.environ,"LC_ALL":"C"},text=True,errors="replace")
        if proc.returncode==0:
            return proc.stdout.strip()
        if required:
            raise OSError((proc.stderr or proc.stdout).strip()[:360] or "SteamOS отклонила команду.")
    except (OSError,subprocess.TimeoutExpired):
        if required:
            raise
    return ""


def validate(item, value):
    if "options" in item:
        if not isinstance(value,str) or value not in item["options"]:
            raise ValueError("Недопустимый вариант.")
    elif "min" in item:
        if type(value) not in (int,float) or not item["min"] <= value <= item["max"] or \
                (item["step"] >= 1 and int(value)!=value):
            raise ValueError("Недопустимое значение.")
    elif type(value) is not bool:
        raise ValueError("Ожидается переключатель.")


def read_os():
    props={}
    for line in cmd("steamosctl","get-all-properties").splitlines():
        key,_,raw=line.partition(": ")
        try:
            props[key.split(".")[-1]]=json.loads(raw.removeprefix("uint32 "))
        except ValueError:
            pass
    return props


def controls(request):
    op=request.get("op","read")
    if op not in ("read","controllers","write","reset"):
        raise ValueError("Неизвестная операция.")
    data={"items":[],"controllers":[],"info":[]}
    changes={}
    def add(key,group,label,current,write,limits=None,options=None,reset=None):
        item=dict(key=key,group=group,label=label,value=current,reset=reset is not None)
        if limits:
            item.update(min=limits[0],max=limits[1],step=limits[2])
        if options:
            item["options"]=options
        data["items"].append(item)
        changes[key]=(item,write,reset)

    vr=None
    try:
        try:
            vr=OpenVR()
            data["controllers"]=vr.controllers()
            data["headset"]=vr.headset()
        except OSError as exc:
            data["vrError"]=str(exc)
        if op=="controllers":
            return data
        if vr and DEFAULTS.is_file():
            defaults=json.loads(DEFAULTS.read_text())
            for group,settings in VR.items():
                for field,spec in settings.items():
                    default=defaults.get(group,{}).get(field)
                    kind={bool:"bool",int:"int",float:"float"}.get(type(default))
                    if not kind or isinstance(spec,str)!=(kind=="bool"):
                        continue
                    try:
                        value=vr.value(group,field,kind)
                    except OSError:
                        continue
                    limits=None if kind=="bool" else list(spec[1:])
                    if limits and kind=="int":
                        limits[2]=max(1,limits[2])
                    if limits and (not math.isfinite(value) or limits[0] > value or value > limits[1]):
                        continue
                    add("vr."+group+"."+field,GROUPS[group],spec if not limits else spec[0],value,
                        lambda v,g=group,k=field,t=kind:vr.value(g,k,t,int(v) if t=="int" else v),
                        limits,reset=lambda g=group,k=field,t=kind:vr.value(g,k,t,reset=True))
        for kind,name in [("sink","Динамики"),("source","Микрофон")]:
            device="@DEFAULT_AUDIO_"+kind.upper()+"@"
            output=cmd("wpctl","get-volume",device)
            match=re.search(r"Volume:\s+([\d.]+)",output)
            if match:
                add(kind+".level","Аудио",name+" · громкость, %",round(float(match[1])*100),
                    lambda v,d=device:cmd("wpctl","set-volume",d,str(int(v))+"%",required=True),(0,100,1))
                add(kind+".mute","Аудио","Отключить "+("вывод звука" if kind=="sink" else "микрофон"),"MUTED" in output,
                    lambda v,d=device:cmd("wpctl","set-mute",d,"1" if v else "0",required=True))
            devices=cmd("pactl","list","short",kind+"s").splitlines()
            options=[line.split()[1] for line in devices if len(line.split())>1 and not line.split()[1].endswith(".monitor")]
            current=cmd("pactl","get-default-"+kind)
            if current in options:
                add(kind+".default","Аудио",name+" · устройство",current,
                    lambda v,k=kind:cmd("pactl","set-default-"+k,v,required=True),options=options)
        for path in Path("/sys/class/backlight").glob("*/brightness"):
            if not os.access(path,os.W_OK): continue
            current=int(path.read_text())
            limit=int((path.parent/"max_brightness").read_text())
            if current>0 and limit>0:
                add("brightness","Экран","Яркость дисплея, %",round(100*current/limit),
                    lambda v,p=path,m=limit:p.write_text(str(max(1,round(v*m/100)))+"\n"),(5,100,1))
            else:
                data["info"].append(["Дисплей","Выключен · наденьте гарнитуру для настройки яркости"])
            break
        props=read_os()
        for key,prop,label,available in [
            ("performance-profile","PerformanceProfile","Профиль производительности","AvailablePerformanceProfiles"),
            ("cpu-scaling-governor","CpuScalingGovernor","Регулятор частоты CPU","AvailableCpuScalingGovernors"),
            ("cpu-scheduler","CpuScheduler","Планировщик CPU","AvailableCpuSchedulers"),
            ("gpu-performance-level","GpuPerformanceLevel","Режим GPU","AvailableGpuPerformanceLevels"),
            ("default-login-mode","DefaultLoginMode","При следующем входе",["game","desktop"])]:
            options=props.get(available) if isinstance(available,str) else available
            if options and props.get(prop) in options:
                add(key,"SteamOS",label,props[prop],lambda v,k=key:cmd("steamosctl","set-"+k,v,required=True),options=options)
        for key,prop,label in [("cpu-boost-state","CpuBoostState","Ускорение CPU"),
                               ("wifi-power-management-state","WifiPowerManagementState","Энергосбережение Wi-Fi")]:
            if props.get(prop) in (0,1):
                add(key,"SteamOS",label,bool(props[prop]),
                    lambda v,k=key:cmd("steamosctl","set-"+k,"enabled" if v else "disabled",required=True))
        for key,prop,label in [("manual-gpu-clock","ManualGpuClock","Частота GPU, МГц"),("tdp-limit","TdpLimit","Лимит мощности, Вт")]:
            if key=="manual-gpu-clock" and props.get("GpuPerformanceLevel")!="manual": continue
            low,high=props.get(prop+"Min"),props.get(prop+"Max")
            if low and high and low<=props.get(prop,0)<=high:
                add(key,"SteamOS",label,props[prop],lambda v,k=key:cmd("steamosctl","set-"+k,str(int(v)),required=True),(low,high,1))
        if props.get("MaxChargeLevel") in range(1,101):
            add("max-charge-level","SteamOS","Ограничение заряда, %",props["MaxChargeLevel"],
                lambda v:cmd("steamosctl","set-max-charge-level",str(int(v)),required=True),(max(50,props.get("SuggestedMinimumChargeLimit",50)),100,1))
        bt=cmd("bluetoothctl","show")
        power=re.search(r"Powered:\s+(yes|no)",bt)
        if power:
            add("bluetooth","Сеть","Включить Bluetooth",power[1]=="yes",
                lambda v:cmd("bluetoothctl","power","on" if v else "off",required=True))
        wifi=cmd("nmcli","-t","-f","ACTIVE,SIGNAL,FREQ,RATE","device","wifi","list","--rescan","no")
        for line in wifi.splitlines():
            if line.startswith("yes:"):
                vals=line.split(":")
                if len(vals)>=4:
                    data["info"].append(["Wi-Fi",vals[1]+"% · "+vals[2]+" · "+vals[3]])
                break
        if props.get("WifiBackend"):
            data["info"].append(["Служба Wi-Fi",props["WifiBackend"]])
        if op in ("write","reset"):
            key=request.get("key")
            if key not in changes:
                raise ValueError("Этот параметр сейчас недоступен. Обновите список.")
            item,write,reset=changes[key]
            if op=="reset" and reset:
                reset()
            elif op=="write":
                validate(item,request.get("value"))
                write(request["value"])
            else:
                raise ValueError("Сброс этого параметра недоступен.")
            return {"applied":key}
        return data
    finally:
        if vr:
            vr.close()


if __name__=="__main__":
    try:
        request=json.loads(base64.b64decode(sys.argv[1]))
        answer=controls(request)
    except Exception as exc:
        answer={"error":str(exc)[:350]}
    print("@FCC@"+json.dumps(answer,allow_nan=False),flush=True)
