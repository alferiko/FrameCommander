; Compile via ..\build-setup.ps1. Only a fresh framework-dependent publish is accepted.
#ifndef Payload
  #error Run build-setup.ps1 to prepare the application files
#endif
#define Title "Frame Commander"
#define ProgramFile "Frame Commander.exe"
#define RemovalArgs "/SILENT /NORESTART /FrameCommanderUI"

[Setup]
AppId={{991F4D59-0A42-44A0-9915-FFC2215274D3}
AppName={#Title}
DefaultDirName={localappdata}\Programs\Frame Commander
AppVersion={#AppVersion}
AppVerName={#Title} {#AppVersion}
VersionInfoVersion={#AppVersion}.0
VersionInfoProductName={#Title}
VersionInfoDescription={#Title} Setup
VersionInfoCompany=zer0k0
AppPublisher=zer0k0
SetupArchitecture=x64
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
PrivilegesRequired=lowest
DisableWelcomePage=no
DisableDirPage=no
DisableProgramGroupPage=yes
DisableReadyPage=no
DisableReadyMemo=yes
DisableFinishedPage=no
DisableStartupPrompt=yes
ShowLanguageDialog=no
LanguageDetectionMethod=uilanguage
UninstallDisplayIcon={app}\{#ProgramFile}
SetupIconFile=..\frame.ico
WizardStyle=modern dark windows11 includetitlebar hidebevels
WizardBackColor=#202b39
WizardImageBackColor=#202b39
WizardSmallImageBackColor=#202b39
WizardImageFile=box.png
WizardSmallImageFile={#HeaderIcon}
WizardSizePercent=132,128
WizardResizable=no
Compression=lzma2/ultra64
SolidCompression=yes
LZMANumFastBytes=273
LZMANumBlockThreads=1
LZMAMatchFinder=BT
LZMAAlgorithm=1
CloseApplications=yes
RestartApplications=no
SetupLogging=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Messages]
en.UninstallAppFullTitle=Uninstall — Frame Commander
ru.UninstallAppFullTitle=Удаление — Frame Commander
en.ConfirmUninstall=Uninstall Frame Commander?%n%nYour settings, downloads and backups will be kept.
ru.ConfirmUninstall=Удалить Frame Commander?%n%nНастройки, загрузки и резервные копии останутся на компьютере.
en.WizardUninstalling=Uninstalling Frame Commander
ru.WizardUninstalling=Удаление Frame Commander
en.UninstallStatusLabel=Please wait while the application is being removed.
ru.UninstallStatusLabel=Дождитесь завершения удаления.
en.StatusUninstalling=Removing application files
ru.StatusUninstalling=Удаление файлов программы
en.UninstalledAll=Frame Commander has been uninstalled.%n%nYour personal files have been kept.
ru.UninstalledAll=Frame Commander удалён.%n%nВаши файлы сохранены.
en.WelcomeLabel1=Frame Commander
ru.WelcomeLabel1=Frame Commander
en.WelcomeLabel2=Manage your Steam Frame, install games and transfer files from your PC.
ru.WelcomeLabel2=Управляйте Steam Frame, устанавливайте игры и переносите файлы с компьютера.
en.WizardSelectDir=Installation folder
ru.WizardSelectDir=Папка установки
en.SelectDirDesc=Choose where to install Frame Commander.
ru.SelectDirDesc=Выберите, где установить Frame Commander.
en.SelectDirLabel3=The application saves settings and downloads next to the executable. Choose a folder you can write to.
ru.SelectDirLabel3=Программа хранит настройки и загрузки в папке установки. Выберите папку с правами на запись.
en.DiskSpaceMBLabel=[mb] MB of free space required
ru.DiskSpaceMBLabel=Требуется [mb] МБ свободного места на диске
en.DiskSpaceGBLabel=[gb] GB of free space required
ru.DiskSpaceGBLabel=Требуется [gb] ГБ свободного места на диске
en.WizardReady=Ready to install
ru.WizardReady=Всё готово к установке
en.ReadyLabel1=Review the installation settings for Frame Commander.
ru.ReadyLabel1=Проверьте параметры установки Frame Commander.
en.ReadyLabel2b=Click Install to continue, or Back to change the settings.
ru.ReadyLabel2b=Нажмите «Установить», чтобы продолжить, или «Назад», чтобы изменить параметры.
en.WizardInstalling=Installing Frame Commander
ru.WizardInstalling=Установка Frame Commander
en.InstallingLabel=Please wait while Setup installs the application.
ru.InstallingLabel=Дождитесь завершения установки.
en.FinishedHeadingLabel=Installation complete
ru.FinishedHeadingLabel=Установка завершена
en.FinishedLabel=Frame Commander {#AppVersion} is ready to use.
ru.FinishedLabel=Frame Commander {#AppVersion} готов к работе.
en.FinishedLabelNoIcons=Frame Commander {#AppVersion} is ready to use.
ru.FinishedLabelNoIcons=Frame Commander {#AppVersion} готов к работе.

[CustomMessages]
en.RemoveLink=Uninstall Frame Commander
ru.RemoveLink=Удалить Frame Commander
en.RemoveTitle=Uninstall Frame Commander?
ru.RemoveTitle=Удалить Frame Commander?
en.RemoveHint=The application and its shortcuts will be removed.
ru.RemoveHint=Программа и её ярлыки будут удалены.
en.KeepFiles=Your files will be kept
ru.KeepFiles=Ваши файлы сохранятся
en.FilesKept=Your files have been kept
ru.FilesKept=Ваши файлы сохранены
en.KeptHint=Your settings, downloads and backups are still on this PC.
ru.KeptHint=Настройки, загрузки и резервные копии остались на компьютере.
en.KeepHint=Settings, downloads and backups will stay on this PC.
ru.KeepHint=Настройки, загрузки и резервные копии останутся на компьютере.
en.RemoveAction=Uninstall
ru.RemoveAction=Удалить
en.RemoveFinished=Uninstall complete
ru.RemoveFinished=Удаление завершено
en.Removed=Frame Commander has been uninstalled.
ru.Removed=Программа Frame Commander удалена.
en.CheckFolder=Check the installation folder
ru.CheckFolder=Проверьте папку установки
en.RemovePartial=Some files remain
ru.RemovePartial=Остались файлы программы
en.RemoveLater=Close Frame Commander and check the folder after restarting Windows.
ru.RemoveLater=Закройте Frame Commander и проверьте папку после перезагрузки Windows.
en.CloseAction=Close
ru.CloseAction=Закрыть
en.Edition=VERSION {#AppVersion}    /    WINDOWS x64
ru.Edition=ВЕРСИЯ {#AppVersion}    /    WINDOWS x64
en.NextStep=Before installation
ru.NextStep=Перед установкой
en.WhatNext=Click Next to check your PC. If any Microsoft components are missing, you can install them automatically or choose a manual download.
ru.WhatNext=Нажмите «Далее», чтобы проверить компьютер. Недостающие компоненты Microsoft можно будет установить автоматически или скачать вручную.
en.CheckTitle=System requirements
ru.CheckTitle=Проверка компонентов
en.CheckDescription=Frame Commander requires three Microsoft components.
ru.CheckDescription=Для запуска Frame Commander нужны три компонента Microsoft.
en.DesktopHint=Application window and .NET runtime
ru.DesktopHint=Окно приложения и среда .NET
en.AspHint=Local streaming and phone access
ru.AspHint=Трансляция и доступ с телефона
en.WebHint=Interface and video playback
ru.WebHint=Интерфейс и воспроизведение видео
en.Installed=Installed
ru.Installed=Установлен
en.Missing=Missing
ru.Missing=Отсутствует
en.AllReady=All components are installed. Click Next to choose a folder.
ru.AllReady=Все компоненты установлены. Нажмите «Далее», чтобы выбрать папку.
en.HelpMissing=Click Download and install, or download the missing components from Microsoft yourself. After a manual installation, click Check again.
ru.HelpMissing=Нажмите «Скачать и установить» или скачайте компоненты вручную с сайта Microsoft. После ручной установки нажмите «Проверить снова».
en.Manual=Download manually
ru.Manual=Скачать вручную
en.CheckAgain=Check again
ru.CheckAgain=Проверить снова
en.InstallMissing=Download and install
ru.InstallMissing=Скачать и установить
en.FetchTitle=Downloading components
ru.FetchTitle=Загрузка компонентов
en.FetchBody=Downloading the missing installers from Microsoft.
ru.FetchBody=Скачиваем недостающие компоненты с сайта Microsoft.
en.InstallTitle=Installing components
ru.InstallTitle=Установка компонентов
en.InstallBody=Windows may ask you to approve the Microsoft installer.
ru.InstallBody=Windows может запросить разрешение на установку компонентов Microsoft.
en.Verify=Checking the Microsoft digital signature…
ru.Verify=Проверяем цифровую подпись Microsoft…
en.SignatureError=The Microsoft signature could not be verified. The file was not run. Use the manual download link instead.
ru.SignatureError=Не удалось подтвердить подпись Microsoft. Файл не запускался. Воспользуйтесь ссылкой для ручной установки.
en.NotDetected=The component is still missing. Complete its installation, then check again.
ru.NotDetected=Компонент пока не обнаружен. Завершите его установку и повторите проверку.
en.InstallFailed=The Microsoft installer returned code %1. Retry or use the manual link.
ru.InstallFailed=Код завершения установщика Microsoft — %1. Повторите попытку или воспользуйтесь ссылкой на сайт.
en.Restart=Microsoft requires a restart. Restart Windows and run this setup again.
ru.Restart=Для завершения установки компонентов Microsoft перезагрузите Windows и запустите мастер ещё раз.
en.NoSilent=Microsoft components are missing. Run Setup interactively to install them.
ru.NoSilent=Отсутствуют компоненты Microsoft. Запустите мастер в обычном режиме для их установки.
en.OpenError=Unable to open the link.
ru.OpenError=Не удалось открыть ссылку.
en.ShortcutTitle=Desktop shortcut
ru.ShortcutTitle=Ярлык на рабочем столе
en.WithShortcut=Create a shortcut
ru.WithShortcut=Создать ярлык
en.NoShortcut=Skip shortcut creation
ru.NoShortcut=Не создавать
en.DesktopIcon=Create a desktop shortcut
ru.DesktopIcon=Создать ярлык на рабочем столе
en.Launch=Launch Frame Commander
ru.Launch=Запустить Frame Commander
en.Support=Support development
ru.Support=Поддержать разработку
en.SupportText=If you like Frame Commander, you can support the project.
ru.SupportText=Вы можете поддержать развитие Frame Commander.
en.Copy=Copy
ru.Copy=Копировать
en.Copied=Copied
ru.Copied=Скопировано

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; AfterInstall: TrackResource

[Icons]
Name: "{app}\{cm:RemoveLink}"; Filename: "{uninstallexe}"; Parameters: "{#RemovalArgs}"; WorkingDir: "{app}"
Name: "{userprograms}\Frame Commander"; Filename: "{app}\{#ProgramFile}"; WorkingDir: "{app}"
Name: "{userdesktop}\Frame Commander"; Filename: "{app}\{#ProgramFile}"; WorkingDir: "{app}"; Check: WantDesktop

[Code]
#include "Components.iss"
#include "Wizard.iss"
#include "Dialogs.iss"
