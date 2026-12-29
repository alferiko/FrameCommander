# Сторонние компоненты Frame Commander

Лицензия MIT проекта распространяется только на авторский код Frame Commander.
Для чужого кода, каталогов, изображений, музыки и моделей действуют условия их
правообладателей. Упоминание автора само по себе не даёт разрешения на распространение.

В исходниках тексты лицензий поставляемых компонентов находятся в `vendor/` и в пакетах
NuGet. В готовой сборке ищите их в `resources/licenses/`. Набор файлов зависит от ОС и
от того, входит ли среда .NET в сборку. При передаче копии сохраняйте соответствующие
лицензии и уведомления. Ниже приведены ссылки на оригинальные проекты.

## Библиотеки и утилиты в поставке

| Компонент | Для чего используется | Лицензия и уведомления |
| --- | --- | --- |
| [SSH.NET 2026.0.1](https://github.com/sshnet/SSH.NET) | SSH, SFTP и интерактивный терминал | MIT, `SSH.NET-LICENSE.txt` |
| [BouncyCastle.Cryptography](https://github.com/bcgit/bc-csharp) | Зависимость SSH.NET | [Лицензия Bouncy Castle на основе MIT](https://www.bouncycastle.org/about/license/). Встроенная модификация Bzip2 указана в [метаданных пакета](https://www.nuget.org/packages/BouncyCastle.Cryptography/2.7.0) под Apache-2.0 |
| [Makaretu.Dns.New 3.1.2](https://github.com/jdomnitz/net-dns) | Обнаружение устройств по mDNS | MIT, `Makaretu.Dns.New-LICENSE.txt` |
| [YamlDotNet 18.1.2](https://github.com/YamlDotNet/YamlDotNet) | Чтение рецептов совместимости | MIT, `YamlDotNet-LICENSE.txt` |
| [Lobe Icons](https://github.com/lobehub/lobe-icons/tree/c71762f85b4eb965f369de91a1063cd5cebbd623/packages/static-svg/icons) | Значки ИИ в каталоге модулей | MIT, LobeHub, `LobeIcons-LICENSE.txt` |
| [xterm.js 6.0.0 и FitAddon 0.11.0](https://github.com/xtermjs/xterm.js) | Терминал, его стили и изменение размера | MIT, `xterm-LICENSE.txt` и `xterm-fit-LICENSE.txt` |
| [SteamOS Devkit Client](https://gitlab.steamos.cloud/devkit/steamos-devkit/-/tree/9a1a28240c232e1ef9f8ec4202cddaf868e4bb0e/client/devkit-utils) | `devkit_utils.py` и `steam-client-create-shortcut` для добавления игр в Steam | MIT, Valve Software и Collabora Ltd, `VALVE-LICENSE.txt` |
| [Microsoft.Web.WebView2 1.0.4402.50](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4402.50) | Элементы управления и загрузчик WebView2 для Windows | [Условия конкретной версии SDK](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4402.50/License). [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) устанавливается отдельно по условиям Microsoft |
| [.NET 8 и Microsoft.Extensions](https://github.com/dotnet/runtime), [Windows Forms](https://github.com/dotnet/winforms), [ASP.NET Core и Kestrel](https://github.com/dotnet/aspnetcore) | Платформа, интерфейс Windows, локальный сервер, Logging.Abstractions и DependencyInjection.Abstractions | Основной код MIT. Для отдельных частей действуют уведомления соответствующего пакета и [THIRD-PARTY-NOTICES](https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT) |

Версии прямых зависимостей заданы в `FrameControlCenter.csproj` и
`linux/FrameCommander.Linux.csproj`. Точный список после восстановления зависимостей
для конкретной платформы находится в её `obj/project.assets.json`.

## Компаньон для Steam Frame

В Windows помощник `CompanionPC.exe` использует [OpenVR](https://github.com/ValveSoftware/openvr)
(`openvr_api.dll`, BSD-3-Clause, `OpenVR-LICENSE.txt`) для получения частоты кадров игры и задержки передачи.
Библиотека `CompanionSensors.dll` поставляется в готовом виде. Для части показателей
она может читать данные установленного драйвера NVIDIA или HWiNFO. Эти программы
в состав Commander не входят.

В пакет `vendor/frame-companion.tgz` входят библиотека [OpenVR](https://github.com/ValveSoftware/openvr)
(BSD-3-Clause), шрифт [Inter](https://github.com/rsms/inter) (OFL-1.1) и компоненты
[FrameORec](https://github.com/alferiko/FrameORec) 0.3.5 для записи, настройки видео и калибровки запястья. Тексты лицензий OpenVR, Inter и встроенного кода захвата Frame Commander находятся в
каталоге `licenses` установленного компаньона. Сами модули из его каталога загружаются
отдельно только по запросу пользователя.

## Каталоги и источники данных

- **[FramePort](https://github.com/spoopyghosty0/frameport)** — спасибо spoopyghosty0 и
  сообществу за рецепты и сведения о совместимости Quest. В `vendor/FramePort-Catalog.zip`
  находятся неизменённые [исходные YAML выбранной ревизии](https://github.com/spoopyghosty0/frameport/tree/9405895aea8d0f1dd96aa45a42822e22dd302f41/catalog/games)
  под GPL-3.0-only. Frame Commander добавляет производный индекс `index.json`
  с выбранными полями для Quest. В архиве сохранены `LICENSE`, `SOURCE.txt` и
  `THIRD_PARTY_NOTICES.md` самого FramePort. Архив входит в поставку целиком.
  Подготовка индекса описана в `catalog/frameport_catalog.py`.
- **[F-Droid](https://f-droid.org/)** — файлы `catalog/fdroid.gz` и `catalog/fdroid.en.gz`
  содержат выборку полей публичного индекса, подготовленную `catalog/generate.py`.
  [Тексты и названия](https://f-droid.org/docs/All_About_Descriptions_Graphics_and_Screenshots/)
  могут поступать как из [fdroiddata](https://gitlab.com/fdroid/fdroiddata), так и из
  репозиториев разработчиков приложений. Единую лицензию на все описания подтвердить
  не удалось. APK загружаются отдельно. Условия каждого приложения смотрите в его карточке.
- **Модули сообщества** — для подбора проектов в `catalog/community.json` и
  `Modules/community.json` использованы данные [Frame Commons](https://github.com/frame-commons/catalog)
  (CC0-1.0 для данных) и список [Awesome Steam Frame](https://github.com/kosantosbik/awesome-steam-frame)
  (GPL-3.0). Статистика поступает из [GitHub](https://docs.github.com/rest) и
  [Shields.io](https://github.com/badges/shields). Запись в каталоге содержит ссылку
  на проект. Сами модули распространяются их авторами на условиях конкретных репозиториев.
- Описания и обложки из [Steam](https://store.steampowered.com/),
  [Meta Horizon Store](https://www.meta.com/experiences/) и сведения
  [Flathub](https://flathub.org/) запрашиваются отдельно. Права на приложения, названия,
  иллюстрации и товарные знаки остаются у их правообладателей.

## Музыка, модель и графика

| Материал | Автор и источник | Условия |
| --- | --- | --- |
| `ui/triage.mp3` | [Half-Life 2 — Triage at Dawn (synthwave remix)](https://www.youtube.com/watch?v=vy3KBgT1dRw), [morch kovalski](https://www.youtube.com/channel/UCsychNxi_pV1INkuZZ0wtMw) ([источник атрибуции](https://steamcommunity.com/sharedfiles/filedetails/?id=1461030224)). Автор [исходной темы](https://store.steampowered.com/app/1554570/) — Kelly Bailey | Запись предоставлена владельцем проекта. Открытая лицензия и разрешение на распространение записи в исходниках и сборках не подтверждены |
| `ui/companion_cube.glb` | [Companion Cube](https://sketchfab.com/3d-models/companion-cube-47502a51b211475b9750b04b4b1dffc4), [Michael Klement](https://sketchfab.com/mklement) | [CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/), только некоммерческое использование. Модель без изменений. В интерактивном руководстве Windows те же данные могут храниться в Base64 |
| `app-icon.png`, `frame.ico`, `setup/box.png`, `ui/about.png`, `ui/headset.svg`, `ui/frame.png`, `ui/frame-arcturus.png` | Оформление приложения и установщика предоставлено проектом | Отдельная открытая лицензия на графику не указана. Условия использования изображённых устройств, персонажей и символики определяют соответствующие правообладатели |

Перед публичным распространением проверьте разрешения на музыку и графику, а также
совместимость предполагаемого использования модели с ограничением NonCommercial.

## Компоненты, загружаемые по запросу

Для подготовки игр вызывается отдельный процесс [FramePort 1.4.2](https://github.com/spoopyghosty0/frameport/releases/tag/v1.4.2)
(GPL-3.0-only). Его исполняемый пакет не входит в архив каталога. На Windows для этой
операции отдельно загружается [CPython](https://github.com/python/cpython)
[по условиям Python Software Foundation](https://docs.python.org/3/license.html).

В зависимости от игры сам FramePort может использовать
[OVRPort](https://github.com/Android-XR-Bridge/OVRPort) (GPL-3.0),
[OpenXR SDK](https://github.com/KhronosGroup/OpenXR-SDK) (Apache-2.0 или MIT),
[PyYAML](https://github.com/yaml/pyyaml) (MIT), [LuaJIT](https://github.com/LuaJIT/LuaJIT) (MIT),
[Eclipse Temurin](https://github.com/adoptium/temurin21-binaries) (GPL-2.0 с Classpath Exception),
[apksigner](https://android.googlesource.com/platform/tools/apksig/) (Apache-2.0)
и [Cpp2IL](https://github.com/SamboyCoding/Cpp2IL) (MIT). Состав и исключения, включая
условия заголовков Meta SDK, указаны в [уведомлениях FramePort](https://github.com/spoopyghosty0/frameport/blob/v1.4.2/THIRD_PARTY_NOTICES.md).

## Системные компоненты

Следующие библиотеки, службы и утилиты используются на компьютере или на гарнитуре
при наличии соответствующей функции. Версии определяет установленная система.
Для пакетов с несколькими лицензиями смотрите уведомления именно своей сборки.

- Интерфейс Linux и системное хранилище используют [GTK 3](https://gitlab.gnome.org/GNOME/gtk),
  [GdkPixbuf](https://gitlab.gnome.org/GNOME/gdk-pixbuf),
  [libsecret](https://gitlab.gnome.org/GNOME/libsecret) и
  [PyGObject](https://gitlab.gnome.org/GNOME/pygobject) (семейство LGPL),
  [WebKitGTK](https://github.com/WebKit/WebKit) (в том числе LGPL и BSD).
- Для захвата и удалённого рабочего стола предусмотрены [GStreamer](https://gitlab.freedesktop.org/gstreamer/gstreamer)
  (ядро LGPL, плагины зависят от сборки), [xdg-desktop-portal](https://github.com/flatpak/xdg-desktop-portal)
  (LGPL), [Pengucast](https://github.com/hTulu07/pengucast) (MIT),
  [Remmina](https://gitlab.com/Remmina/Remmina) (GPL), [FreeRDP](https://github.com/FreeRDP/FreeRDP)
  (Apache-2.0) и [Polkit](https://gitlab.freedesktop.org/polkit/polkit) (LGPL).
- В SteamOS используются [Linux](https://github.com/torvalds/linux) (GPL-2.0 с исключениями),
  [systemd](https://github.com/systemd/systemd), [OpenSSH](https://github.com/openssh/openssh-portable),
  [SteamOS Manager](https://gitlab.steamos.cloud/holo/steamos-manager),
  [Lepton](https://gitlab.steamos.cloud/frame-public/lepton),
  [Proton](https://github.com/ValveSoftware/Proton), [Steam Linux Runtime](https://github.com/ValveSoftware/steam-runtime),
  [Podman](https://github.com/containers/podman) (Apache-2.0), [Flatpak](https://github.com/flatpak/flatpak)
  (LGPL), [OpenVR SDK](https://github.com/ValveSoftware/openvr) (BSD-3-Clause),
  [Gamescope](https://github.com/ValveSoftware/gamescope) и [xprop](https://gitlab.freedesktop.org/xorg/app/xprop).
  Steam, SteamVR и другие продукты Valve устанавливаются отдельно.
- Для видео и звука используются [FFmpeg, ffprobe и ffplay](https://ffmpeg.org/legal.html)
  (LGPL или GPL в зависимости от конфигурации), [x264](https://code.videolan.org/videolan/x264),
  [SDL](https://github.com/libsdl-org/SDL), [libyuv](https://chromium.googlesource.com/libyuv/libyuv/),
  [v4l-utils](https://git.linuxtv.org/v4l-utils.git/), [GNU Coreutils](https://www.gnu.org/software/coreutils/),
  [PipeWire](https://gitlab.freedesktop.org/pipewire/pipewire),
  [WirePlumber](https://gitlab.freedesktop.org/pipewire/wireplumber) и
  [PulseAudio](https://gitlab.freedesktop.org/pulseaudio/pulseaudio).
- Ввод и буфер обмена используют [libX11](https://gitlab.freedesktop.org/xorg/lib/libx11),
  [libXtst](https://gitlab.freedesktop.org/xorg/lib/libxtst), [wl-clipboard](https://github.com/bugaevc/wl-clipboard),
  [xclip](https://github.com/astrand/xclip), [Klipper](https://invent.kde.org/plasma/plasma-workspace)
  и [dbus-python](https://gitlab.freedesktop.org/dbus/dbus-python).
- Для сети и Bluetooth задействованы [NetworkManager](https://gitlab.freedesktop.org/NetworkManager/NetworkManager),
  [iproute2](https://git.kernel.org/pub/scm/network/iproute2/iproute2.git),
  [iw](https://git.kernel.org/pub/scm/linux/kernel/git/jberg/iw.git) и [BlueZ](https://github.com/bluez/bluez).

## Инструменты сборки

- [.NET SDK](https://github.com/dotnet/sdk), [PowerShell](https://github.com/PowerShell/PowerShell)
  и [Markdig](https://github.com/xoofx/markdig) (основной код MIT, Markdig под BSD-2-Clause).
  Установщик Windows создаётся с [Inno Setup](https://github.com/jrsoftware/issrc)
  по [Inno Setup License](https://jrsoftware.org/files/is/license.txt), Jordan Russell и Martijn Laan.
