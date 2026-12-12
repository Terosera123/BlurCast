# BlurCast

**Приватная трансляция рабочего стола в Discord с GPU-размытием.**

BlurCast захватывает выбранный монитор, показывает его обработанную копию в отдельном
окне **BlurCast Stream Window** и позволяет выбрать это окно в Discord как демонстрацию
экрана. Зрители видят копию, а не сам рабочий стол: по горячей клавише картинка в
Stream Window размывается, при этом настоящий экран пользователя остаётся нетронутым.

Виртуальная камера не используется. Всё обрабатывается локально и никуда не отправляется.

---

## Что уже работает

- Реальный захват экрана через **Direct3D**: DXGI Desktop Duplication, плюс автоматический
  GDI-совместимый путь для HDR/advanced-color дисплеев и проблемных драйверов.
- GPU-размытие Direct3D 11 (separable Gaussian, две итерации, downscale в half-res) —
  изображение вообще не покидает GPU до показа.
- Отдельное окно **Stream Window** с READY-заставкой, живым статусом и GPU-презентацией
  через DXGI swap chain (без D3DImage/D3D9-костылей).
- **Control Panel** с тёмной темой, карточками, ползунком интенсивности, выбором монитора,
  FPS, движка захвата, горячих клавиш и энергосбережения.
- Глобальные **F9 / F10 / F11** через `RegisterHotKey`; при конфликте включается
  совместимый низкоуровневый keyboard-hook fallback (клавиша продолжает работать).
- Пять состояний: **IDLE / CAPTURING / BLURRED / PAUSED / ERROR**.
- **Умный IDLE**: в простое нет ни WGC-сессии, ни capture-потока, ни GPU-размытия;
  Stream Window остаётся открытым с заставкой READY.
- Настройки сохраняются в `%LOCALAPPDATA%\BlurCast\settings.json` и восстанавливаются
  после перезапуска.
- Автоматическое восстановление после временных ошибок захвата (до 3 попыток),
  корректная обработка отключения монитора/смены разрешения.
- Control Panel исключён из захвата (`WDA_EXCLUDEFROMCAPTURE`), Stream Window
  автоматически паркуется на другой монитор, чтобы не попасть в собственный захват.
- Автономный single-file EXE собирается без установленного .NET.

---

## Быстрый старт (готовый EXE)

1. Запустите `dist\BlurCast-win-x64\BlurCast.exe` (Windows 10 2004+ / Windows 11, x64).
2. В **Control Panel** выберите монитор, FPS и интенсивность размытия.
3. Нажмите **START STREAM** (или **F10**).
4. В Discord: **Демонстрация экрана → Окно → BlurCast Stream Window → Поделиться**.
5. **F9** — включить/выключить размытие, **F11** — максимальное размытие.

Окно Stream Window не зависит от Control Panel: Control Panel можно свернуть, а Stream
Window продолжит обновляться. Закрытие Stream Window останавливает захват и освобождает
GPU-ресурсы; окно можно снова открыть кнопкой **OPEN STREAM WINDOW**.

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
| **IDLE** | Захват полностью остановлен, GPU-ресурсы размытия освобождены, Stream Window показывает READY. |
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

1. Нажмите **OPEN DISCORD** в Control Panel.
2. В Discord выберите **Демонстрация экрана → Окно**.
3. Выберите **BlurCast Stream Window**.
4. Подтвердите демонстрацию. В Control Panel можно вручную отметить
   «I confirmed the share» — это только локальный индикатор, не автоматическое определение.

Stream Window — обычное top-level окно с предсказуемым заголовком и содержимым,
поэтому оно доступно в списке окон Discord.

---

## Архитектура

```
BlurCast.App (WPF)
├── MainWindow / MainViewModel          — Control Panel, настройки, статус
├── StreamWindow / StreamWindowViewModel — отдельное окно трансляции, READY/ERROR
├── StreamWindowController               — жизненный цикл и парковка окна
├── D3D11SwapChainHost                   — GPU-презентация через child HWND + DXGI swap chain
└── Services: App composition root

BlurCast.Core
├── CaptureService        — WGC + DXGI Desktop Duplication + GDI fallback
├── GpuBlitter            — шейдерный blit WGC-кадра (обход TDR CopyResource)
├── BlurService           — Direct3D 11 GPU blur pipeline
├── GpuContext            — общий D3D11 device/context, multithread protection
├── PowerManager          — state machine, IDLE/PAUSED/ERROR, восстановление
├── HotkeyService         — RegisterHotKey + fallback hook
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
5. Stream Window остаётся обычным окном; Discord захватывает его стандартным образом.

### IDLE

`PowerManager.Stop()` освобождает `CaptureService`, `BlurService` и `GpuContext`.
UI-таймер презентации останавливается. В IDLE не остаётся ни capture-сессии, ни
GPU-ресурсов размытия; Stream Window показывает WPF-заставку READY.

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
- Control Panel исключён из захвата; Stream Window автоматически уводится на другой
  монитор, если он доступен.
- Логи содержат только метаданные (состояния, ошибки, FPS); пиксели экрана не пишутся.
- Оригинальный рабочий стол не изменяется: всё размытие происходит только в копии.

---

## Настройки и файлы

| Что | Где |
|---|---|
| Настройки | `%LOCALAPPDATA%\BlurCast\settings.json` |
| Логи | `%LOCALAPPDATA%\BlurCast\logs\blurcast-YYYYMMDD.log` |
| EXE | `dist\BlurCast-win-x64\BlurCast.exe` |
| Исходники | `src\BlurCast.App`, `src\BlurCast.Core` |
| Self-test | `tests\BlurCast.Smoke` |

Сохраняются: выбранный монитор, интенсивность и состояние размытия, FPS, движок захвата,
курсор, горячие клавиши, автопарковка/автовосстановление, показ оверлея, always-on-top,
старт свёрнутым и геометрия окон.

---

## Проверка

Автоматический self-test (`tests\BlurCast.Smoke`) реально запускает захват, получает
кадры, применяет GPU-размытие, читает результат обратно и проверяет:

- кадры действительно приходят (не чёрный экран);
- blur-выход статистически отличается от sharp (mean pixel delta, edge energy);
- после `Stop()` capture-поток завершён, кадровая текстура освобождена, новых кадров нет;
- D3D11-устройство и blur-пайплайн освобождаются без исключений.

Ручной smoke-тест, который был пройден:

- запуск, IDLE, READY;
- F10 → CAPTURING/BLURRED, изображение в Stream Window;
- F9 → BLUR OFF/BLURRED ON;
- F11 → 100% (через fallback при конфликте `RegisterHotKey`);
- PAUSE/RESUME/STOP через UI;
- закрытие Stream Window останавливает захват;
- повторное открытие Stream Window;
- корректный выход, сохранение настроек;
- автономный EXE запускается.

**Не проверено вручную:** фактическое окно Discord (нужен пользователь для выбора окна),
физическое отключение монитора, длительная 4K-сессия, смена разрешения на живой системе.
Соответствующие обработчики реализованы; см. `docs/WORKLOG.md`.

---

## Известные ограничения

1. **Discord** не даёт публичного события «это окно сейчас в шаринге» — подтверждение
   вручную. Никакого чтения процессов/инжекта нет.
2. **Self-capture:** Windows не позволяет исключить произвольное захватываемое окно из
   захвата монитора, оставив его доступным Discord. Control Panel исключён; Stream Window
   автоматически паркуется на другой монитор. На одном мониторе возможно рекурсивное
   отражение окна — предупреждение выводится.
3. **WGC:** на тестовой NVIDIA/HDR-конфигурации `CopyResource` shared-кадра вызывал TDR,
   поэтому WGC-кадр обрабатывается шейдерным blit. Это основной путь; fallback DXGI/GDI
   остаётся для совместимости и HDR-случаев.
4. DXGI Desktop Duplication не включает системный курсор; на GDI-пути курсор рисуется.
5. При HDR-дисплее выбран GDI-путь: кадр SDR, как в обычном скриншоте; цветовой
   HDR-тонмаппинг не выполняется.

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

- **Нет изображения в Stream Window** — проверьте, что выбранный монитор существует и
  не отключён; нажмите STOP → START. Смотрите `%LOCALAPPDATA%\BlurCast\logs`.
- **F11 не срабатывает** — клавиша занята другим приложением; BlurCast включит fallback.
  Если и он недоступен, назначьте другую комбинацию в GLOBAL HOTKEYS.
- **Изображение в Stream Window чёрное** — HDR/advanced-color дисплей. Выберите движок
  `GDI compatibility` или `Auto` (Auto сам переключится).
- **Discord показывает чёрное окно** — убедитесь, что выбрано именно **BlurCast Stream
  Window**, а не Control Panel (Control Panel намеренно исключён из захвата).
- **Ошибка GPU / device removed** — BlurCast освободит ресурсы и попробует восстановиться
  до 3 раз; при повторной ошибке нажмите RETRY. Проверьте драйвер GPU.
- **Настройки не сохраняются** — проверьте права на `%LOCALAPPDATA%\BlurCast`.

---

## Лицензия и происхождение

Проект создан как локальный инструмент приватной демонстрации экрана. Сторонние
библиотеки: SharpDX 4.2 (MIT), WPF/.NET 8. Данные экрана не передаются третьим лицам.



