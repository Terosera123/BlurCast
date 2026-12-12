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
  отсутствие VideoSupport — результат стабильный. WGC-код сохранён как экспериментальный.
  См. `docs/ARCHITECTURE.md`.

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

- ✅ F10: Idle → Blurred, capture 2560×1440 GDI, swap chain attached, D3DImage не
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
- ✅ Self-test: 121 кадр, **60.1 FPS**, mean pixel delta 11.49, edge energy 4.8 → 2.2,
  после stop новых кадров нет, GPU освобождён, exit code 0.
- ✅ Published self-contained EXE запущен и работает.

## 11. Сборка, EXE, документация (13:27–13:35)

- ✅ `scripts/build.ps1`, `scripts/publish.ps1`.
- ✅ `dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true`
  собрал `dist\BlurCast-win-x64\BlurCast.exe` (~78 МБ); запуск проверен.
- ✅ README, ARCHITECTURE, WORKLOG, .gitignore.
- ✅ Удалены временные probe-проекты и тестовые скриншоты; оставлены self-test и
  итоговый исходный код.

---

## Что работает сейчас

- ✅ Реальный захват рабочего стола (DXGI Desktop Duplication / GDI fallback).
- ✅ GPU-размытие Direct3D 11, плавное переключение, 0–100%, F11=100%.
- ✅ Отдельные Control Panel и Stream Window.
- ✅ Глобальные F9/F10/F11, включая fallback при конфликте.
- ✅ IDLE без capture-потока и GPU-ресурсов; READY-заставка.
- ✅ PAUSED с последним кадром; ERROR с сообщением и retry.
- ✅ Сохранение и восстановление настроек.
- ✅ Автопарковка Stream Window и исключение Control Panel из захвата.
- ✅ Self-contained EXE.

## Проверено вручную

- запуск/выход, READY;
- F10, F9, F11;
- PAUSE/RESUME/STOP;
- закрытие Stream Window и повторное открытие;
- сохранение настроек;
- отсутствие Control Panel в захвате;
- published EXE.

## Не проверено

- Фактическое окно Discord: нужен пользователь, чтобы выбрать окно в Discord и
  подтвердить, что зрители видят Stream Window. Архитектурно это обычное top-level окно,
  доступное WGC-захвату Discord.
- Физическое отключение/подключение монитора и смена разрешения на живой сессии:
  обработчики реализованы (`item.Closed`, `DISPLAYCHANGE`, перезапуск пайплайна), но
  сценарий не воспроизводился.
- Длительная 4K-сессия и утечки на горизонте часов: архитектура освобождает ресурсы,
  но длительный soak-тест не проводился.
- Переключение FPS 30 на живой сессии (код перезапускает пайплайн; ручной тест не делался).
- WGC-путь на «здоровом» драйвере: на тестовой NVIDIA/HDR он вызывает TDR.

## Известные ограничения (честно)

1. **WGC** реализован, но не является активным движком на этой машине из-за TDR при
   копировании shared-кадра. Активная альтернатива — DXGI Desktop Duplication (SDR) /
   GDI BitBlt + GPU blur (HDR). Это не скрывается и описано в README/ARCHITECTURE.
2. **Discord** не имеет публичного API «какое окно сейчас шарится». Определение —
   ручное; процессы Discord не инспектируются.
3. **Self-capture**: Windows не позволяет исключить Stream Window из захвата монитора,
   оставив его доступным Discord. Control Panel исключён; Stream Window паркуется на
   другой монитор. На одном мониторе возможно рекурсивное отражение.
4. **DXGI-путь** не включает системный курсор; GDI-путь рисует курсор.
5. **HDR**: GDI-путь даёт SDR-картинку без HDR-тонмаппинга.

## Возможные следующие шаги

- WGC-путь: проверить на не-HDR/NVIDIA-системе; при успехе включить в Auto как первый
  кандидат с безопасной проверкой кадра.
- DXGI: добавить детектор чёрных кадров и автоматический fallback на GDI.
- Курсор для DXGI: рисовать pointer shape в swap-chain шейдере.
- DXGI Desktop Duplication: обработать HDR FP16 и tone mapping.
- Добавить интеграционные UI-тесты и soak-тест 1–2 часа.
- Подписать EXE сертификатом (сейчас без подписи).

## Артефакты

- Исходники: `src/BlurCast.App`, `src/BlurCast.Core`.
- Self-test: `tests/BlurCast.Smoke`.
- EXE: `dist/BlurCast-win-x64/BlurCast.exe`.
- Логи: `%LOCALAPPDATA%\BlurCast\logs`.
- Настройки: `%LOCALAPPDATA%\BlurCast\settings.json`.

---

**Итог:** приложение реально захватывает рабочий стол, обрабатывает кадры на GPU,
показывает их в отдельном окне для Discord, переключает размытие горячими клавишами,
корректно уходит в IDLE и освобождает ресурсы, сохраняет настройки и собирается в
автономный EXE. Ограничения WGC/Discord/self-capture зафиксированы и имеют рабочие
альтернативы.

