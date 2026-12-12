# BlurCast — архитектура

Документ фиксирует фактическую реализацию, а не только исходный замысел. Все компоненты
находятся в `src/BlurCast.Core` и `src/BlurCast.App`.

## 1. Общая схема

```
┌──────────────────────────── BlurCast.App (WPF) ───────────────────────────┐
│ Control Panel (MainWindow + MainViewModel)                                │
│   ├─ монитор, FPS, движок захвата                                          │
│   ├─ blur: toggle / slider / F11                                            │
│   ├─ global hotkeys (HotkeyBox)                                             │
│   ├─ Discord-инструкции                                                     │
│   └─ статистика, ошибки, лог                                                │
│                                                                             │
│ Stream Window (StreamWindow + StreamWindowViewModel)                       │
│   ├─ READY / ERROR / live-статус (WPF)                                      │
│   └─ D3D11SwapChainHost (HwndHost + DXGI swap chain)                       │
│                                                                             │
│ StreamWindowController — жизненный цикл, позиция, парковка                 │
└───────────────────────────────┬─────────────────────────────────────────────┘
                                │
┌───────────────────────────────▼─────────────────────────────────────────────┐
│ BlurCast.Core                                                               │
│                                                                             │
│ PowerManager (state machine)                                                │
│   ├─ StartAsync / Stop / Pause / ResumeAsync / ToggleBlur / MaxBlur         │
│   ├─ владеет GpuContext, CaptureService, BlurService                        │
│   ├─ IDLE: всё освобождено                                                  │
│   └─ ERROR: auto-retry до 3 раз                                             │
│                                                                             │
│ CaptureService                                                              │
│   ├─ авто-выбор: DXGI Desktop Duplication (SDR) / GDI (HDR, fallback)       │
│   ├─ собственный capture-поток (AboveNormal)                                │
│   └─ один стабильный Texture2D с последним кадром                           │
│                                                                             │
│ BlurService                                                                 │
│   ├─ Direct3D 11 shaders: downsample, Gaussian H/V ×2, composite           │
│   ├─ six per-pass constant buffers (нет гонки CB)                           │
│   └─ выход: BGRA8 render target + SRV                                       │
│                                                                             │
│ GpuContext — D3D11 device, immediate context, ID3D11Multithread             │
│ HotkeyService — RegisterHotKey + низкоуровневый fallback                    │
│ SettingsService — JSON в %LOCALAPPDATA%\BlurCast                            │
│ DiscordIntegration — открытие Discord + ручные шаги                         │
│ MonitorService / WgcInterop / GDI P/Invoke — Win32-слой                     │
└─────────────────────────────────────────────────────────────────────────────┘
```

## 2. Владение ресурсами

| Ресурс | Владелец | Когда создаётся | Когда освобождается |
|---|---|---|---|
| `GpuContext` (D3D11 device) | `PowerManager` | START | STOP/ERROR/выход |
| `CaptureService` | `PowerManager` | START | STOP/PAUSE/ERROR |
| `BlurService` | `PowerManager` | после первого размера захвата | STOP/ERROR |
| Кадровая текстура | `CaptureService` | START | STOP; PAUSE сохраняет |
| Swap chain / child HWND | `D3D11SwapChainHost` | OutputReady | OutputReleased / закрытие окна |
| Capture-поток | `CaptureService` | START | STOP/PAUSE (join) |
| Global hotkeys | `HotkeyService` | старт приложения | выход |

В IDLE `_gpu`, `_capture`, `_blur` равны `null`, render-таймер Stream Window остановлен.
Это проверяется self-test'ом после `Stop()`.

## 3. Поток кадра

1. **Capture-поток**:
   - DXGI: `IDXGIOutputDuplication.TryAcquireNextFrame` → texture.
   - GDI: `BitBlt` в top-down DIB + `DrawIconEx` для курсора.
   - Кадр один раз загружается в `_frameCache` (`ShaderResource`).
2. **UI-таймер** (15 мс) в Stream Window:
   - `PowerManager.RenderFrame()`.
   - `BlurService.Render()`:
     - downscale → half-res A;
     - H blur A→B;
     - V blur B→A;
     - повторная H/V итерация;
     - composite `lerp(sharp, blurred, smoothstep(mix))`;
   - `D3D11SwapChainHost.Present()`:
     - letterbox-расчёт по aspect ratio;
     - full-screen triangle сэмплит blur-выход;
     - `ClearRenderTargetView` чёрным;
     - `Present(1, 0)`.
3. Если новых кадров нет и blur не анимируется — render пропускается.

Синхронизация GPU: один immediate context, `ID3D11Multithread::SetMultithreadProtected(true)`
и общий `GpuContext.Gate` вокруг командной последовательности. Capture-поток и UI не
выполняют команды одновременно.

## 4. Состояния

```
IDLE ──START──▶ CAPTURING ◀──BLUR OFF──┐
                    │                  │
                 BLUR ON               │
                    ▼                  │
                 BLURRED ──BLUR OFF────┘
                    │
                  PAUSE
                    ▼
                 PAUSED ──RESUME──▶ BLURRED/CAPTURING
                    │
                  STOP
                    ▼
                  IDLE

любая ошибка ──▶ ERROR ──RETRY/auto──▶ CAPTURING/BLURRED
```

`PowerManager` — единственный владелец переходов. UI/ViewModel только вызывает команды и
отображает события.

## 5. Почему не D3DImage и не WGC

### D3DImage

Первая версия использовала D3DImage + D3D9Ex shared surface. На тестовой конфигурации
D3D9-поверхность корректно содержала blur-выход (проверено `GetRenderTargetData`), но WPF
показывал застывший первый (чёткий) кадр. Причина — ненадёжная межпроцессная/межAPI
синхронизация legacy shared surface в этой связке. Решение: **HwndHost + DXGI swap chain**.
Цена — airspace: статусные элементы вынесены из прямоугольника видео (верхняя полоса),
поэтому они по-прежнему видны и захватываются Discord.

### Windows Graphics Capture

WGC реализован внутри `CaptureService`: raw COM interop для `IGraphicsCaptureItemInterop`,
`GraphicsCaptureItem.FromAbi`, free-threaded `Direct3D11CaptureFramePool`, извлечение
`ID3D11Texture2D` через `IDirect3DDxgiInterfaceAccess`. На тестовой системе копирование
shared WGC-текстуры кадра через `CopyResource` вызывало `DXGI_ERROR_DEVICE_HUNG` (TDR).
Обход — `GpuBlitter`: WGC-кадр отрисовывается full-screen-шейдером в промежуточную
GPU-текстуру; после этого WGC стабильно работает и является основным движком. При
недоступности WGC Auto переходит на DXGI Desktop Duplication / GDI.

### HDR / advanced color

DXGI Desktop Duplication на HDR-дисплее отдаёт `R16G16B16A16_FLOAT` и/или чёрные кадры.
`CaptureService` проверяет `Duplication.Description.ModeDescription.Format`: если это не
`B8G8R8A8_UNorm`, Auto выбирает GDI-путь. GDI снимает SDR-картинку, как обычный скриншот,
и загружает её в dynamic D3D11-текстуру для GPU-размытия. Это компромисс по цвету, но
работает и сохраняет приватность.

### Intermittent sharp output

При большом количестве кадров один общий dynamic constant buffer перезаписывался между
проходами, и composite иногда получал `mix=0` (чёткий кадр). Исправлено шестью
отдельными per-pass dynamic constant buffers.

## 6. Hotkeys

- Основной путь — `RegisterHotKey` на message-only окне (`STATIC`, HWND_MESSAGE).
- `MOD_NOREPEAT`.
- Для неудачно зарегистрированных клавиш — `WH_KEYBOARD_LL` только на эти комбинации.
  Hook не логирует нажатия и не читает ввод; сравнивает только настроенные VK+модификаторы.
- UI: `HotkeyBox` снимает регистрацию на время записи, проверяет безопасность комбинации,
  сохраняет в настройки и перерегистрирует.

## 7. Ошибки и восстановление

- Ошибки capture-потока → `CaptureErrorEventArgs` → UI-поток.
- `PowerManager` освобождает GPU-ресурсы, переводит в ERROR, при recoverable-ошибке
  планирует retry через 1.8 с (до 3 раз).
- `DXGI_ERROR_ACCESS_LOST` (Display Duplication) и ошибки GPU считаются recoverable.
- `HandlePresentationFailure` вызывается при сбое swap chain/D3DImage-подобной презентации.
- `WM_DISPLAYCHANGE`/`SystemEvents.DisplaySettingsChanged` → проверка монитора и
  рестарт пайплайна при смене размера.
- Stream Window закрыт → STOP + освобождение ресурсов.
- Control Panel закрыт → приложение завершает capture и выходит.

## 8. Безопасность и приватность

- Нет сетевых вызовов, нет записи кадров на диск.
- Control Panel: `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)`.
- Stream Window: auto-park на другой монитор; если монитор один — предупреждение.
- Логи — только метаданные.
- DRM/FLAG_SECURE не обходятся; protected-контент может быть чёрным.



