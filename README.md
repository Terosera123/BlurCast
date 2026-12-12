# BlurCast

**Приватная трансляция рабочего стола в Discord с GPU-размытием.**

BlurCast захватывает выбранный физический монитор, обрабатывает кадры на GPU и отдаёт
Discord **чистую копию рабочего стола** через отдельное окно `BlurCast Stream Window`.
Окно размещается на **приватном виртуальном дисплее**, который подключается только когда он
нужен: при старте захвата, при открытом Control Panel или когда Discord на переднем плане
(чтобы окно было в списке демонстрации). После остановки стрима виртуальный монитор
**отключается**, Stream Window выгружается, а память возвращается системе. На физических
мониторах окна нет вообще: ни окна, ни FPS, ни статусов.

BlurCast запускается **скрыто в трее**, не показывает Control Panel до вызова из иконки,
автоматически определяет начало/конец демонстрации Discord (по публичным записям WGC)
и запускает/останавливает захват. Ручной F10 всегда доступен. Автозапуск при входе в
Windows включён по умолчанию и отключается в трее.

Виртуальная камера не используется. Всё обрабатывается локально.

---

## Что работает

- Реальный захват физического монитора через **Windows Graphics Capture + Direct3D 11**;
  fallback на DXGI Desktop Duplication / GDI.
- GPU-размытие Direct3D 11: half-res, две итерации separable Gaussian, плавный переход.
- **Stream Window на приватном виртуальном дисплее 1920×1080** — на физических экранах
  окно не видно. Дисплей подключается только на время стрима/открытого Discord/панели.
- После остановки стрима виртуальный монитор отключается, Stream Window уничтожается,
  capture/GPU/D3D освобождаются, рабочая память обрезается; в IDLE остаются только
  трей и лёгкий детектор Discord.
- Внутри Stream Window нет заголовка, FPS и статусов — только обработанный стол.
- **Трей-режим**: Control Panel скрыт до вызова; закрытие/сворачивание скрывает в трей.
- **Автозапуск при входе в Windows** (HKCU Run), скрыто в трей; отключается в трее.
- **Автоопределение демонстрации Discord**: при старте WGC-сессии Discord захват
  запускается сам, при завершении — останавливается. F10 — ручной fallback.
- **Трей-меню с галочками**: активный захват, пауза, blur, max blur, автозапуск,
  автостарт при демонстрации Discord.
- Глобальные **F9** (blur ON/OFF), **F10** (START/STOP), **F11** (MAX 100%).
  При конфликте `RegisterHotKey` включается low-level keyboard fallback.
- Control Panel: выбор **физического** монитора, FPS 30/60, движок захвата, интенсивность,
  горячие клавиши, диагностика, лог.
- Пять состояний: **IDLE / CAPTURING / BLURRED / PAUSED / ERROR**.
- **IDLE** освобождает capture-сессию, capture-поток и GPU-ресурсы.
- Настройки в `%LOCALAPPDATA%\BlurCast\settings.json`.
- Control Panel исключён из захвата (`WDA_EXCLUDEFROMCAPTURE`).
- Самодостаточный single-file EXE; виртуальный дисплей идёт в комплекте.

---

## Виртуальный дисплей

Для настоящей невидимости используется подписанный виртуальный дисплей
**Amyuni USB Mobile Monitor** (`usbmmidd`, `ROOT\DISPLAY\0000`).

- Файлы управления: `Tools\usbmmidd` рядом с EXE; лицензия — `Tools\usbmmidd\License.txt`.
- Драйвер устанавливается один раз (UAC). Дальше BlurCast **сам подключает** дисплей на
  время стрима/открытого Discord/Control Panel и **отключает** после остановки.
- В Display Settings третий экран появляется только на время использования.
- **Курсор** может уйти на дисплей только пока он подключён; если потерялся — верните мышь влево.

Ручное управление (из папки `Tools\usbmmidd`):

```powershell
.\deviceinstaller64.exe enableidd 1   # подключить
.\deviceinstaller64.exe enableidd 0   # отключить
```

---

## Быстрый старт

1. Запустите `dist\BlurCast-win-x64\BlurCast.exe`. Control Panel не появится — приложение
   уйдёт в трей.
2. Если появится UAC для виртуального дисплея — разрешите (одноразовая настройка).
3. Откройте BlurCast из иконки в трее и выберите **физический** монитор, FPS, интенсивность.
4. **START STREAM** или **F10**.
5. Discord: **Демонстрация экрана → Окно → BlurCast Stream Window → Поделиться**.
   BlurCast сам увидит начало шаринга и запустит захват; если нет — F10.
6. **F9** — blur, **F11** — 100%, **F10** — стоп.
7. Закройте Control Panel — она скроется в трей; полный выход — меню трея → Exit BlurCast.

Stream Window находится на виртуальном мониторе и не перекрывает физические экраны.

---

## Сборка

Требования: Windows 10 2004+/Windows 11 x64, .NET SDK 8.0+, GPU с Direct3D 11.

```powershell
dotnet restore
dotnet build .\BlurCast.sln -c Release
dotnet run --project .\tests\BlurCast.Smoke\BlurCast.Smoke.csproj -c Release
```

Сборка и публикация EXE:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build.ps1
powershell -ExecutionPolicy Bypass -File .\scripts\publish.ps1 -Zip
```

Результат: `dist\BlurCast-win-x64\BlurCast.exe` + `Tools\usbmmidd`.

---

## Архитектура

```
BlurCast.App
├── MainWindow / MainViewModel   — Control Panel
├── StreamWindow                 — content-only окно на виртуальном дисплее
├── StreamWindowController       — выбор виртуального монитора, размещение
├── VirtualDisplayService        — usbmmidd enable + режим 1920×1080
├── D3D11SwapChainHost           — HwndHost + DXGI swap chain
└── App composition root

BlurCast.Core
├── CaptureService               — WGC, DXGI, GDI fallback
├── GpuBlitter                   — шейдерный blit WGC-кадра
├── BlurService                  — Direct3D 11 blur pipeline
├── PowerManager                 — состояние, IDLE/PAUSE/ERROR, восстановление
├── HotkeyService                — RegisterHotKey + fallback
├── SettingsService / AppLog
├── MonitorService               — физические и виртуальные дисплеи
└── DiscordIntegration
```

Поток кадра: WGC/DXGI/GDI → GPU texture → downsample → Gaussian H/V ×2 → composite →
DXGI swap chain Stream Window → Discord WGC window capture.

---

## Проверка

- `dotnet build` — 0 ошибок, 0 предупреждений.
- Self-test: реальный WGC-захват, GPU-размытие, освобождение ресурсов, exit code 0.
- Виртуальный дисплей: Stream Window 1920×1080, **~58 FPS**, blur меняется по F9/F11,
  физические мониторы не перекрываются.
- Цикл attach → stream → stop → detach: 3-й монитор исчезает после остановки.
- IDLE: ~0.02 с CPU за 15 с, виртуальный монитор отключён, capture/GPU/D3D освобождены,
  Stream Window уничтожен, working set ~30–45 МБ.

**Не проверено физически:** выбор окна в живом Discord-звонке и фактический шаринг.
Виртуальный дисплей работает как обычный экран, окно должно быть доступно в
**Демонстрация экрана → Окно**.

---

## Ограничения

1. Виртуальный дисплей — сторонний подписанный драйвер Amyuni; требуется однократная
   установка с правами администратора.
2. Курсор может уйти на виртуальный дисплей, пока он подключён; глобальный перехват мыши
   не используется.
3. Discord не даёт публичного события «конкретное окно сейчас в шаринге»;
   автоопределение срабатывает на активную WGC-сессию Discord. Если Discord сменит
   механизм, остаётся F10/трей.
4. DRM/FLAG_SECURE и protected-контент не обходятся.

---

## Сторонние компоненты

- SharpDX 4.2 — MIT.
- **Amyuni usbmmidd_v2** (USB Mobile Monitor Virtual Display), © Amyuni Technologies.
  Файлы и лицензия: `Tools/usbmmidd`. Используется как виртуальный дисплей; исходный
  проект не изменялся. Полный текст условий — `Tools/usbmmidd/License.txt`.
- WPF/.NET 8.
