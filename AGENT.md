# AGENT.md — Справочник по проекту SRT Editor

Этот файл содержит архитектурную карту, ключевые инварианты, правила дизайн-системы и точные команды сборки/тестирования **SRT Editor**, чтобы агент мог мгновенно ориентироваться в кодовой базе без повторного полного анализа.

---

## 1. Обзор и стек

- **Назначение:** Настольный редактор субтитров `.srt` для Windows с синхронным аудиоплеером (звуковая волна, Ogg Vorbis/Opus, WASAPI), историей версий, посимвольным inline-diff, офлайн-распознаванием речи (Whisper.net) и вкладкой подготовки текста озвучки.
- **Платформа:** C# / WPF, `.NET 10` (`net10.0-windows`), `Nullable=enable`, `ImplicitUsings=enable`.
- **Зависимости ([SrtEditor.csproj](SrtEditor.csproj)):**
  - `NAudio.Wasapi` (3.3.0), `NAudio.Vorbis` (3.0.0), `Concentus.Oggfile` (1.0.7)
  - `Whisper.net` (1.9.1), `Whisper.net.Runtime` (1.9.1)
- **Автоверсионирование ([Build/SrtBuildVersion.targets](Build/SrtBuildVersion.targets)):** при каждой реальной сборке (`NoBuild != true`) резервирует инкрементный patch-номер в `.srt-build/1.1.txt` (серия `SrtReleaseSeries = 1.1`). При `publish` создаёт как `bin\windows-x64\SrtEditor.exe`, так и архив `SrtEditor-1.1.XX.exe`.

---

## 2. Карта файлов проекта

### Редактор, данные и версионирование
- `Cue.cs` — модель `Cue` и `SubtitleTime` (парсинг/форматирование секунд и `HH:MM:SS,MS`).
- `CueTiming.cs` — валидация интервалов/пересечений и `FillEnds`.
- `SrtFile.cs` — парсинг и сериализация SRT, кодировки (UTF-8 ± BOM, UTF-16, fallback Windows-1251), защита от внешних изменений по SHA-256 (`EnsureUnchanged`, `Commit` с `Mutex` и `File.Replace`).
- `EditorViewModel.cs` — состояние документа, `CueRow`, отложенное обновление (`EditRefreshRequested`, 80 мс), стек отмены `Undo` (ограничен `MaxUndoSteps = 200`), команды `FillEnds`, `CopyPreviousEnd`, `MarkSelectedStart`, `ApplyVoiceoverCues`, `RestorePreviewCue`.
- `CueComparison.cs`, `InlineDiff.cs`, `InlinePreview.cs` — сопоставление блоков по `Guid` и нормализованным ключам, посимвольный diff и раскраска `RichTextBox`.
- `VersionStore.cs` — локальные JSON-снимки в `cache\versions`, быстрое чтение заголовка `TryReadHeader`, устойчивый `Clear()`.
- `AppPaths.cs` — единая точка путей хранения: `%LocalAppData%\SRT Editor` (`settings.json`, `versions\`, `models\`, `themes\`, `updates\`, `crash.log`), `%TEMP%\SrtEditor\audio`; разовая миграция старой папки `cache` рядом с EXE (`MigrateLegacyCacheIfNeeded`, без перезаписи существующих файлов), подсчёт объёма (`ReadSummary`) и раздельная очистка (`ClearDownloadedModels`, `ClearCrashLog`, `ClearTempAudio`, `ClearUpdateCache`). Тесты подменяют каталог через `SetDataDirectoryForTests` (в `tests/Program.cs`), чтобы не трогать реальный AppData.
- `AppUpdater.cs` — автопроверка последнего релиза GitHub Releases (`ExampleName404/SRT-Editor`, условный GET через `If-None-Match` / ETag на старте без лишнего расхода rate-limit), прямое скачивание портативного `SrtEditor.exe` без архива с прогрессом и проверкой заголовка PE (`MZ`) / размера / SHA-256 (`digest` или `.sha256` / `SHA256SUMS.txt`), скрытый PowerShell-скрипт замены и перезапуска (`LaunchApplyScript` с ожиданием PID и откатом `.old`) и очистка остатков на следующем старте (`CleanupAfterUpdate` в `App.xaml.cs`).
- `EditorPreferences.cs` — атомарная запись настроек в `AppPaths.SettingsPath` (`splitTimeInput`, `magneticSnap`, модель и каталог Whisper, тема оформления `theme`, прозрачность Liquid Glass `glassTransparency`, настройки и кэш автообновления `checkUpdatesOnStartup` / `skippedUpdateVersion` / `updateEtag` / `updateReleaseCache`, громкость `audioVolume`, геометрия окон `windows`, раскладка сплиттеров `layout`, последние файлы и каталоги диалогов), `ResolveInitialDirectory` и `Reset()` для сброса.

### Аудио и волновая форма
- `AudioPlayback.cs` — WASAPI-воспроизведение, таймаут загрузки, синхронный вывод субтитров с учётом смещения `SubtitleOffsetMilliseconds` (`audioMs = srtMs + offsetMs`), отказоустойчивое `StopOutput`/`ReleaseOutput`.
- `SubtitlePlaybackTrack.cs` — быстрый бинарный поиск активных реплик по позиции аудио.
- `OggAudio.cs`, `OggPcmBuffer.cs` — потоковое фоновое декодирование Ogg Vorbis/Opus во временный PCM-файл с толерантностью к хвосту VBR Vorbis (`<= 1s`).
- `AudioWaveform.cs`, `WaveformView.cs`, `WaveformViewport.cs` — расчёт пиков, zoom/pan, рендеринг волны и кешированные маркеры блоков (`WaveformCueMarker`: 6-цветная палитра, верхняя полоса со штриховкой интервалов `DrawingBrush`, направленные язычки `|N ▶` и `◀|`, хит-тест, индикатор магнитной привязки `SetSnapGuideMs` и live-перетаскивание границ).
- `AudioPanel.xaml`, `AudioPanel.xaml.cs` — панель плеера, перемотка, кнопка магнитной привязки границ `MagneticSnapButton` (состояние с порогом подхода 9 px, прорыва 14 px и повторного взвода 12 px), поле **«Поправка (с)»** (`OffsetInput`, `TryParseOffsetMilliseconds`) под кнопками слева для знакового сдвига проекции субтитров на волну и плеер без изменения таймингов SRT, точный захват живой позиции с обратным вычетом поправки (`CaptureSubtitlePositionMilliseconds`), интерактивное перетаскивание язычков начала/конца (`TryBeginMarkerDragAt` / `MoveMarkerDragTo` / `CompleteMarkerDrag` с курсором `SizeWE` и отменой по `Esc`), точный ввод позиции (`PositionInput`).

### Whisper и текст озвучки
- `WhisperModel.cs` — каталог моделей (`tiny`, `base`, `small`), `HttpClient` на `SocketsHttpHandler`, загрузка и проверка SHA-256.
- `TranscriptionAudio.cs` — приведение к mono 16 kHz с чанками по 5 минут и перекрытием 2 с.
- `TranscriptionService.cs` — запуск `Whisper.net` с пословными метками `WithTokenTimestamps()` (`ExtractWords`, перевод сантисекунд в мс, слияние BPE-токенов, обрезка начальной тишины по PCM `DetectLeadingSilenceMs` с пересчётом токенов, гарантия ненулевой длительности слов `EnsurePositiveWordDurations`, плюс поиск `whisper.dll` при single-file), `BelongsToChunk` (для `IsLastChunk` не отбрасываются сегменты с перелётом `End > Duration`).
- `TranscriptionDraft.cs` — сборка черновика реплик (`CreateWithWords` возвращает `Cue[]` и `RecognizedWord[]`, гарантирует положительную длительность слов через `EnsurePositiveWordDurations`), дедупликация перекрытий, перенос строк ≤ 42 графем.
- `VoiceoverDocument.cs`, `VoiceoverText.cs`, `VoiceoverAutoSplit.cs`, `VoiceoverCueBuilder.cs` — редактирование текста (при открытии `.txt` в `VoiceoverDocument.Open` сохранённые якоря Whisper не сбрасываются до явного `Reset()`), отметки `---`, авторазметка по пунктуации и реальным паузам Whisper (включая паузы внутри длинных сегментов), нечёткое выравнивание отредактированных границ (`ё/е`, Левенштейн, склейка/разбиение пробелом, устойчивый перенос таймингов при замене первого или последнего слова блока `TryMatchEditedEdges` и lookahead при вставках) с переносом реальных пословных таймингов в блоки.
- `VoiceoverTextPanel.xaml(.cs)`, `MainWindow.Voiceover.cs` — вкладка «Текст озвучки», кнопка `BoundaryButton` («Поставить границу» / «Убрать границу») и `Ctrl+M` для вставки/снятия `---` на новой строке.

### UI и тема Liquid Glass
- `App.xaml`, `App.xaml.cs` — входная точка, глобальный `DispatcherUnhandledException` с записью в `cache\crash.log`. **Не подключает системную тему Windows!**
- `LiquidGlassWindow.cs` — управление DWM-оформлением и фоном окон под активную тему (`ApplyTheme`): Win11 Acrylic backdrop для `liquid-glass` или чёткий матовый фон и dark/light titlebar для остальных тем, скругление углов и fallback для Win10 (плюс подключение `ShiftToolTip.Attach(window)`).
- `AppTheme.cs`, `Themes/Theme.*.xaml` — модульная система тем (`liquid-glass`, `graphite-dark`, `paper-light`, `warm-slate` / Warm Coffee, `high-contrast`, встроенный слот `custom` / `custom.json` и внешние `*.json` в `%LocalAppData%\SRT Editor\themes\`): единый контракт замороженных токенов палитр, настройка прозрачности стекла для `Liquid Glass` (`SetGlassTransparency`), живое переключение словаря ресурсов в `App.Resources.MergedDictionaries`, предпросмотр без записи на диск (`PreviewCustomData`), производные кисти и обновление DWM, `InlinePreview` и `WaveformView`.
- `ColorPickerWindow.xaml(.cs)` — встроенный визуальный диалог выбора цвета (2D-квадрат SV, шкалы Hue/Alpha с шахматной подложкой, быстрые оттенки, ввод HEX и живой откат при отмене).
- `WindowPlacement.cs` — сохранение и восстановление размеров, положения и максимизации всех окон (`main`, `settings`, `versions`, `transcription`) с проверкой видимости в рабочих областях текущих мониторов (`ClampToWorkAreas`, `GetMonitorWorkAreas`).
- `ShiftToolTip.cs` — глобальное ограничение всплывающих подсказок (`ToolTipService.ToolTipOpeningEvent` для `UIElement` и `ContentElement`): подсказки отображаются только при зажатом одном `Shift` без нажатых кнопок мыши, поддерживают показ по удержанию `Shift` над уже наведённым элементом и мгновенно закрываются при клике, колесе мыши (`Shift+колесо`) или отпускании `Shift`.
- `EditorTheme.xaml` — общие шаблоны и стили всех контролов без привязки к системной теме Windows, использующие `{DynamicResource ...}` для переключения палитр на лету.
- `MainWindow.xaml(.cs)`, `TimecodeInput.xaml(.cs)`, `EditorSettingsWindow.xaml(.cs)`, `FlyingLogoWindow.cs`, `VersionHistoryWindow.xaml(.cs)`, `TranscriptionWindow.xaml(.cs)` — окна и контролы (`FlyingLogoWindow` — нативное Win32 `WS_EX_LAYERED` / `WS_EX_NOACTIVATE` оверлей-окно на отдельном фоновом потоке с собственным софтверным композитором в `UpdateLayeredWindow` и синхронизацией кадров через `DwmFlush` на полной частоте монитора без конкуренции с потоком отрисовки WPF `MilCore`).
- `Assets/SrtEditor.ico` — иконка приложения с крупными текстурированными буквами **SRT** с глитч-эффектом на прозрачном фоне (7 размеров 16–256 px, используется в `.csproj` и во всех окнах).

---

## 3. Критичные инварианты и правила разработки

1. **Никаких зависимостей от темы Windows (`PresentationFramework.Fluent`)**:
   - Все стили (`Button`, `ComboBox`, `TextBox`, `RichTextBox`, `CheckBox`, `TabControl`, `TabItem`, `ScrollBar`, `ToolTip`, `ContextMenu`, `MenuItem`, `Separator`, `ListBox`, `ProgressBar`, `Slider`) полностью определены в `EditorTheme.xaml`.
   - `ComboBox` обязан иметь явную визуальную кнопку-бейджик справа, чтобы отличаться от текстового поля.
2. **Производительность, чёткость ClearType и анимации**:
   - `DropShadowEffect` разрешено вешать **только** на пустые фоновые sibling-элементы `Border` (`IsHitTestVisible="False"`), никогда на контейнеры с текстом, списками или `WaveformView`.
   - В `Popup` и `ContextMenu` вокруг `Border` с тенью обязателен внешний `Margin`, иначе Win32 layered window обрежет тень.
   - Все статические ресурсы (`Brush`, `DropShadowEffect`, `EasingFunction`) в `EditorTheme.xaml` должны иметь `po:Freeze="True"`.
   - **GPU-анимации:** запрещено анимировать замороженные кисти напрямую. Используются только `DoubleAnimation` по `Opacity` на оверлейных слоях и `RenderTransform` (`ScaleTransform`, `TranslateTransform`) с `LiquidEase` / `LiquidSpring`. Программные переходы (окна, вкладки, панель аудио, смена субтитра) идут через `LiquidGlassWindow.AnimateReveal(...)`, которая уважает `SystemParameters.ClientAreaAnimation`. Фоновые атмосферные пятна в `MainWindow.xaml` ограничены `Timeline.DesiredFrameRate="24"`.
3. **Защита от гонок и целостность тестов**:
   - Любая команда над строками (`PrepareToSave`, `FillEnds`, `CopyPreviousEnd`) должна вызывать `FlushPendingEdits()`.
   - У `AudioPanel.PositionInput` и `AudioPanel.OffsetInput` нельзя задавать локальный `BorderBrush` в XAML — тесты очистки ошибок проверяют `DependencyProperty.UnsetValue`.
   - В `SrtFile.Commit` исходный `original` закрывается сразу после `File.Replace`, до `DeleteTemporary(recovery)`.
   - В `TimecodeInput` пробел блокируется в `PreviewKeyDown` для раздельных полей `HH/MM/SS/MS`.
4. **Изоляция `Cursor="Hand"` от логического дерева WPF**:
   - Запрещено задавать `Cursor="Hand"` в `<Style TargetType="TabItem">` или `<Style TargetType="ComboBox">` на корневом элементе: событие `Mouse.QueryCursorEvent` всплывает от содержимого к логическому родителю, из-за чего весь интерфейс начинает показывать курсор руки.
   - `Cursor="Hand"` разрешён только на интерактивной части шаблона (`HeaderRoot` у невыбранного `TabItem` и `ToggleButton` у `ComboBox`). Проверяется тестом `AudioUiTests.NonInteractiveTabContentUsesDefaultCursor`.
5. **Ограничение `Whisper.net 1.9.1` DTW:**
   - Не включать `WhisperFactoryOptions.UseDtwTimeStamps = true` в `TranscriptionService`: с `ggml-base.bin` DTW обрывает распознавание после ~25 секунд (возвращая только первые 4 сегмента на 68-секундной записи). Для точного старта речи используется RMS-анализ PCM в `DetectLeadingSilenceMs`.
6. **Обязательная пересборка portable-версии (`bin\windows-x64\SrtEditor.exe`):**
   - После любых изменений кода и успешной сборки/прогона тестов **всегда** выполнять публикацию автономного `bin\windows-x64\SrtEditor.exe` (команда `dotnet publish` из раздела 4), чтобы portable-версия всегда содержала все последние правки.
   - Перед публикацией аккуратно закрывать запущенный процесс из `bin\windows-x64\SrtEditor.exe` (если он активен), чтобы избежать блокировки файла.

---

## 4. Окружение, сборка, тесты и публикация

На текущей машине глобальный `dotnet` — 9.0, а проект требует `.NET 10 SDK`, который расположен локально:

```powershell
$env:DOTNET_ROOT = "$env:LOCALAPPDATA\Microsoft\dotnet-sdk-10"
$env:NUGET_PACKAGES = "$env:LOCALAPPDATA\Temp\srt-editor-cli\packages"
```

- **Чистая сборка с проверкой предупреждений:**
  ```powershell
  & "$env:DOTNET_ROOT\dotnet.exe" build .\tests\SrtEditor.Tests.csproj -c Release --no-restore -p:TreatWarningsAsErrors=true --no-incremental
  ```
- **Запуск всех 14 наборов тестов (`tests/Program.cs`):**
  ```powershell
  & "$env:DOTNET_ROOT\dotnet.exe" run --project .\tests\SrtEditor.Tests.csproj -c Release --no-build
  ```
- **Публикация автономного Windows x64 EXE:**
  ```powershell
  & "$env:DOTNET_ROOT\dotnet.exe" publish .\SrtEditor.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o .\bin\windows-x64
  ```
  (Увеличивает счётчик `.srt-build\1.1.txt` и обновляет `bin\windows-x64\SrtEditor.exe` + `SrtEditor-1.1.XX.exe`.)

---

## 5. Журнал ключевых доработок

- **v1.0.26:** Исправлена фильтрация последнего чанка Whisper (`BelongsToChunk`), блокировка пробела в раздельном `TimecodeInput`, гонка 80 мс таймера в `FillEnds`/`CopyPreviousEnd`, обрезка множественных пустых строк в `SrtFile.Parse`, нормализация ключей в `CueComparison.ReuseIds`, перехват ошибок в `ModelAction_Click`, закрытие `original` до удаления recovery-копии, очистка `.tmp` и продолжение `VersionStore.Clear` при блокировке файла.
- **v1.0.32–1.0.36:** Редизайн интерфейса в стиле **Apple Liquid Glass** (smoked obsidian + DWM Acrylic backdrop + SF Pro / Segoe UI Variable + капсульные кнопки + сегментированные вкладки) и новая векторная иконка Material Design 3 (`Assets/SrtEditor.ico`).
- **v1.0.39:** Полное отключение `PresentationFramework.Fluent` (100% собственные стили всех контролов включая `ScrollBar`, `ToolTip`, `ContextMenu`, `MenuItem`, `ListBox`, `ComboBox` с явной кнопкой выпадающего списка и необрезанной тенью `Popup`), изоляция `DropShadowEffect` от текста/волны, защита `AudioPlayback` и `OggPcmBuffer` от сбоев устройств/хвостов VBR, лимит `Undo = 200`, `SocketsHttpHandler` для Whisper и глобальный `crash.log`.
- **v1.0.41:** Добавлены 60fps GPU-анимации Liquid Glass: пружинный отклик нажатия кнопок, плавный iOS-слайд и сжатие у `CheckBox`, переключение `TabItem`, выезд и подсветка бейджа `ComboBox`, увеличение бегунка `AudioSlider`, плавное появление `ToolTip`/`ContextMenu`/`MenuItem`/`ScrollBar`, мягкий 24fps дрейф фонового свечения и `LiquidGlassWindow.AnimateReveal` для окон, вкладок, аудиопанели и смены субтитров в плеере.
- **v1.0.60:** Исправлены визуальные регрессии, наследование `Cursor="Hand"`, добавлена быстрая разметка начала по `M`/`Ctrl+M`, кнопка границы `---` в «Тексте озвучки», 6-цветные маркеры и упругий непересекающийся сдвиг язычков на `WaveformView`, иконка `Assets/SrtEditor.ico` **SRT**, панель `OpenSrtEmptyPanel`, пословные метки Whisper (`WithTokenTimestamps()`) и нечёткое выравнивание в `VoiceoverCueBuilder`.
- **v1.0.63:** Исправлена потеря/обнуление начальных таймингов при авторазметке и переносе текста озвучки: добавлена обрезка начальной тишины по PCM-энергии в `TranscriptionService.DetectLeadingSilenceMs` с пересчётом токенных меток, распределение нулевых по длительности кластеров слов `EnsurePositiveWordDurations`, устойчивое выравнивание при замене первого или последнего слова блока в `VoiceoverCueBuilder.TryMatchEditedEdges` и сохранение якорей распознавания при открытии `.txt` в `VoiceoverDocument.Open`.
- **v1.0.66:** Добавлена кнопка переключения магнитного режима `MagneticSnapButton` (`ToggleButton` в стиле `GlassIconToggleButton`) на панели управления аудио с сохранением состояния в `EditorPreferences`: при включённом магните перетаскиваемая граница при первом касании прилипает к соседней с подсветкой направляющей линии (`WaveformView.SetSnapGuideMs`), а при дальнейшем протаскивании через порог прорыва переходит к упругому сдвигу соседнего блока.
- **v1.0.73:** Уплотнена вёрстка интерфейса для увеличения полезной рабочей площади при сохранении стиля Liquid Glass: сжаты внешние поля, шапка с именем файла выведена в одну строку, заголовок/счётчик и кнопки панели субтитров объединены в компактную верхнюю полосу, метки `Начало`/`Конец` в `TimecodeInput` перенесены в одну линию с полями (проверено в едином и раздельном режимах без обрезки цифр), уменьшена высота карточек субтитров, компактно перекомпонованы правый предпросмотр, вкладка озвучки и панель аудио (`EditorTheme.xaml`, `TimecodeInput.xaml`, `MainWindow.xaml`, `VoiceoverTextPanel.xaml`, `AudioPanel.xaml`).
- **v1.0.76:** В [AudioPanel.xaml](AudioPanel.xaml) кнопки работы с файлом («Открыть аудио…», «Распознать речь…», «Закрыть аудио») вынесены вертикальной колонкой (`Width="132"`) слева от таймлайна, убрана лишняя верхняя строка над ним, имя файла перенесено на строку управления воспроизведением.
- **v1.0.80:** Добавлен drag-and-drop аудиофайлов прямо на [AudioPanel](AudioPanel.xaml.cs) (`SupportedAudioExtensions`, `FindDroppedAudioPath`, `AudioFileDropped`), добавлены вертикальные разделители ширины `VerticalGlassSplitter` ([EditorTheme.xaml](EditorTheme.xaml)) между списком субтитров и предпросмотром SRT (`SubtitlesSplitter` в [MainWindow.xaml](MainWindow.xaml)) и между волной и текстом субтитров при воспроизведении (`AudioColumnsSplitter` в [AudioPanel.xaml](AudioPanel.xaml)), а также исправлено исчезновение плотных и стыкующихся язычков на `WaveformView` (сортировка для прохода раскладки, интервальная проверка перекрытий ≤ 0.5 px и пропорциональное сжатие ширины под соседний маркер).
- **v1.0.83:** Добавлен параметр **«Поправка (с)»** (`OffsetInput` / `ResetOffsetButton` в [AudioPanel.xaml](AudioPanel.xaml), `SetSubtitleOffset` в [AudioPlayback.cs](AudioPlayback.cs) и [AudioPanel.xaml.cs](AudioPanel.xaml.cs)): знаковое смещение (секунды или `±HH:MM:SS,MS`) сдвигает проекцию субтитров на волне и при воспроизведении (`audioMs = srtMs + offsetMs`), сохраняя тайминги в SRT от нуля и пересчитывая обратно перетаскивание язычков и отметку клавишей `M`.
- **v1.0.86:** Переработан показ всплывающих подсказок во всём приложении ([ShiftToolTip.cs](ShiftToolTip.cs), подключение в [App.xaml.cs](App.xaml.cs) и [LiquidGlassWindow.cs](LiquidGlassWindow.cs)): подсказки на элементах управления и фрагментах diff (`UIElement` и `ContentElement`) открываются только при удержании одного **`Shift`** без нажатых кнопок мыши, не всплывают при перетаскивании язычков, `Alt+Shift`/`Ctrl+Shift` или `Shift+колесо`, а также поддерживают показ при нажатии и удержании `Shift` над уже наведённым элементом.
- **v1.1.0:** Серия релиза поднята до `1.1` (`SrtReleaseSeries = 1.1` в [SrtEditor.csproj](SrtEditor.csproj), `User-Agent: SrtEditor/1.1` в [WhisperModel.cs](WhisperModel.cs)), папка сборок и счётчик `.srt-build` очищены от старых артефактов `1.0.*` для чистого релиза `1.1.0`.
- **v1.0.90:** Данные перенесены из `cache` рядом с EXE в `%LocalAppData%\SRT Editor` ([AppPaths.cs](AppPaths.cs)) с автоматической миграцией. В [EditorSettingsWindow.xaml](EditorSettingsWindow.xaml) добавлен раздел «Локальные файлы и кэш»: кнопка «Локальные файлы» (Проводник), «Открыть папку» моделей, сводка объёма и раздельные кнопки «Очистить историю», «Очистить модели», «Сбросить настройки», «Очистить всё».
- **v1.0.88:** Заменена иконка приложения везде (`Assets/SrtEditor.ico`, [bin/windows-x64/SrtEditor-icon.png](bin/windows-x64/SrtEditor-icon.png), ресурс EXE и все окна WPF) на новый логотип **SRT** с полностью прозрачным фоном и 7 вложенными размерами (16–256 px).
- **v1.1+:** Добавлено полное сохранение состояния сессии в `settings.json` ([EditorPreferences.cs](EditorPreferences.cs), [WindowPlacement.cs](WindowPlacement.cs)): размеры, позиция и развёрнутое состояние всех окон (с зажимом в рабочую область подключённых мониторов), состояние и высота аудиопанели, пропорции разделителей списков/волны, громкость плеера, автоматическое восстановление последних открытых `.srt`, `.txt` и аудиофайлов, а также запоминание последних каталогов для всех диалогов открытия/сохранения. Окно [EditorSettingsWindow.xaml](EditorSettingsWindow.xaml) разделено на четыре вкладки («Редактор», «Файлы и кэш» с расширенными раздельными карточками действий, «Интерфейс», «О программе» со сведениями о среде (человекочитаемый вывод Windows 11/10 по номеру сборки), авторством `@dever / ExampleName404`, быстрыми ссылками, горячими клавишами, диагностикой, блоком **«Обновления»** (кнопка «Проверить обновления», тумблер проверки при запуске и прямое самообновление `SrtEditor.exe` через `AppUpdater.cs` + баннер в `MainWindow`), секретными титрами-пасхалкой по клику на `@dever` (накладывающиеся частицы, эффект печатания, физическая раскрутка логотипа с неблокирующим вылетом на рабочий стол на нативном Win32-оверлее с полной частотой обновления через `UpdateLayeredWindow` + `DwmFlush` в `FlyingLogoWindow`) и `ThirdPartyNotices.txt`) и переведено на модульную систему тем ([AppTheme.cs](AppTheme.cs), `Themes/Theme.*.xaml` + `{DynamicResource}` в [EditorTheme.xaml](EditorTheme.xaml)) с живым переключением между 5 встроенными темами (**Liquid Glass** с регулируемой степенью прозрачности `glassTransparency`, **Graphite Dark**, **Paper Light**, **Warm Coffee**, **High Contrast**) и темой **«Настраиваемая (свои цвета)»** с встроенным визуальным редактором палитры ([ColorPickerWindow.xaml](ColorPickerWindow.xaml), 16 настраиваемых цветов, выбор базовой темы, переключатели тёмного режима и Acrylic, поддержка внешних `*.json` в `%LocalAppData%\SRT Editor\themes\`).
