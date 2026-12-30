# Сборка Frame Commander

Команды выполняются из корня репозитория. Все скрипты работают с локальной копией. Для первой сборки нужен доступ к NuGet. Компилятор установщика загружается с GitHub при первом запуске. Учётные данные Steam, Meta и доступ к гарнитуре не требуются.

## Windows x64

Установите 64-разрядный PowerShell 7 и .NET SDK 8 или совместимую более новую версию. Для сборки приложения и установщика достаточно этих инструментов и входящего в Windows .NET Framework 4. Для полного выпуска дополнительно установите Python 3.9 или новее для создания пакета Linux. При работе с клоном нужен Git.

| Результат | Команда |
| --- | --- |
| Приложение в `out/FrameCommander` | `pwsh -File ./build.ps1` |
| Компактный ZIP с версией | `pwsh -File ./build.ps1 -Versioned -Zip` |
| Переносимый ZIP с .NET | `pwsh -File ./build.ps1 -Versioned -Portable -Zip` |
| Мастер установки | `pwsh -File ./build-setup.ps1` |
| Все четыре пакета и контрольные суммы | `pwsh -File ./release.ps1` |

Скрипт `build.ps1` собирает Commander и помощник Windows из `CompanionPC/CompanionPC.csproj`. В папку `resources` попадают `CompanionPC.exe`, его сборка и конфигурация .NET, а также готовые библиотеки датчиков и OpenVR из `CompanionPC/native`. Помощник запускает сам Commander. Отдельная команда `dotnet publish FrameControlCenter.csproj` не создаёт полный комплект.

Оба проекта Commander встраивают готовый пакет для гарнитуры из `vendor/frame-companion.tgz`. Он содержит панель SteamVR для ARM64, встроенный каталог с автоустановкой и лицензии. При изменении состава модулей сверьте этот каталог с `catalog/community.json` перед выпуском.

Мастер использует Inno Setup 7. Скрипт проверяет SHA-256 дистрибутива и компилятора, а также подпись дистрибутива. Параметр `-Compiler 'D:\Tools\Inno Setup 7\ISCC.exe'` позволяет указать собственный доверенный компилятор. Подробности в [руководстве по установщику](setup/README.md). Пакет Setup не включает .NET и WebView2.

## Linux x86-64

Из Windows выполните `python linux/build.py`, из Linux — `python3 linux/build.py`. Получатся каталог `out/FrameCommander-linux-x64`, архив `tar.gz` и отдельная сумма SHA-256. Список зависимостей рабочего стола и инструкция по запуску приведены в [руководстве Linux](linux/README.md).

## Подготовка выпуска

1. Установите одинаковую трёхчастную версию в `FrameControlCenter.csproj` и `linux/FrameCommander.Linux.csproj`. Обновите [историю изменений](CHANGELOG.md). Проверьте происхождение материалов и права на распространение, включая музыку, изображения и модель.
2. Просмотрите `git diff --cached` и зафиксируйте изменения. Перед сборкой убедитесь, что `git status --short` пуст.
3. Выполните `pwsh -File ./release.ps1 -Tag v0.6.10`, заменив номер на текущий. Скрипт проверит версии в обоих проектах и контрольные суммы пакетов. Папка результата — `out/release/v0.6.10`. Одноимённые пакеты предыдущей сборки будут заменены. Параметр `-AllowDirty` разрешает локальную сборку с незакоммиченными изменениями.
4. Создайте локальный тег `git tag -a v0.6.10 -m "Frame Commander 0.6.10"`, если он ещё не существует. Локальная сборка и создание тега ничего не публикуют.
5. Публикация начинается только после отправки тега вида `vX.Y.Z` в GitHub при включённых Actions. [Сценарий релиза](.github/workflows/release.yml) проверяет совпадение версии с тегом, собирает зафиксированный исходный код и загружает пакеты в черновик. Отдельная задача проверяет SHA-256 загруженных файлов и привязку тега к коммиту перед публикацией. При сбое проверьте оставшийся черновик. Не меняйте уже опубликованные теги.

Для распакованного архива исходников без папки `.git` выполните `pwsh -File ./release.ps1 -SourceArchive`. Используйте свежую распаковку. Проверка состояния Git в этом режиме недоступна.

`SHA256SUMS.txt` содержит четыре хеша пакетов. Сравнить отдельный файл можно через `Get-FileHash -Algorithm SHA256` в PowerShell. В Linux используйте `sha256sum --check --ignore-missing SHA256SUMS.txt` из папки с архивом.

## Источник обновлений

По умолчанию используется `alferiko/FrameCommander` из `Directory.Build.props`. Для форка передайте `-Repository owner/repo` в PowerShell или `--repository owner/repo` в Linux. GitHub Actions передаёт имя текущего репозитория. Оно фиксируется при сборке. Приложение не запрашивает ключ GitHub. Оно использует [последний стабильный выпуск](https://docs.github.com/en/rest/releases/releases#get-the-latest-release), проверяет имя пакета, размер и поле `digest`. Если подходящего проверяемого пакета нет, доступна ссылка на выпуск. Сборки из исходников без структуры `resources` обновляются вручную.

## English

Use a clean checkout. Windows x64 packaging needs PowerShell 7 x64, the .NET SDK with support for .NET 8 and the Windows .NET Framework compiler. Run `pwsh -File ./build.ps1` for a folder, `pwsh -File ./build-setup.ps1` for the bilingual installer or `pwsh -File ./release.ps1` for all packages and checksums. The full release also needs Python 3.9+ for the Linux package. If you downloaded a source archive without Git metadata, use `pwsh -File ./release.ps1 -SourceArchive`. On Linux x86-64 run `python3 linux/build.py`. See the [Linux guide](linux/README.md) for runtime dependencies.

Use `build.ps1` to package the Windows helper with Commander. Publishing the main project alone omits the helper. The prebuilt Windows sensor and OpenVR libraries live in `CompanionPC/native`. Both desktop projects embed the ARM64 headset package from `vendor/frame-companion.tgz`.

Local builds never publish. A pushed `vX.Y.Z` tag triggers the GitHub release workflow. Both project versions must match the tag. Forks should pass `-Repository owner/repo` or `--repository owner/repo` to point local builds at their own release feed. Check the [third-party notices](THIRD_PARTY_NOTICES.md) before redistribution.
