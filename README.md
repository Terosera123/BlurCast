# BlurCast

**Приватная трансляция рабочего стола в Discord с GPU-размытием.**

BlurCast захватывает выбранный физический монитор, обрабатывает кадры на GPU и отдаёт
Discord **чистую копию рабочего стола** через отдельное окно `BlurCast Stream Window`.
Окно размещается на **приватном виртуальном дисплее**, поэтому на физических мониторах
его нет вообще: ни окна, ни FPS, ни статусов. Зрители видят обычную демонстрацию.

Виртуальная камера не используется. Всё обрабатывается локально.

---

## Что работает

- Реальный захват физического монитора через **Windows Graphics Capture + Direct3D 11**;
  fallback на DXGI Desktop Duplication / GDI.
- GPU-размытие Direct3D 11: half-res, две итерации separable Gaussian, плавный переход.
- **Stream Window на приватном виртуальном дисплее 1920×1080** — на физических экранах
  окно не видно.
- Внутри Stream Window нет заголовка, FPS и статусов — только обработанный стол.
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
- Если виртуального дисплея нет, BlurCast при старте пытается установить/включить его;
  Windows покажет **UAC** (нужны права администратора). После первого раза дисплей
  сохраняется.
- Приложение выставляет режим **1920×1080** и размещает Stream Window на нём.
- В Display Settings появится дополнительный экран. Физически его нет.
- **Курсор** может уйти на невидимый дисплей; если потерялся — верните мышь влево.
- Отключить виртуальный дисплей (из папки `Tools\usbmmidd`, от администратора):

```powershell
.\deviceinstaller64.exe enableidd 0
```

Установка драйвера вручную (если нужно):

```powershell
.\deviceinstaller64.exe install usbmmidd.inf usbmmidd
.\deviceinstaller64.exe enableidd 1
```

---

## Быстрый старт

1. Запустите `dist\BlurCast-win-x64\BlurCast.exe`.
2. Если появится UAC для виртуального дисплея — разрешите (это одноразовая настройка).
3. В Control Panel выберите **физический** монитор, FPS и интенсивность.
4. **START STREAM** или **F10**.
5. Discord: **Демонстрация экрана → Окно → BlurCast Stream Window → Поделиться**.
6. **F9** — blur, **F11** — 100%, **F10** — стоп.
7. Выход — закрытие Control Panel.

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
- Published EXE: виртуальный дисплей, скрытое окно, без оверлеев.

**Не проверено физически:** выбор окна в живом Discord-звонке и фактический шаринг.
Виртуальный дисплей работает как обычный экран, окно должно быть доступно в
**Демонстрация экрана → Окно**.

---

## Ограничения

1. Виртуальный дисплей — сторонний подписанный драйвер Amyuni; требуется однократная
   установка с правами администратора.
2. Курсор может уйти на невидимый дисплей; глобальный перехват мыши не используется.
3. Discord не даёт публичного события «это окно сейчас в шаринге»; автоопределение
   в этой сборке не включено — используйте F10.
4. Автозапуск в трей в этой сборке не включён: Control Panel открывается при запуске.
5. DRM/FLAG_SECURE и protected-контент не обходятся.

---

## Сторонние компоненты

- SharpDX 4.2 — MIT.
- **Amyuni usbmmidd_v2** (USB Mobile Monitor Virtual Display), © Amyuni Technologies.
  Файлы и лицензия: `Tools/usbmmidd`. Используется как виртуальный дисплей; исходный
  проект не изменялся. Полный текст условий — `Tools/usbmmidd/License.txt`.
- WPF/.NET 8.
