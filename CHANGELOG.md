# Изменения

## 0.6.11

### Что нового

- Исправили отставание звука в новых записях компаньона. Рекордер учитывает разницу во времени запуска аудио и видео и задержку аппаратного кодировщика. Сохранённые ролики не меняются.
- Панель можно закрепить на любом запястье, перед глазами или в комнате. Откройте **Настройки → Положение панели**, переместите её курком и нажмите **Сохранить**. Для каждого положения отдельно запоминаются угол, ширина и смещение.
- Компаньон можно удалить из настроек Commander на ПК. Записи, настройки и установленные модули останутся на гарнитуре.
- В настройках Commander появились вкладки **Общие** и **Боковое меню**. Оба списка прокручиваются до последнего пункта, кнопки подтверждения и отмены всегда видны.

После обновления Commander подключите гарнитуру. Программа автоматически обновит установленный через неё компаньон, когда закончатся запись, передача файлов и установка модулей.

### What's new

- Fixed audio lag in new companion recordings. The recorder now accounts for the different start times of audio and video and for hardware encoder latency. Existing videos are unchanged.
- Pin the panel to either wrist, your headset or a spot in the room. Open **Settings → Panel position**, hold the trigger to move the panel and select **Save**. Each anchor remembers its own angle, width and offset.
- You can uninstall the companion from Commander settings on your PC. Your recordings, preferences and installed modules stay on the headset.
- Commander settings now have **General** and **Sidebar** tabs. Both lists scroll to the last item, and Apply and Cancel stay visible.

Connect your headset after updating Commander. If you installed the companion through Commander, it updates automatically once recordings, file transfers and module installations finish.

## 0.6.10

### Что нового

- Исправили завышенные показания FPS на правом запястье для игр, запущенных на ПК с Windows и на самой гарнитуре Steam Frame. Панель считает кадры, которые игра передаёт в SteamVR, за фактически прошедшее время.
- При смене игры или сбросе счётчика панель скрывает прежнее значение до нового замера. На гарнитуре расчёт работает при всех интервалах обновления — 1, 2 и 5 секунд.
- После обновления Commander подключите гарнитуру. Установленный через Commander компаньон обновится автоматически, когда завершатся запись, передача файлов и установка модулей.

### What's new

- Fixed inflated FPS readings on the right wrist for games running on a Windows PC or directly on Steam Frame. The panel now counts frames the game submits to SteamVR over the elapsed time.
- When you switch games or the frame counter resets, the panel hides the previous reading until the next measurement. All three headset refresh intervals work — 1, 2 and 5 seconds.
- Connect your headset after updating Commander. If you installed the companion through Commander, it updates automatically once recordings, file transfers and module installations finish.

## 0.6.9

### Что нового

- База модулей теперь обновляется отдельно от Commander и компаньона. При запуске Commander проверяет обновления на GitHub, сверяет цифровую подпись базы и синхронизирует её с подключённой гарнитурой. Если нет сети, доступна последняя проверенная база.
- В разделе **Модули** нажмите на дату базы, чтобы посмотреть изменения и статус синхронизации. Дата выпуска указана по UTC. У второго выпуска за день рядом с датой появится **(2)**.
- Можно вернуть предыдущую базу. После отката автоматическое обновление базы приостанавливается, пока вы не нажмёте **Возобновить обновления**. Установленные модули остаются без изменений.
- В [каталоге](https://alferiko.github.io/FrameCommander/ru/modules/) теперь **182 проекта**, из них **98** можно установить в два клика на ПК или прямо в VR. Добавили 11 проектов и обновили данные 10 пакетов. Автоустановка доступна для Fratio, Frame Comfort, 3T и Framecast Go.

### What's new

- The module catalog now updates independently of Commander and its companion. At startup, Commander checks GitHub, verifies the catalog’s digital signature and syncs it to the connected headset. The last verified catalog stays available offline.
- In **Modules**, click the catalog date to see what changed and check the sync status. Catalog dates use UTC. A second release on the same day gets **(2)**.
- Restore the previous catalog to pause automatic catalog updates until you select **Resume updates**. Installed modules stay unchanged.
- The [catalog](https://alferiko.github.io/FrameCommander/modules/) now lists **182 projects**. Install **98** in two clicks on your PC or directly in VR. We added 11 projects and updated 10 package entries. Fratio, Frame Comfort, 3T and Framecast Go now support automatic installation.

## 0.6.8

### Что нового

- Установите компаньон при подключении гарнитуры или позже в настройках Commander. В шлеме откройте **Steam → Frame Commander**. Панель поддерживает русский, английский и немецкий языки.
- При подключении гарнитуры Commander автоматически обновляет установленный компаньон. Запись, передача файлов и установка модулей продолжаются без прерываний.
- На правом запястье видны нагрузка, температуры и FPS игры. Включите «Запись на запястье», чтобы записывать видео и управлять микрофоном. По умолчанию ролики сохраняются в MP4.
- В гарнитуре доступны 94 модуля с автоустановкой из 171 проекта. Ищите их по названию, автору или описанию, выбирайте категорию и удаляйте установленные модули.
- Commander для Windows передаёт показатели ПК и позволяет копировать файлы в обе стороны из шлема. Помощник входит в комплект. Для установки панели из Linux, записи и работы с модулями Windows не нужна.
- В каталоге на ПК значки показывают, какие инструменты ИИ использовали разработчики. Фильтр учитывает сведения из README и подписи авторов и соавторов коммитов.
- У приложения и компаньона новая иконка. В окне обновления теперь видно, что изменилось в выпуске.

### What's new

- Install the companion when you connect your headset or later in Commander settings. Open **Steam → Frame Commander** in VR. The dashboard supports English, Russian and German.
- Commander updates the installed companion automatically when you connect your headset. It waits for recordings, file transfers and module installations to finish.
- Check load, temperatures and game FPS on your right wrist. Enable **Wrist recording** to start a capture and control the microphone. Videos are saved as MP4 by default.
- Find 94 automatically installable modules from the 171-project catalog in VR. Search by name, author or description, browse categories and remove installed modules.
- Commander for Windows now includes the helper for PC metrics and two-way file transfers from VR. You can also install the dashboard from Linux and use headset metrics, recording and modules without a PC.
- Hover over AI icons in the desktop catalog to see which tools a project used. The filter now covers README disclosures and commit author and co-author credits.
- Commander and its companion share a new icon. The update dialog now shows the release notes.

## 0.6.7

- Добавлен [FrameORec](https://github.com/alferiko/FrameORec) 0.3.5 для записи игр на Steam Frame в H.264 или HEVC. Установите модуль из Commander, перезапустите SteamVR и откройте **Steam → FrameORec**. Начать запись и включить микрофон можно с запястья.
- В [каталоге](https://alferiko.github.io/FrameCommander/ru/modules/) 171 проект, 94 доступны для установки в два клика. Фильтр [«В разработке использован ИИ»](https://alferiko.github.io/FrameCommander/ru/modules/?ai=used) показывает 51 проект с подтверждением авторов. Метка на карточке ведёт к README проекта. «Не указано» означает, что подтверждения в каталоге нет.
- Перед обновлением или удалением поддерживаемых модулей Commander предлагает закрыть приложение или остановить его службы. У Full Keyboard это работает и при установке. Действие можно отменить.
- Добавлены напряжения ячеек батареи и их разница, показатели питания USB-C, охлаждения, освещённости, оптики и Wi-Fi. Доступные показатели можно закрепить на главном экране.
- Оценка износа батареи находится в **Об устройстве → Оборудование**. В **Хранилище** видны диапазоны остаточного ресурса UFS и состояние резервных блоков.
- Уточнены показания температур, данные дисплеев, определение контроллеров, камеры Arcturus и частоты адаптера Valve. Заводские коды матриц больше не выдаются за дату выпуска.

## 0.6.6

- Каталог расширен со 150 до 170 проектов. В два клика можно установить 93 модуля, включая SleepFrame, Aururaam и PlusMenu Settings. Обновлены инструкции и пакеты для 14 ранее добавленных модулей.
- VideoFrameVR 1.0.1 устанавливается без мастера в гарнитуре. Commander добавляет плеер в библиотеку Steam. Кнопка «Добавить в Steam» восстанавливает ярлык без повторной загрузки. Дальнейшие обновления проверяет сам плеер.
- В разделе «О гарнитуре» можно свернуть отдельные блоки. Появились ревизия платы и сравнение левой и правой матриц. Если SteamOS предоставляет заводские данные, видны производитель, параметры калибровки и сведения о выпуске.
- Исправлен сбой при проверке установленных модулей через SSH в большом каталоге. Улучшено распознавание установок сторонними средствами.

## 0.6.5

- Тахометр учитывает коэффициент оборотов из профиля вентилятора Valve в SteamOS.
- В показателях гарнитуры объединены дублирующиеся каналы температуры и батареи. Закреплённые датчики сохраняются. Если основной источник недоступен, Commander использует доступный дублирующий канал.
- Скрыты неиспользуемые линии питания и лимит тока USB, который отображался как измеренный ток.
- При внешнем питании небольшие колебания тока батареи в пределах ±20 мА больше не вызывают предупреждение «Слабое питание».
- На графиках значения меньше 1 А и 1 Вт по модулю автоматически отображаются в мА и мВт.

## 0.6.4

- В разделе **Показатели гарнитуры → IIO** доступны температуры дисплеев, платы, батареи и контроллеров питания. Набор датчиков зависит от гарнитуры и версии SteamOS.
- Любой из этих датчиков можно закрепить на главном экране. Карточка с сомнительным показанием скрывается и возвращается при восстановлении нормальных показаний. Выбор сохраняется.
- Обновлены иллюстрация в окне «О программе» и инструкция по установке игр из библиотеки Meta Quest.

## 0.6.3

- Для игр с профилем FramePort Commander настраивает прямой запуск в SteamOS, проверяет ярлык в Steam и подключает каталог сохранений игры к Lepton. Исправлена ошибка, при которой игра могла сообщать о нехватке места, хотя на гарнитуре оставалось свободное пространство.
- В разделе Meta на карточке установленной игры появилась кнопка **Исправить запуск**. Закройте игру и нажмите её один раз после обновления Commander, чтобы установить новый сценарий без повторной загрузки игры.
- Моды и переводы можно копировать в `obb` в папке игры. При следующем запуске Commander связывает заменённые и новые файлы, включая вложенные папки, с `lepton-app/obb`. Для этого достаточно запустить игру из Steam.
- Обновлены баннер в окне «О программе» и область клика по персонажу.

## 0.6.2

- В «Справке» и журнале событий появилась команда «Сообщить об ошибке». Перед сохранением ZIP можно проверить полное содержимое обезличенного отчёта. Команда открывает папку архива и форму GitHub для ручного прикрепления файла.
- Улучшены проверка обновлений из GitHub Releases, определение установленной и переносимой версий Windows, отмена загрузки и откат при ошибке запуска.

## 0.6.1

Первый выпуск в самостоятельном репозитории Frame Commander.

- Windows x64 с мастером установки на русском и английском языках, компактный ZIP и переносимая версия с .NET. Предварительная сборка для Linux x86-64.
- Управление Steam Frame по SSH и SFTP, файловый менеджер, интерактивный терминал, мониторинг, библиотека игр, модули сообщества, резервные копии и трансляции.
- Проверка обновлений в меню «Справка». Подбор пакета из GitHub Releases по платформе и типу установки. Контроль размера и SHA-256 перед обновлением.
- Дополнительная проверка файлов Meta. Предупреждение при проверке только по размеру.

Перед установкой ознакомьтесь с [требованиями для Windows](setup/README.md) или [зависимостями Linux](linux/README.md).
