# Frame Commander · Linux x86-64 · Preview

## Запуск

Распакуйте архив в доступную для записи папку в домашнем каталоге. В этой папке Frame Commander создаёт `Settings`, `Cache`, `Pictures`, `Videos` и резервные копии. При обновлении закройте приложение и сохраните эти каталоги.

Обычный архив включает .NET 8 и ASP.NET Core 8. Нужна графическая сессия Linux с glibc, GTK 3 и WebKitGTK 4.1 версии 2.40 или новее. Для сохранения пароля SSH и токена Meta нужны `secret-tool` и работающая служба Secret Service с разблокированной связкой ключей. Для входа без сохранения они не нужны. Для показа трансляции в отдельном окне WebKitGTK использует системные кодеки GStreamer. Если видео не воспроизводится, нажмите «Открыть в браузере».

Пример установки зависимостей в Debian 12 и Ubuntu 24.04

```sh
sudo apt install libwebkit2gtk-4.1-0 libsecret-tools
# Дополнительно для трансляции с ПК и диагностики сети
sudo apt install python3-gi gir1.2-gtk-3.0 gir1.2-gstreamer-1.0 gstreamer1.0-plugins-base gstreamer1.0-plugins-good gstreamer1.0-x gstreamer1.0-pipewire xdg-desktop-portal iw iproute2 pkexec
```

Перейдите в распакованную папку и запустите программу от обычного пользователя

```sh
./FrameCommander
```

Если папку перенесли с Windows без архива и права запуска потерялись, выполните `chmod +x FrameCommander resources/frame-commander`. Ключи Windows DPAPI в Linux недоступны. При первом подключении проверьте отпечаток SSH гарнитуры и заново введите пароль либо выберите закрытый ключ. Пароль и токен сохраняются зашифрованными. Ключ хранится в системной связке ключей отдельно от файлов.

## Работа в Linux

- **Файлы.** Перетащите локальный файл или папку в окно приложения либо между панелями. Можно выбрать файл в системном диалоге. Локальные пути чувствительны к регистру.
- **Экран ПК.** В X11 выберите монитор. В Wayland после запуска выберите монитор или окно через системный диалог. Нужны PipeWire и служба портала для вашего рабочего стола. SteamOS получает видео без звука с разрешением 1280 × 720, до 12 кадров/с. Кнопка проверки показывает цветные полосы на 15 секунд без чтения экрана. Просмотр с гарнитуры на ПК имеет отдельные настройки качества.
- **Подключение.** По Wi-Fi введите имя или адрес гарнитуры. После первого входа можно включить автоподключение. Для USB-C нужны кабель с данными, режим разработчика и интерфейс cdc_ncm с адресом ПК `10.86.200.234` и маршрутом к `10.86.200.233`. Для прямого соединения через адаптер Valve требуется драйвер Linux и установленное сопряжение. Программа проверяет интерфейс и маршрут перед переключением.
- **Радиоканал.** Набор показателей зависит от драйвера и прав на чтение через `iw`. Для управления интерфейсом и изменения региона нужен агент Polkit. Смена общего радиорегиона влияет на все подключения Wi-Fi. Выбирайте только страну, в которой находитесь. Если регион задаётся драйвером, доступен только просмотр.
- **Внешние приложения.** Для Miracast установите [Pengucast](https://github.com/hTulu07/pengucast) с поддержкой Wi-Fi Direct. При запуске приёмник становится видимым. Для RDP используйте Remmina или FreeRDP. Steam Link и Remmina поддерживаются также через Flatpak.
- **Приложения Quest.** Для подготовки игр применяется [FramePort 1.4.2 для Linux x64](https://github.com/spoopyghosty0/frameport/releases/tag/v1.4.2). Пакет загружается по запросу и проверяется по SHA-256. При первом запуске патчера нужен интернет для загрузки его инструментов.

## English

Extract the archive into a writable folder in your home directory and run `./FrameCommander` as a regular user. Keep Settings, Cache, captures and backups when updating. If copying from Windows, restore permissions with `chmod +x FrameCommander resources/frame-commander`. The standard build includes .NET 8 and ASP.NET Core 8. Use a glibc Linux desktop with GTK 3 and WebKitGTK 4.1 (2.40+). See the two apt commands above for basic dependencies and optional capture and networking tools.

- **Credentials and files.** Verify the SSH host key on first login. Windows DPAPI credentials cannot be reused. Saving a password or Meta token requires secret-tool and an unlocked Secret Service keyring. Encrypted files remain in Settings. Drop local files and folders into the app or drag them between panels.
- **Desktop sharing.** Select an X11 monitor or approve a screen or window in the Wayland portal. Wayland requires PipeWire and the desktop-specific portal backend. SteamOS receives video only at 1280 × 720, up to 12 fps. Test display sends color bars for 15 seconds without capturing the desktop. Headset-to-PC streaming has separate quality controls. If the GStreamer codecs for WebKitGTK are missing, use Open in browser.
- **Networking.** Use the headset name or IP over Wi-Fi. USB-C requires a data cable, Developer Mode and cdc_ncm with a host address of `10.86.200.234` and a route to `10.86.200.233`. Pair the Valve adapter with the headset and install its Linux driver before switching. Wireless metrics depend on driver support and permissions for iw. A Polkit agent handles requests to change link state or country. Only apply the physical country. Changing the system-wide regulatory domain can disconnect all Wi-Fi interfaces. Driver-managed domains are read-only.
- **Optional software.** Miracast uses [Pengucast](https://github.com/hTulu07/pengucast) with Wi-Fi Direct. Opening the receiver makes the computer visible. Use Remmina or FreeRDP for RDP. Steam Link and Remmina can also run via Flatpak. Quest preparation downloads and verifies [FramePort 1.4.2 for Linux x64](https://github.com/spoopyghosty0/frameport/releases/tag/v1.4.2) on demand. Initial tool setup needs internet access.

## Сборка / Build

From the repository root, use Python 3.9+ and a .NET SDK supporting .NET 8. On Windows, replace `python3` with `python`.

```sh
python3 linux/build.py
```

The build produces an unpacked directory, a tar.gz archive with executable permissions and a SHA-256 file under `out`. Use `--out PATH` to change the destination. The optional `--framework-dependent` variant requires ASP.NET Core Runtime 8 on the host.

Run `./FrameCommander --version` from the extracted directory to see the version without starting the graphical interface.

Linux desktop libraries include [GTK](https://gitlab.gnome.org/GNOME/gtk), [GdkPixbuf](https://gitlab.gnome.org/GNOME/gdk-pixbuf), [GLib](https://gitlab.gnome.org/GNOME/glib), [WebKitGTK](https://github.com/WebKit/WebKit) and [libsecret](https://gitlab.gnome.org/GNOME/libsecret). Bundled notices are in `resources/licenses`.
