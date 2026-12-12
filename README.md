# BlurCast

**Приватная трансляция рабочего стола в Discord с GPU-размытием.**

BlurCast захватывает выбранный монитор, обрабатывает кадры на GPU и отдаёт Discord
**чистую копию рабочего стола** через отдельное окно `BlurCast Stream Window`.
Это окно практически невидимо локально: за пределами экрана остаётся только узкий край
(2 DIP, 1–2 физических пикселя), поэтому вы не видите ни демонстрацию, ни FPS/статусы.
Зрители видят обычную демонстрацию без служебных оверлеев.

BlurCast запускается **скрыто в трее при входе в Windows**, не показывает интерфейс,
пока вы сами не откроете его из трея, и определяет начало/конец демонстрации Discord,
автоматически запуская и останавливая захват. Ручное управление F10 всегда доступно.

Виртуальная камера не используется. Всё обрабатывается локально и никуда не отправляется.

---

## Что уже работает

- Реальный захват экрана через **Windows Graphics Capture + Direct3D 11**; fallback на
  DXGI Desktop Duplication и GDI для HDR/проблемных драйверов.
- GPU-размытие Direct3D 11 (separable Gaussian, две итерации, downscale в half-res) —
  изображение не покидает GPU до показа.
- Отдельное **Stream Window без заголовка, FPS и статусов**: только обработанный
  рабочий стол. Окно паркуется за дальним правым краем **всего виртуального рабочего стола**
  по физическим координатам Windows (виден только узкий 2-DIP край), поэтому локально его
  не видно, а Discord захватывает его как обычное окно.
- **Трей-меню с галочками:** активный захват, пауза, размытие, максимальное размытие,
  автозапуск Windows и автостарт при демонстрации Discord.
- **Control Panel** не показывается при старте: только из иконки в трее. Закрытие или
  сворачивание панели скрывает её, приложение продолжает работать.
- **Скрытый запуск при входе в Windows** (HKCU Run) с возможностью отключить в трее.
- **Автоопределение демонстрации Discord** по публичным записям Windows о сессиях
  Graphics Capture: захват стартует автоматически, когда демонстрация начинается, и
  останавливается, когда она завершается. Ручной F10 — резервный вариант.
- Глобальные **F9 / F10 / F11** через `RegisterHotKey`; при конфликте включается
  совместимый низкоуровневый keyboard-hook fallback.
- Пять состояний: **IDLE / CAPTURING / BLURRED / PAUSED / ERROR**.
- **Умный IDLE**: в простое нет capture-сессии, capture-потока и GPU-размытия.
- Настройки сохраняются в `%LOCALAPPDATA%\BlurCast\settings.json`.
- Control Panel исключён из захвата (`WDA_EXCLUDEFROMCAPTURE`).
- Автономный single-file EXE собирается без установленного .NET.

---

## Быстрый старт (готовый EXE)

1. Запустите `dist\BlurCast-win-x64\BlurCast.exe`. Окно не появится — приложение уйдёт
   в трей, а Stream Window будет ждать за краем экрана.
2. При необходимости откройте **BlurCast** из иконки в трее (двойной клик или
   «Open BlurCast») и выберите монитор, FPS и интенсивность.
3. В Discord: **Демонстрация экрана → Окно → BlurCast Stream Window → Поделиться**.
   BlurCast сам увидит начало демонстрации и запустит захват (обычно в течение 1–2 секунд).
   Если автоопределение не сработало — нажмите **F10**.
4. **F9** — включить/выключить размытие, **F11** — максимальное размытие.
5. Закройте Control Panel — она скроется в трей, захват продолжится. Полный выход —
   только через меню трея → **Exit BlurCast**.

Окно Stream Window специально нельзя увидеть на рабочем столе: это узкая 2-DIP полоска
у дальнего правого края виртуального рабочего стола. В списке окон Discord оно отображается
как `BlurCast Stream Window`.

---

## Сборка из исходников

Требования:

- Windows 10 2004+ или Windows 11, x64;
- **.NET SDK 8.0** или новее;
- GPU с поддержкой Direct3D 11 (есть fallback на WARP, но он медленный).

```powershell
dotnet restore
dotnet build .\BlurCast.sln -c Release

# Реальный тест захвата + GPU-размытия:
dotnet run --project .\tests\BlurCast.Smoke\BlurCast.Smoke.csproj -c Release
```

Скрипт сборки сразу запускает self-test:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build.ps1
```

### Сборка автономного EXE

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1
# или с ZIP:
powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1 -Zip
```

Результат: `dist\BlurCast-win-x64\BlurCast.exe` — self-contained single-file,
не требует установленного .NET. Размер ~78 МБ.

Ручная команда:

```powershell
dotnet publish .\src\BlurCast.App\BlurCast.App.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false `
  -o .\dist\BlurCast-win-x64
```

---

## Горячие клавиши

| Клавиша | Действие |
|---|---|
| **F9** | BLUR ON / BLUR OFF |
| **F10** | START STREAM / STOP STREAM |
| **F11** | Максимальное размытие (100%) |

Все клавиши глобальные и работают, когда окно приложения неактивно. Комбинации можно
изменить в карточке **GLOBAL HOTKEYS**: щёлкните поле и нажмите новую комбинацию.
Конфликт с другим приложением показывается в интерфейсе. Если `RegisterHotKey` не может
занять клавишу, BlurCast устанавливает совместимый низкоуровневый keyboard-hook только для
конфликтующих клавиш и продолжает обрабатывать их; остальные клавиши по-прежнему идут
через `RegisterHotKey`.

---

## Режимы

| Состояние | Что происходит |
|---|---|
| **IDLE** | Захват полностью остановлен, GPU-ресурсы размытия освобождены, Stream Window остаётся чёрным и ждёт Discord. |
| **CAPTURING** | Идёт захват, изображение в Stream Window чёткое. |
| **BLURRED** | Идёт захват, к изображению применено размытие с заданной интенсивностью. |
| **PAUSED** | Захват остановлен, последний кадр сохранён и показан зрителям. |
| **ERROR** | Ошибка; захват остановлен, показывается понятное сообщение и кнопка RETRY. |

Состояния переключаются автоматически при старте/остановке/паузе/ошибке. В IDLE
фонового цикла захвата нет.

---

## Использование с Discord

Discord не предоставляет публичного API, которое сообщает стороннему приложению
«пользователь сейчас демонстрирует именно это окно». Поэтому BlurCast **не**
инспектирует процессы Discord и не использует скрытые хуки. Вместо этого:

1. Нажмите **OPEN DISCORD** в Control Panel (если панель открыта) или запустите Discord
   вручную.
2. В Discord выберите **Демонстрация экрана → Окно**.
3. Выберите **BlurCast Stream Window**.
4. Нажмите «Поделиться». BlurCast обнаружит активную сессию Graphics Capture в публичных
   записях Windows и запустит захват автоматически (обычно 1–2 секунды). Если этого не
   произошло — нажмите **F10**.

Stream Window — обычное top-level окно с предсказуемым заголовком; локально оно скрыто
за краем экрана, но Discord перечисляет его среди окон. Внутри окна нет FPS, статусов
и кнопок — только обработанный рабочий стол.

---

## Архитектура

```
BlurCast.App (WPF)
├── MainWindow / MainViewModel          — Control Panel (скрыт до вызова из трея)
├── StreamWindow                        — content-only окно для Discord, без FPS/статусов
├── StreamWindowController              — показывает окно 2-DIP у дальнего края, убирает из taskbar
├── D3D11SwapChainHost                  — GPU-презентация через child HWND + DXGI swap chain
├── TrayIconService                     — иконка и меню в notification area
├── StartupService                      — HKCU Run, скрытый запуск при входе в Windows
└── App composition root                — tray mode, single instance, auto-start capture

BlurCast.Core
├── CaptureService        — WGC + DXGI Desktop Duplication + GDI fallback
├── GpuBlitter            — шейдерный blit WGC-кадра (обход TDR CopyResource)
├── BlurService           — Direct3D 11 GPU blur pipeline
├── GpuContext            — общий D3D11 device/context, multithread protection
├── PowerManager          — state machine, IDLE/PAUSED/ERROR, восстановление
├── HotkeyService         — RegisterHotKey + fallback hook
├── DiscordShareDetector  — автоопределение WGC-сессии Discord по privacy-записям Windows
├── SettingsService       — JSON, атомарная запись, debounce
├── DiscordIntegration    — открытие Discord и ручные шаги
├── MonitorService        — EnumDisplayMonitors / DXGI outputs
└── AppLog                — локальный диагностический лог без данных экрана
```

### Поток кадра

1. Capture-поток забирает кадр (WGC, DXGI duplication или GDI BitBlt).
2. WGC-кадр отрисовывается шейдером в стабильную D3D11-текстуру; DXGI/GDI-кадр
   копируется/загружается туда же.
3. UI-таймер вызывает `PowerManager.RenderFrame()`:
   - downscale в half-res,
   - две итерации separable Gaussian blur,
   - композит sharp/blur по анимированному значению интенсивности,
   - вывод в общую текстуру.
4. `D3D11SwapChainHost` рисует результат в back buffer свопчейна и делает `Present`.
5. Stream Window остаётся обычным окном для Discord, но локально виден только его
   2-DIP край; никаких оверлеев в кадр не добавляется.

### IDLE

`PowerManager.Stop()` освобождает `CaptureService`, `BlurService` и `GpuContext`.
UI-таймер презентации останавливается. В IDLE не остаётся ни capture-сессии, ни
GPU-ресурсов размытия; Stream Window остаётся чёрным/пустым и незаметно ждёт Discord.

---

## Захват и производительность

| Параметр | Значение |
|---|---|
| Целевой FPS | 30 или 60 (настройка) |
| Проверено | 2560×1440, WGC ~58 FPS в приложении; GDI ~59–60 FPS |
| 4K | Поддерживается архитектурно; фактический FPS зависит от дисплея/драйвера |
| GPU | Размытие целиком на GPU, CPU-чтение кадров в обычном режиме отсутствует |
| Задержка | Один D3D11-копипасс + GPU-пайплайн; без очередей на диск/сеть |

**Движки захвата:**

- **Auto** (по умолчанию): Windows Graphics Capture. Если WGC недоступен, используется
  DXGI Desktop Duplication; если дисплей HDR/advanced-color или DXGI отдаёт чёрные кадры,
  автоматически выбирается GDI-путь.
- **Windows Graphics Capture**: нативный WGC-поток кадров. Кадр отдаётся на GPU через
  шейдерный blit (не `CopyResource`), после чего его обрабатывает blur-пайплайн.
  WGC включает курсор по настройке.
- **GDI compatibility**: BitBlt в DIB, затем загрузка в динамическую D3D11-текстуру.
  Работает на HDR-дисплеях, где Desktop Duplication отдаёт не SDR-кадр; размытие всё
  равно GPU. Курсор рисуется в кадр.
- **DXGI Desktop Duplication**: минимальная задержка, полностью GPU-кадры, но не
  композитит системный курсор и не подходит для HDR/advanced-color на этом драйвере.

**WGC и NVIDIA/HDR:** на тестовой конфигурации (Windows 11 26200, NVIDIA RTX 4070,
HDR-дисплей) прямое копирование shared WGC-текстуры через `CopyResource` вызывало
`DXGI_ERROR_DEVICE_HUNG`/TDR. Обход: WGC-кадр не копируется, а отрисовывается
full-screen-шейдером в промежуточную GPU-текстуру. После этого WGC стабильно работает
и является основным путём; fallback на DXGI/GDI остаётся для совместимости.

---

## Безопасность

- Нет виртуальной камеры и обхода DRM/FLAG_SECURE.
- Нет сети: кадры не покидают компьютер.
- Нет записи экрана на диск.
- Control Panel исключён из захвата; Stream Window почти полностью за дальним правым краем
  виртуального рабочего стола (виден 2-DIP край), поэтому локально рабочий стол не перекрывается.
- Логи содержат только метаданные (состояния, ошибки, FPS); пиксели экрана не пишутся.
- Оригинальный рабочий стол не изменяется: всё размытие происходит только в копии.
- Автоопределение Discord не читает процессы и не инжектит код: используются только
  публичные privacy-записи Windows о сессиях Graphics Capture.

---

## Настройки и файлы

| Что | Где |
|---|---|
| Настройки | `%LOCALAPPDATA%\BlurCast\settings.json` |
| Логи | `%LOCALAPPDATA%\BlurCast\logs\blurcast-YYYYMMDD.log` |
| EXE | `dist\BlurCast-win-x64\BlurCast.exe` |
| Исходники | `src\BlurCast.App`, `src\BlurCast.Core` |
| Self-test | `tests\BlurCast.Smoke` |
| Автозапуск Windows | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` → `BlurCast` |

Сохраняются: выбранный монитор, интенсивность и состояние размытия, FPS, движок захвата,
курсор, горячие клавиши, автовосстановление, автозапуск Windows, автостарт при
демонстрации Discord и геометрия Control Panel. Stream Window всегда паркуется скрыто;
старая геометрия Stream Window из предыдущих версий не используется.

---

## Проверка

Автоматический self-test (`tests\BlurCast.Smoke`) реально запускает захват, получает
кадры, применяет GPU-размытие, читает результат обратно и проверяет:

- кадры действительно приходят (не чёрный экран);
- blur-выход статистически отличается от sharp (mean pixel delta, edge energy);
- после `Stop()` capture-поток завершён, кадровая текстура освобождена, новых кадров нет;
- D3D11-устройство и blur-пайплайн освобождаются без исключений.

Ручной smoke-тест tray-режима:

- при старте нет Control Panel; Stream Window виден только тонким краем с дальнего правого края;
- в taskbar нет отдельной кнопки Stream Window;
- F10 → захват WGC, Stream Window отдаётся Discord с контентом без оверлеев;
- F9/F11, PAUSE/RESUME/STOP;
- второй экземпляр приложения открывает Control Panel, её закрытие скрывает в трей;
- эмуляция live-записи Discord → захват автостартует; удаление записи → автостоп;
- `--exit`/трей завершают приложение без необработанных исключений;
- CLI-запуск скрыт, startup-запись HKCU Run создаётся.

**Не проверено вручную:** фактическая демонстрация Discord (нужен голосовой канал и
выбор окна), физическое отключение монитора, длительная 4K-сессия, смена разрешения на
живой системе. Автоопределение проверено эмуляцией реальной записи WGC; поведение
конкретной версии Discord может отличаться. См. `docs/WORKLOG.md`.

---

## Известные ограничения

1. **Автоопределение Discord** основано на публичных privacy-записях Windows о сессиях
   Graphics Capture. Оно видит активную WGC-сессию Discord, но не говорит, какое именно
   окно транслируется; поэтому захват стартует при любой демонстрации Discord. Если
   Discord сменит механизм захвата, автоопределение не сработает — остаются F10 и трей.
2. **Stream Window** технически остаётся окном с 2-DIP краем на экране (иначе
   Windows/DWM не обновляет его для Discord). Глазами он не заметен, но может
   присутствовать в Alt+Tab. Полностью скрытое окно WGC отдаёт статичный/чёрный кадр.
3. **Self-capture:** окно находится в захватываемом мониторе, но виден только край,
   поэтому рекурсивного «зеркала» в кадре нет.
4. DXGI Desktop Duplication не включает системный курсор; WGC и GDI включают курсор
   по настройке.
5. При HDR-дисплее WGC отдаёт SDR-кадр; при недоступности WGC используется GDI, без
   HDR-тонмаппинга.

---

## Структура репозитория

```
BlurCast.sln
Directory.Build.props
README.md
docs/
  ARCHITECTURE.md
  WORKLOG.md
scripts/
  build.ps1
  publish.ps1
src/
  BlurCast.App/        # WPF UI, StreamWindow, swap chain, ViewModels
  BlurCast.Core/       # capture, GPU blur, state machine, hotkeys, settings
tests/
  BlurCast.Smoke/      # real capture + GPU blur self-test
dist/
  BlurCast-win-x64/    # опубликованный EXE (после publish)
```

---

## Troubleshooting

- **После запуска нет окна** — так и задумано: приложение стартует в трее. Откройте его
  двойным кликом или через меню иконки в notification area.
- **Stream Window не видно на рабочем столе** — это нормально: виден только узкий край
  у дальнего правого края виртуального рабочего стола. В Discord он всё равно есть в списке окон.
- **Нет изображения в Stream Window** — проверьте, что выбранный монитор существует и
  не отключён; нажмите F10/STOP → START. Смотрите `%LOCALAPPDATA%\BlurCast\logs`.
- **Автозапуск при демонстрации не сработал** — проверьте, что включён
  «Auto-start capture when Discord shares» (трей/Control Panel), и нажмите F10 вручную.
  Автоопределение опирается на записи Windows Graphics Capture и может не сработать на
  другой версии Discord.
- **Stream Window не появился в списке окон Discord** — нажмите F10 или перезапустите
  BlurCast из трея; окно создаётся при старте приложения.
- **F11 не срабатывает** — клавиша занята другим приложением; BlurCast включит fallback.
  Если и он недоступен, назначьте другую комбинацию в GLOBAL HOTKEYS.
- **Изображение в Stream Window чёрное** — HDR/advanced-color дисплей. Выберите движок
  `GDI compatibility` или `Auto` (Auto сам переключится).
- **Discord показывает чёрное окно** — убедитесь, что выбрано именно **BlurCast Stream
  Window**, а не Control Panel (Control Panel намеренно исключён из захвата). После
  выбора окна захват стартует в течение 1–2 секунд.
- **Ошибка GPU / device removed** — BlurCast освободит ресурсы и попробует восстановиться
  до 3 раз; при повторной ошибке нажмите RETRY. Проверьте драйвер GPU.
- **Настройки не сохраняются** — проверьте права на `%LOCALAPPDATA%\BlurCast`.
- **Приложение не стартует с Windows** — включите «Start with Windows» в меню трея;
  запись находится в `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.

---

## Лицензия и происхождение

Проект создан как локальный инструмент приватной демонстрации экрана. Сторонние
библиотеки: SharpDX 4.2 (MIT), WPF/.NET 8. Данные экрана не передаются третьим лицам.



