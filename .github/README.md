<p align="center">
  <img src="../ui/about.png" alt="Frame Commander" width="100%">
</p>

<p align="center">
  <strong>English</strong> · <a href="./README.ru.md">Русский</a><br>
  <a href="https://alferiko.github.io/FrameCommander/"><strong>Frame Commander website</strong></a> &nbsp;·&nbsp;
  <a href="https://github.com/alferiko/FrameCommander/releases/latest"><strong>Latest release</strong></a> &nbsp;·&nbsp;
  <a href="#steam-frame-companion">VR companion</a> &nbsp;·&nbsp;
  <a href="#install-games-from-your-meta-quest-library">Meta Quest games</a> &nbsp;·&nbsp;
  <a href="#first-connection">First connection</a> &nbsp;·&nbsp;
  <a href="../BUILD.md#english">Build from source</a> &nbsp;·&nbsp;
  <a href="https://github.com/alferiko/FrameCommander/issues">Report an issue</a>
</p>

**Frame Commander** is an independent desktop app for **Steam Frame**. Start a game from your PC, copy a recording off the headset or check why a stream is stuttering. Connect over Wi-Fi, a Valve wireless adapter or a USB-C data cable using SSH and SFTP.

<!-- modules:intro -->
**[182 Steam Frame modules](./MODULES.md)** · [Search the catalog](https://alferiko.github.io/FrameCommander/modules/) · Install 98 modules in two clicks.
<!-- /modules -->

## Download 0.6.11

| Package | When to choose it |
| --- | --- |
| **[Windows installer](https://github.com/alferiko/FrameCommander/releases/download/v0.6.11/FrameCommander-0.6.11-Setup-x64.exe)** | **Start here on Windows.** The English and Russian setup wizard checks for missing components and offers to install them. |
| [Windows portable](https://github.com/alferiko/FrameCommander/releases/download/v0.6.11/FrameCommander-0.6.11-Portable-win-x64.zip) | Extract and run. Includes both .NET runtimes. Requires WebView2. |
| [Windows compact](https://github.com/alferiko/FrameCommander/releases/download/v0.6.11/FrameCommander-0.6.11-win-x64.zip) | Smallest download. Requires .NET 8 Desktop Runtime, ASP.NET Core Runtime 8 and WebView2. |
| [Linux preview](https://github.com/alferiko/FrameCommander/releases/download/v0.6.11/FrameCommander-0.6.11-linux-x64-preview.tar.gz) | Extract and run `./FrameCommander`. Includes .NET. See the [GTK and WebKitGTK requirements](../linux/README.md). |

All builds target x86-64. [SHA-256 checksums](https://github.com/alferiko/FrameCommander/releases/download/v0.6.11/SHA256SUMS.txt) · [Release notes](https://github.com/alferiko/FrameCommander/releases/tag/v0.6.11) · [Windows setup](../setup/README.md)

## Steam Frame companion

**Pin the panel to your preferred wrist to check game FPS, CPU and GPU load, and the last 30 seconds of temperature readings.** Start recording or toggle your microphone from the same panel without leaving the game.

Choose **Install** when you first connect the headset, or install later from Commander settings on your PC. Open **Steam → Frame Commander** in VR. The companion starts with SteamVR by default and supports English, Russian and German.

![Companion settings with a preview of the right wrist panel and sample readings](./screenshots/companion-en.png)

- **Position the panel.** Open **Settings → Panel position** and choose either wrist, **Headset** or **In room**. Point at the panel and hold the trigger to move it. Use the arrows for precise adjustments, set the width and select **Save**. Each anchor remembers its own position, angle and width.
- **Record without a PC.** In companion settings, enable **Show panel** and **Recording tab**. Videos default to `~/Videos/FrameCommanderRecords/FCVID_…mp4` on your headset. The recorder compensates for hardware encoder latency to keep audio in sync.
- **Manage modules in VR.** Search the [catalog](#community-modules) by name, author or description. The headset lists modules that support automatic installation. Review the requirements and confirm the installation. Downloads need internet access. To remove a module, close it and open **Modules → Installed**.
- **Uninstall Companion.** In Commander settings on your PC, select **Frame Commander Companion → Uninstall**. Your recordings, settings and installed modules stay on the headset.
- **Connect Commander for Windows.** Transfer files in either direction from VR and see PC metrics during a PC VR game. Commander shares `Downloads/steam_frame` by default. Choose a different folder on the PC or turn off **PC metrics and file sharing** in Commander settings.

Windows and Linux Preview can both install the companion. Headset metrics, recording and module management work with the PC disconnected. **Commander updates the companion automatically when you reconnect.** Updates wait for recordings, file transfers and module installations to finish.

## Install games from your Meta Quest library

**Play compatible Quest games you already own on Steam Frame.** Frame Commander downloads the game and its additional files from Meta, transfers them to the headset and adds a shortcut with cover art to your Steam library.

1. Open **Meta** and follow **How to get a Quest library token**. Enter your own token, allow Commander to check your purchases and select **Connect**.
2. Connect your Steam Frame. Choose a game and open **Details** to see which version the FramePort community has tested.
3. Select **Install**, check the game version and review the **Apply FramePort profile** option if a profile is available. Confirm the installation, then select **Play** or launch the game from Steam on your headset.

Quest library access is experimental. License checks still apply. Some titles require Quest services that Steam Frame lacks.

## Community modules

**[Full module list on GitHub](./MODULES.md)** · **[Search and filter modules](https://alferiko.github.io/FrameCommander/modules/)**

<!-- modules:details -->
Frame Commander 0.6.11 includes all 182 projects in this directory. Install 98 modules in two clicks.
<!-- /modules -->

Connect your headset and open **Modules → Automatic install**. Try **Full Keyboard** for typing in VR or **FramePlayerX** for watching videos.

1. Click **Install** next to the module.
2. Review the source and proposed changes, then confirm the installation.

A short setup guide opens when installation finishes. Select **How to enable** to read it again. Each catalog entry links to the author’s GitHub repository.

[![Steam Frame module catalog with Install buttons, GitHub stars and downloads](./screenshots/modules-en.png)](./screenshots/modules-en.png)

Sort by stars or downloads and check the author’s repository. Hover over the AI icons on a module card to see the tools used. The [AI filter](https://alferiko.github.io/FrameCommander/modules/?ai=used) includes README disclosures and commit author and co-author credits.

### Catalog updates

Commander checks GitHub at startup and verifies the catalog’s digital signature before applying an update. It syncs the catalog with the companion when your headset is connected. New listings and setup guides can arrive between app releases. Your installed modules stay unchanged.

In **Modules**, click the catalog date to see what changed and check the sync status. The date uses UTC. A second release on the same day gets **(2)**. Choose **Restore catalog** with the previous date to roll back and pause automatic catalog updates. Select **Resume updates** in the same window when you’re ready.

## First connection

1. On the headset, enable **Settings → System → Developer Mode**. Under **Developer**, select **Set User Password**.
2. Connect both devices to the same trusted network or plug a USB-C data cable into the rear port of the headset.
3. Open Frame Commander. Try `frame` on port `22` with username `steamos`. If the name does not resolve, use the IP address shown in the headset’s network settings.
4. Choose **Connect** and compare the SSH host key fingerprint with the one on your headset before accepting it. You can save the login and enable automatic connection later.

[Headset setup guide](https://partner.steamgames.com/doc/steamhardware/steamframe/setup?l=english) · [SSH and sensors](../SSH.md) · [Security](../SECURITY.md)

## Your headset at a glance

Pin the sensors you care about to the home screen. Check controller batteries and free space before a session, then press **Play again** to return to your last game. The sidebar is customizable and you can switch between English and Russian.

![Home with controller batteries, CPU and GPU load, temperature and storage](./screenshots/home-en.png)

<p align="center"><em>Windows interface with sample data. Select a screenshot to see it at full size.</em></p>

| [Files](./screenshots/files-en.png) | [Wi-Fi diagnostics](./screenshots/network-en.png) | [Tools](./screenshots/tools-en.png) |
| :---: | :---: | :---: |
| [![Two-pane SFTP file manager](./screenshots/files-en.png)](./screenshots/files-en.png) | [![Live signal, noise and channel charts](./screenshots/network-en.png)](./screenshots/network-en.png) | [![Streaming, input and recovery tools](./screenshots/tools-en.png)](./screenshots/tools-en.png) |

## What you can do

- **Move files both ways.** Drag folders between the PC and headset, preview images and decide whether to overwrite, skip or keep both files. Change permissions and ownership on SteamOS.
- **Manage games and apps.** Browse Steam, launch or stop installed games and add Linux, Proton and Android titles. Explore F-Droid and Flatpak apps.
- **Share a session.** Mirror the headset with audio for OBS or Discord. Choose up to 1080p and 60 FPS, with Qualcomm Iris hardware encoding where available. View the PC desktop in VR or open a VR180/360 video.
- **Find a bottleneck.** Compare latency and transfer rates across connections. Check the Wi-Fi noise floor and channel utilization alongside CPU, GPU and battery readings. Available metrics depend on the drivers.
- **Work on SteamOS.** Use multiple interactive SSH terminals, send keystrokes or move the pointer remotely. Import screenshots and recordings, export clips and back up supported saves and settings.

> Backups may contain account data and are **unencrypted**. Keep them private. Review third-party modules before installation.

## Updates and project

Check for stable releases from the **Help** menu and read the release notes in the update dialog. Frame Commander selects the package for your installation, verifies its size and SHA-256 digest and asks before installing.

Open **Help → Report a bug** to preview a diagnostic report, save it as a ZIP and attach it to a GitHub issue. Attachments in this repository are public.

Thanks to **spoopyghosty0** and the [FramePort contributors](https://github.com/spoopyghosty0/frameport) for the Quest compatibility database, install profiles and patcher.

[Full manual in Russian](../README.md) · [Build guide](../BUILD.md) · [MIT license for project code](../LICENSE) · [Third-party code and media](../THIRD_PARTY_NOTICES.md)

Frame Commander is a community project independent of Valve and Meta.

> **AI assistance** · I used AI tools to help write code, debug Frame Commander and prepare the documentation.
