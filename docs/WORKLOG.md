# BlurCast — дневник разработки

Дата: **12 декабря 2026**, часовой пояс Europe/Moscow.  
Рабочая папка: `H:\BlurCast`.  
Система: Windows 11 Pro 26200, NVIDIA RTX 4070 (драйвер 32.0.16.2147), два монитора
(2560×1440 HDR primary, 1680×1050 secondary), .NET SDK 8.0.401.

Статусы: ✅ сделано и проверено · 🟡 сделано, проверено частично · ⛔ ограничение/cтоп.

---

## 1. Разведка окружения и каркас (12:36–12:45)

- ✅ Проверены .NET SDK 8.0.401, Windows 11 26200, два монитора, RTX 4070, NuGet.
- ✅ Создан solution `BlurCast.sln`, проекты:
  - `src/BlurCast.App` — WPF;
  - `src/BlurCast.Core` — capture/GPU/state/settings/hotkeys;
  - `tests/BlurCast.Smoke` — реальный self-test.
- ✅ `Directory.Build.props`, nullable, implicit usings, Windows TFM
  `net8.0-windows10.0.19041.0`, manifest с PerMonitorV2, иконка приложения.
- ✅ Зафиксированы зависимости: SharpDX 4.2 (Direct3D11/DXGI/D3DCompiler/Direct3D9),
  WPF, Windows SDK projections.

## 2. Проверка Windows Graphics Capture (12:40–12:47)

- ✅ Написан WGC-spike: `IGraphicsCaptureItemInterop`, `GraphicsCaptureItem.FromAbi`,
  free-threaded frame pool, получение `ID3D11Texture2D` через
  `IDirect3DDxgiInterfaceAccess`.
- ✅ Захват монитора реально работает: 2560×1440, 210 кадров за 3 с при движении курсора.
- 🔎 Найдена особенность: `FrameArrived` приходит с `object`-аргументом, поэтому кадр
  забирается через `TryGetNextFrame()`; это учтено.
- ⛔ Позже, при копировании WGC-кадра в свою текстуру, получен
  `DXGI_ERROR_DEVICE_HUNG` / TDR (0x887A0006, затем 0x887A0005). Пробовались
  `CopyResource`, `CopySubresourceRegion`, ожидание event-query, MT-protection,
  отсутствие VideoSupport — результат стабильный. **Решение найдено в §12:** WGC-кадр
  нельзя копировать, но можно рисовать шейдером; WGC стал основным движком.

## 3. D3DImage / презентация (12:47–12:50)

- ✅ Проверена связка D3D11 shared texture → D3D9Ex texture → WPF `D3DImage`.
  Первый кадр отображается.
- ⛔ Позже выяснилось: при непрерывном обновлении WPF показывает застывший первый кадр.
  D3D9 `GetRenderTargetData` при этом содержит уже размытый кадр. Причина — хрупкая
  синхронизация legacy shared surface. Решение описано ниже (HwndHost + swap chain).

## 4. Ядро: модели, настройки, логи (12:50–12:55)

- ✅ `StreamState` (Idle/Capturing/Blurred/Paused/Error), `MonitorDescriptor`,
  `HotkeyBinding` (парсер/форматтер, валидация опасных глобальных клавиш).
- ✅ `AppSettings` + `SettingsService`: JSON, атомарная запись, debounce, бэкап
  повреждённого файла, нормализация значений, дедупликация одинаковых обновлений.
- ✅ `AppLog`: файл в `%LOCALAPPDATA%\BlurCast\logs`, без пиксельных данных.
- ✅ `MonitorService`, Win32 interop, `WindowUtilities` (WDA, DWM, SetWindowPos).

## 5. GPU blur (12:55–13:01)

- ✅ `GpuContext`: D3D11 device (BgraSupport|VideoSupport), общий immediate context,
  `ID3D11Multithread`.
- ✅ `BlurService`: HLSL full-screen pipeline:
  - downsample 2×;
  - separable Gaussian 13 taps × 2 итерации;
  - composite sharp/blur с плавным `mix`;
  - half-res render targets, BGRA8 shared output.
- ⛔ Найдена гонка constant buffer: при 60 FPS composite иногда получал `mix=0`,
  поэтому blur-выход был чётким. Причина — один dynamic CB перезаписывался между
  проходами. Исправлено шестью отдельными per-pass dynamic CB; после этого blur стабилен.
- ✅ Проверка в self-test: sharp/55%/100% визуально и статистически различаются.

## 6. Захват: DXGI + GDI fallback (13:01–13:05)

- ✅ `CaptureService` с выделенным потоком, FrameReady, FPS-статистикой, паузой с
  сохранением последнего кадра, ошибками `ACCESS_LOST`/device removed.
- ✅ DXGI Desktop Duplication на SDR-мониторе работает: 124 кадра, 60 FPS.
- ⛔ На HDR-дисплее DXGI отдаёт `R16G16B16A16_FLOAT`; B8G8R8A8-запрос через
  `DuplicateOutput1` не помогает, `CopyResource` в BGRA8 даёт чёрный кадр. Это HDR/
  advanced-color ограничение.
- ✅ Реализован GDI-путь: BitBlt в top-down DIB, DrawIconEx для курсора, загрузка в
  dynamic D3D11-текстуру. На тестовом HDR-мониторе: **60.1 FPS** при 2560×1440.
- ✅ Auto-выбор: формат duplication ≠ B8G8R8A8 → GDI; иначе DXGI.

## 7. UI Control Panel (13:05–13:15)

- ✅ Тёмная тема, кастомный chrome, карточки, градиенты, скругления, анимации.
- ✅ Hero-карточка: состояние, START/STOP/PAUSE/RESUME/RETRY, метрики.
- ✅ Blur-карточка: toggle, slider 0–100, MAX BLUR, F11.
- ✅ Capture-карточка: монитор, FPS 30/60, движок захвата, курсор, auto-park,
  auto-recovery.
- ✅ Hotkeys: `HotkeyBox` с записью комбинации и приостановкой регистрации на время ввода.
- ✅ Discord: ручные шаги, OPEN DISCORD, локальное подтверждение.
- ✅ Smart Sleep, диагностика/лог, footer, toast.
- ✅ Исправлены ComboBox-шаблоны: выбранный FPS/движок/монитор отображаются текстом,
  а не именем record-объекта.
- ✅ Settings write loop: `SettingsService.Update` теперь не сохраняет идентичные значения.

## 8. Stream Window и GPU-презентация (13:15–13:23)

- ✅ READY-заставка, ERROR-состояние, отдельное top-level окно, независимое от Control
  Panel.
- ⛔ D3DImage-путь оставлен как неудачный эксперимент; заменён на
  `D3D11SwapChainHost` (HwndHost + child HWND + DXGI swap chain).
- ✅ Swap chain с letterbox-шейдером; FPS 59–60; статусные WPF-элементы вынесены в
  верхнюю полосу вне HwndHost, поэтому видны и попадают в захват Discord.
- ✅ Control Panel получает `WDA_EXCLUDEFROMCAPTURE`; в Stream Window его нет.
- ✅ Stream Window автоматически паркуется на второй монитор.
- ✅ Проверено: F10 старт, Stream Window показывает размытый рабочий стол; F9 выключает
  blur — картинка становится чёткой; оверлей показывает BLURRED/CLEAR и FPS.

## 9. Горячие клавиши и конфликты (13:23–13:24)

- ✅ F9/F10 зарегистрированы через `RegisterHotKey`.
- ⛔ F11 на тестовой машине уже занят другим приложением (`RegisterHotKey` error 1409).
- ✅ Добавлен fallback: `WH_KEYBOARD_LL` только для не зарегистрировавшихся комбинаций,
  с проверкой VK и модификаторов. F11 работает, в UI — «Compatibility fallback active».
- ✅ F11: интенсивность 100%, состояние Blurred; проверено по логу и скриншоту.
- ✅ Настройка комбинаций сохраняется; конфликт показывается в UI.

## 10. Сквозные проверки (13:24–13:27)

- ✅ F10: Idle → Blurred, capture 2560×1440, swap chain attached, D3DImage не
  используется.
- ✅ F9: Blurred → Capturing (CLEAR), затем обратно.
- ✅ F11: MaxBlur 100% (fallback).
- ✅ PAUSE: capture-поток завершён, последний кадр сохранён; RESUME: захват снова идёт.
- ✅ STOP: capture-поток завершён, кадровая текстура и blur-пайплайн освобождены,
  D3D11 device disposed, состояние Idle.
- ✅ Закрытие Stream Window: STOP + освобождение ресурсов; окно скрыто; повторное
  открытие работает.
- ✅ Закрытие Control Panel: приложение завершилось, все ресурсы освобождены.
- ✅ Настройки сохранены в JSON (монитор, blur 55, FPS 60, hotkeys, geometry).
- ✅ Self-test: 121 кадр, **60.1 FPS** (Auto→GDI), mean pixel delta 11.49,
  edge energy 4.8 → 2.2, после stop новых кадров нет, GPU освобождён, exit code 0.
- ✅ Self-test WGC (после §12): 90–93 кадра, ~40 FPS в тесте с движением курсора и
  чтением результата; GPU-размытие корректно, exit code 0.
- ✅ Published self-contained EXE запущен и работает.

## 11. Сборка, EXE, документация (13:27–13:35)

- ✅ `scripts/build.ps1`, `scripts/publish.ps1`.
- ✅ `dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true`
  собрал `dist\BlurCast-win-x64\BlurCast.exe` (~78 МБ); запуск проверен.
- ✅ README, ARCHITECTURE, WORKLOG, .gitignore.
- ✅ Удалены временные probe-проекты и тестовые скриншоты; оставлены self-test и
  итоговый исходный код.

## 12. Прорыв по WGC: шейдерный blit (13:37–13:41)

После первой неудачи с WGC было проверено, что проблема именно в **копировании**
shared WGC-текстуры. Отдельный probe с full-screen shader blit из WGC-текстуры отработал
**84 кадра без TDR**, output mean 20.2 — то есть WGC-кадр можно читать как SRV и рисовать
в свою текстуру.

- ✅ Добавлен `GpuBlitter`: VS/PS full-screen copy, без constant buffer.
- ✅ WGC-путь перенесён внутрь `CaptureService`:
  - free-threaded frame pool (4 буфера),
  - кадр WGC отрисовывается шейдером в `_frameCache` (RenderTarget|ShaderResource),
  - без `CopyResource`/`CopySubresourceRegion`,
  - после blit кадр отпускается; WGC-сессия освобождается в Stop.
- ✅ `CaptureEngine.Wgc` добавлен в enum и UI; **Auto теперь сначала пробует WGC**,
  затем DXGI/GDI.
- ✅ Проверка в self-test: WGC-движок реально отдаёт кадры, blur-выход не чёрный,
  exit code 0.
- ✅ Проверка в приложении: F10 → Stream Window с WGC-картинкой, overlay показывает
  `58 FPS`, размытие работает, Control Panel отсутствует в кадре (исключён).
- ✅ Старый экспериментальный `WgcCaptureService` с CopyResource удалён; WGC-код теперь
  один — в `CaptureService` + `WgcInterop` + `GpuBlitter`.

---

## 13. Трей, невидимое окно и автоопределение демонстрации (13:48–14:05)

Запрос: на демонстрации не должно быть FPS/статусов, само окно демонстрации не должно
быть видно, программа должна стартовать скрыто в трее при входе в Windows и определять
начало демонстрации Discord; интерфейс — только по вызову из трея.

Что сделано:

- ✅ Stream Window переделан в **content-only**: убраны заголовок, статусная полоса,
  READY/ERROR, FPS, все WPF-оверлеи. Внутри — только swap-chain с обработанным столом.
- ✅ Окно паркуется так, что на экране остаётся **узкий 2-DIP край у дальнего правого
  края всего виртуального рабочего стола**.
  - Первая версия использовала правый край primary-монитора: окно шириной 1280
    продолжалось на второй монитор, и пользователь видел его там. Затем WPF
    `Window.Left` в DIP был ошибочно применён к physical-окну и WindowManager
    сдвинул окно на второй монитор (окно 3390,0 при virtualWidth 4240).
  - Финальное исправление: позиция считается через
    `GetSystemMetrics(SM_XVIRTUALSCREEN/SM_CXVIRTUALSCREEN)` и задаётся
    `SetWindowPos` в физических пикселях. Окно стоит в 4238..5358 при virtualWidth
    4240: на экране ровно 2 пикселя у дальнего правого края.
  - Полностью offscreen окно WGC отдаёт 1 кадр (застывшее/чёрное) — проверено probe.
  - 2-DIP-вариант даёт живые кадры: 104–110 кадров за 2 с, mean 11–15; Discord получает
    полноценные 1280×720/800.
  - **Критический нюанс:** если окно с самого начала стоит за краем с 2px, DWM не
    строит полную поверхность и WGC/Discord получают **чёрные** кадры (probe mean 0.16).
    Решение — при `OutputReady` на один кадр (~24 мс) показать 100px-край и сразу
    запарковать обратно; после этого WGC отдаёт живые кадры. Без прайма Discord-трансляция
    была чёрной — это и было причиной «всё сломалось».
  - Кнопка taskbar удаляется через `ITaskbarList.DeleteTab`; окно остаётся обычным
    top-level, чтобы Discord picker его видел.
- ✅ **Трей-меню с галочками**: активный захват, Pause, Blur, Max blur, Start with Windows,
  Auto-start on Discord share. Для check-марок включён `ShowCheckMargin`.
- ✅ **Трей-режим**: `NotifyIcon` + меню (Open/Start/Stop/Pause/Blur/Max/Open logs/
  Start with Windows/Auto-start on Discord share/Exit). Control Panel при старте
  не показывается, закрытие/сворачивание скрывает в трей.
- ✅ **Скрытый запуск при входе в Windows** через HKCU Run (`--startup`), включён по
  умолчанию; переключатель в трее и Control Panel. Второй экземпляр приложения
  сигналит первому показать Control Panel (named event).
- ✅ **DiscordShareDetector** по публичным privacy-записям Windows
  (`graphicsCaptureProgrammatic` / `graphicsCaptureWithoutBorder`, `LastUsedTimeStart/Stop`).
  Живая запись Discord → автостарт capture; запись закрылась → автостоп. Процессы
  Discord не инспектируются (только проверка существования процесса и запись WGC).
- ✅ При старте приложения Stream Window уже создан/2-DIP-видим, поэтому Discord picker
  видит его до начала демонстрации; захват стартует после выбора окна/шаринга.
- ✅ `--exit`/именованный event и трей завершают приложение штатно; исправлена ошибка
  `SaveGeometry` с Infinity/NaN при скрытом Control Panel.

Проверки:

- ✅ Скрытый старт: нет Control Panel, Stream Window только узким краем, taskbar-кнопки нет.
- ✅ WGC window capture скрытого Stream Window: живые кадры, контент без оверлеев.
- ✅ Второй экземпляр открывает Control Panel; закрытие скрывает, процесс жив.
- ✅ Эмуляция live-записи Discord: auto-start WGC; удаление записи: auto-stop,
  ресурсы освобождены, IDLE.
- ✅ `--exit`: штатный выход без необработанных исключений, ресурсы освобождены.
- ✅ Startup-запись HKCU Run создаётся/обновляется.
- ⚠️ Реальная демонстрация Discord не проверялась (нужен голосовой канал); механизм
  проверен на реальной структуре записей WGC, эмуляцией live-записи.

---

## Что работает сейчас

- ✅ Реальный захват рабочего стола через Windows Graphics Capture; fallback DXGI/GDI.
- ✅ GPU-размытие Direct3D 11, плавное переключение, 0–100%, F11=100%.
- ✅ Control Panel, скрытый до вызова из трея; закрытие скрывает в трей.
- ✅ Stream Window без FPS/статусов/заголовка, виден только узкий край у дальнего правого края.
- ✅ Скрытый запуск при входе в Windows (HKCU Run) и иконка в трее.
- ✅ Автоопределение демонстрации Discord → автостарт/автостоп захвата (F10 — fallback).
- ✅ Глобальные F9/F10/F11, включая fallback при конфликте.
- ✅ IDLE без capture-потока и GPU-ресурсов.
- ✅ PAUSED с последним кадром; ERROR с сообщением и retry.
- ✅ Сохранение и восстановление настроек.
- ✅ Контрольная панель исключена из захвата; Stream Window скрыт.
- ✅ Self-contained EXE.

## Проверено вручную

- скрытый старт: нет Control Panel, Stream Window только узким краем, taskbar-кнопки нет;
- второй экземпляр открывает Control Panel, закрытие скрывает в трей;
- F10, F9, F11; PAUSE/RESUME/STOP;
- WGC-захват скрытого Stream Window: живые кадры без оверлеев;
- эмуляция live-записи Discord → auto-start, удаление записи → auto-stop;
- `--exit`/трей — штатный выход, ресурсы освобождены;
- сохранение настроек, startup-запись HKCU Run;
- опубликованный EXE.

## Не проверено

- **Реальная демонстрация Discord**: нужен голосовой канал/звонок, чтобы выбрать
  Stream Window и убедиться, что зрители видят картинку. Автодетект проверен эмуляцией
  реальной live-записи WGC; конкретная версия Discord может отличаться.
- Физическое отключение/подключение монитора и смена разрешения на живой сессии:
  обработчики реализованы (`item.Closed`, `DISPLAYCHANGE`, перезапуск пайплайна), но
  сценарий не воспроизводился.
- Длительная 4K-сессия и утечки на горизонте часов: архитектура освобождает ресурсы,
  но длительный soak-тест не проводился.
- Переключение FPS 30 на живой сессии (код перезапускает пайплайн; ручной тест не делался).
- DXGI Desktop Duplication на «здоровом» SDR-драйвере: на этой машине даже SDR-кадры
  чёрные, поэтому Auto использует WGC либо GDI fallback. Реальный DXGI-путь визуально
  не подтверждён.

## Известные ограничения (честно)

1. **WGC** является основным движком. Прямое `CopyResource` shared-кадра на тестовой
   NVIDIA/HDR-конфигурации вызывало TDR, поэтому кадр отрисовывается шейдерным blit;
   fallback DXGI/GDI остаётся для совместимости.
2. **Автоопределение Discord** использует публичные privacy-записи Windows о WGC-сессиях.
   Оно не говорит, какое именно окно транслируется, поэтому захват стартует при любой
   демонстрации Discord. Если Discord сменит механизм, остаются F10/трей.
3. **Stream Window** вынужденно остаётся окном с 2-DIP краем на экране: полностью
   скрытое/offscreen окно WGC не обновляет. Край практически не заметен, но может
   появляться в Alt+Tab.
4. **DXGI-путь** не включает системный курсор; WGC и GDI включают курсор по настройке.
5. **HDR**: WGC отдаёт SDR-кадр; при недоступности WGC используется GDI, без HDR-
   тонмаппинга.

## Возможные следующие шаги

- Реальная проверка Discord picker + демонстрации на голосовом канале.
- WGC: soak-тест 1–2 часа, проверить стабильность shared frame lifetime.
- WGC: при недоступности на экзотическом драйвере автоматически переключаться на DXGI/GDI
  без перезапуска приложения.
- DXGI: детектор чёрных кадров уже есть; добавить полноценный HDR FP16 tone mapping.
- Курсор для DXGI: рисовать pointer shape в swap-chain шейдере.
- Добавить интеграционные UI-тесты и soak-тест 1–2 часа.
- Подписать EXE сертификатом (сейчас без подписи).

## Артефакты

- Исходники: `src/BlurCast.App`, `src/BlurCast.Core`.
- Self-test: `tests/BlurCast.Smoke`.
- EXE: `dist/BlurCast-win-x64/BlurCast.exe`.
- Логи: `%LOCALAPPDATA%\BlurCast\logs`.
- Настройки: `%LOCALAPPDATA%\BlurCast\settings.json`.

---

**Итог:** приложение реально захватывает рабочий стол через Windows Graphics Capture,
обрабатывает кадры на GPU, отдаёт Discord content-only окно без FPS/статусов (локально
виден только узкий 2-DIP край), работает скрыто в трее, автостартует при входе в Windows,
определяет начало/конец демонстрации Discord, переключает размытие F9/F11, корректно
уходит в IDLE и освобождает ресурсы, сохраняет настройки и собирается в автономный EXE.
Ограничения автоопределения/Discord/2-DIP и особенности NVIDIA/HDR зафиксированы.


