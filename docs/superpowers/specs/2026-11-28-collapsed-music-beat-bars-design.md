# Collapsed Music Beat Bars Design

**Date:** 2026-11-28  
**Project:** Isla (`src/Isla`)  
**Scope:** Real audio-reactive equalizer bars inside the collapsed `NowPlaying` pill, tinted from the current track's album art with automatic theme fallback.

---

## 1. Goal & User Experience

When media is playing and Isla is in its collapsed pill state (`200×36` DIPs), the pill displays:

```
[ 20×20 Art ]  Title — Artist…  [ | | | | ]
```

- **Left:** 20×20 rounded album art (`CornerRadius="5"`), with a subtle music-note glyph fallback when no art is available.
- **Middle:** Truncated `CollapsedText` (`Title — Artist`, `TextTrimming="CharacterEllipsis"`), filling the remaining middle width.
- **Right:** Four slim, vertically centered pill bars (`2.5 px` wide, `2 px` gaps, `3 px` resting height → `14 px` peak height) that bounce in real time to four musical frequency bands of the system audio output.
- **Color:** Tinted with a contrast-checked vibrant accent color extracted from the current track's album art, falling back to `{DynamicResource IslaForeground}` when album art is absent or monochrome/gray.
- **Zero idle cost:** Audio loopback capture and the UI animation timer run **only** while music is actively playing and the collapsed `NowPlaying` pill is actually visible on screen.

---

## 2. Architecture & Component Boundaries

Each unit has a single responsibility and clean boundaries so all signal processing, color math, and view-model gating are unit-tested without WPF windows or audio hardware.

### 2.1 `IAudioSpectrumSource` (`src/Isla/Audio/IAudioSpectrumSource.cs`)
Interface for supplying normalized frequency-band energy levels:

```csharp
public interface IAudioSpectrumSource : IDisposable
{
    public const int BandCount = 4;

    bool IsActive { get; }
    void SetActive(bool active);
    void ReadBands(Span<float> destination);
    void Restart();
}
```

- Also provides `NullAudioSpectrumSource.Instance` (fills `destination` with `0f`, `IsActive == false`) used as the default in tests and when no audio capture is attached.

### 2.2 `SpectrumAnalyzer` (`src/Isla/Audio/SpectrumAnalyzer.cs`)
Pure, deterministic, allocation-free signal processing class (zero WPF/NAudio/Win32 dependencies):

- **Constants:** `BandCount = 4`, `FftSize = 512`.
- **Input:** Accepts interleaved IEEE 32-bit float samples (`ProcessFloat32`) or 16-bit signed PCM (`ProcessInt16`), or raw audio bytes (`ProcessBytes`) with `channels`, `bitsPerSample`, and `isFloat`. Downmixes multi-channel frames to mono by averaging channels.
- **Windowing & FFT:** Accumulates 512 mono samples (~10.7 ms at 48 kHz), multiplies by a precomputed Hann window, and executes an in-place iterative radix-2 Cooley-Tukey FFT in preallocated arrays (zero heap allocations per callback).
- **Frequency Bands:** Precomputed bin index ranges for the active sample rate (clamped safely to `[1, FftSize / 2 - 1]`):
  - **Band 0 (Bass / kick):** 60–220 Hz
  - **Band 1 (Low-mid / warmth):** 220–750 Hz
  - **Band 2 (Upper-mid / vocals):** 750–2,400 Hz
  - **Band 3 (Presence / treble):** 2,400–8,000 Hz
- **Scaling & Smoothing:**
  - Computes per-band RMS magnitude across its FFT bins and applies logarithmic compression (`MathF.Log10(1f + 20f * rms)`).
  - Normalizes against a slowly decaying adaptive peak tracker (`peak = MathF.Max(framePeak, peak * 0.992f)`) with a minimum floor (`0.08f`) so quiet tracks still animate expressively while silence/background noise stays near `0` and loud mastered tracks don't peg every bar at `1.0`.
  - Smooths each band toward its target with fast attack (`0.55f`) and smooth decay (`0.22f`), clamped to `[0f, 1f]`.
- **Silence Decay:** `DecayToSilence(float factor = 0.75f)` multiplies all bands by `factor` and zeroes values `< 0.01f`.
- **Reset:** `Reset(int sampleRate)` updates bin edges and clears buffers and band levels.

### 2.3 `WasapiSpectrumSource` (`src/Isla/Audio/WasapiSpectrumSource.cs`)
Concrete `IAudioSpectrumSource` backed by `NAudio.Wasapi.WasapiLoopbackCapture`:

- Constructor takes `ErrorLog log` and starts inactive (does not open an audio stream until `SetActive(true)`).
- Uses `object lifecycleLock` for `Start` / `Stop` / `Restart` / `Dispose`, and `object bandLock` (held only for 4-float read/write + `Stopwatch.GetTimestamp()`) to coordinate the NAudio capture thread with the UI thread.
- **`SetActive(true)`:** Creates `WasapiLoopbackCapture` on the default multimedia render endpoint, configures `SpectrumAnalyzer.Reset(capture.WaveFormat.SampleRate)`, subscribes `DataAvailable`, and starts recording.
- **`SetActive(false)`:** Stops recording, unsubscribes, disposes capture, and resets analyzer bands to `0f`.
- **`Restart()`:** If currently active, tears down and re-opens capture on the new default render endpoint (invoked when `CoreAudioMixer.DefaultDeviceChanged` fires).
- **Silence timeout:** Because WASAPI loopback stops raising `DataAvailable` during true silence or OS mute, `ReadBands` checks elapsed time since the last audio packet. If `> 80 ms` have passed, it calls `analyzer.DecayToSilence()` before copying bands, so bars settle cleanly to resting dots instead of freezing.
- **Fault isolation:** Every NAudio/COM call is wrapped in `try/catch` and logged to `ErrorLog`. Missing audio devices, exclusive-mode conflicts, or unsupported formats leave `IsActive == false` and output `0f`s without throwing.

### 2.4 `AlbumAccentColor` (`src/Isla/Widgets/NowPlaying/AlbumAccentColor.cs`)
Pure static helper extracting a readable, vibrant accent color from album art:

- **`Color? TryExtract(ReadOnlySpan<byte> bgra32Pixels, int pixelCount, Color pillBackground)`** — pure pixel math (unit-testable without WPF bitmaps).
- **`Color? TryExtract(BitmapSource? bitmap, Color pillBackground)`** — converts bitmap to `Bgra32` if needed, extracts pixels once per track, and delegates to the span overload.
- **Selection algorithm:**
  1. Stride-samples up to ~400 evenly distributed pixels (ignoring transparent pixels with `A < 128`).
  2. Converts RGB → HSL (`H ∈ [0, 360)`, `S ∈ [0, 1]`, `L ∈ [0, 1]`).
  3. Ignores low-saturation (`S < 0.22`) and extreme-luminance (`L < 0.12` or `L > 0.90`) pixels, bucketing remaining vibrant pixels into 12 hue buckets (30° each) weighted by `S * S * (1 - |2L - 1|)`.
  4. If total vibrant weight is below a minimum threshold (monochrome/grayscale art), returns `null`.
  5. Computes weighted average RGB of the winning bucket, gently boosts saturation to at least `0.45` (if below) so thin `2.5 px` bars stay legible, and adjusts lightness away from `pillBackground` relative luminance until WCAG contrast ratio reaches at least `4.5:1` (clamping `L ∈ [0.15, 0.85]`).

---

## 3. ViewModel, View & App Integration

### 3.1 `NowPlayingWidgetViewModel` (`src/Isla/Widgets/NowPlaying/NowPlayingWidgetViewModel.cs`)
- Adds optional constructor dependencies (preserving full backwards compatibility with existing callers/tests):
  - `IAudioSpectrumSource? spectrumSource = null` (defaults to `NullAudioSpectrumSource.Instance`)
  - `Func<ImageSource?, Color, Brush?>? accentBrushFor = null` (defaults to `AlbumAccentColor.TryExtract` → frozen `SolidColorBrush`)
- New observable properties & methods:
  - `Brush? AccentBrush` — frozen `SolidColorBrush` extracted from `Art` against the current pill background, or `null` when no art or monochrome.
  - `bool IsVisualizerActive` — true only when both the host requested visualizer activation AND `IsPlaying == true`.
  - `void SetVisualizerActive(bool active)` — stores host eligibility, computes `effective = active && IsPlaying`, updates `IsVisualizerActive`, and calls `spectrumSource.SetActive(effective)`. Also re-evaluated inside `Apply(MediaSnapshot)` so pausing or losing the session stops capture immediately.
  - `void SetPillBackground(Color background)` — updates stored background color and recomputes `AccentBrush` if `Art` is present (handles live theme switches between dark and light presets).
  - `void ReadSpectrumBands(Span<float> destination)` — forwards to `spectrumSource.ReadBands(destination)`.

### 3.2 `NowPlayingCollapsedView` (`src/Isla/Widgets/NowPlaying/NowPlayingCollapsedView.xaml` & `.xaml.cs`)
- Keeps the existing `200×36` collapsed pill dimensions (`IslandLayout` unchanged).
- Uses a 3-column `Grid` (`Auto | * | Auto`), `VerticalAlignment="Center"`:
  - **Column 0:** `20×20` rounded `Border` (`CornerRadius="5"`, `Margin="0,0,8,0"`, `Background="{DynamicResource IslaSubtle}"`) with subtle `&#xE8D6;` (`Segoe MDL2 Assets`, `FontSize="10"`, `Opacity="0.5"`) behind `<Image Source="{Binding Art}" Stretch="UniformToFill" />`.
  - **Column 1:** `<TextBlock Text="{Binding CollapsedText}" FontSize="12" FontWeight="SemiBold" Foreground="{DynamicResource IslaForeground}" TextTrimming="CharacterEllipsis" VerticalAlignment="Center" />`.
  - **Column 2:** Fixed `Width="16" Height="14" Margin="8,0,0,0" VerticalAlignment="Center"` container with four `Border` bars (`Bar0`..`Bar3`), each `Width="2.5"`, `Height="3"`, `CornerRadius="1.25"`, `VerticalAlignment="Center"`, separated by `2 px` gaps.
  - **Bar Brush Style:** Binds `Background` to `{Binding AccentBrush}` with a `DataTrigger` on `{Binding AccentBrush}` `Value="{x:Null}"` falling back to `{DynamicResource IslaForeground}`.
- **Render Timer (`NowPlayingCollapsedView.xaml.cs`):**
  - Owns a `DispatcherTimer` with `Interval = TimeSpan.FromMilliseconds(33)` (~30 fps).
  - Runs **only** while `IsLoaded && IsVisible && vm.IsVisualizerActive`.
  - On each tick: allocates `Span<float> bands = stackalloc float[IAudioSpectrumSource.BandCount]`, calls `vm.ReadSpectrumBands(bands)`, and sets each bar's `Height = 3.0 + Math.Clamp(bands[i], 0f, 1f) * 11.0`.
  - Whenever `IsVisualizerActive` turns `false`, `IsVisible` turns `false`, `DataContext` changes, or `Unloaded` fires: stops the timer and resets all four bars to `Height = 3.0`.

### 3.3 `App.xaml.cs` Wiring
- Creates `spectrumSource = new WasapiSpectrumSource(errorLog)` and passes it to `NowPlayingWidgetViewModel`.
- Subscribes `audioMixer.DefaultDeviceChanged` to restart `spectrumSource` alongside `soundPlayer`.
- Calls `media.SetPillBackground(background)` inside `ApplySettings` whenever theme colors are applied.
- Adds `SyncMediaVisualizer()` triggered once on startup (after `ApplySettings` and `window.Show()`, in case music is already playing at launch) and on:
  - `island.StateChanged`
  - `island.PropertyChanged` (`CollapsedWidget`)
  - `media.PropertyChanged` (`IsPlaying`)
  - `hiddenForFullScreen` transitions in `StartFullScreenWatcher()`
  - `ApplySettings`
- Activation predicate:
  ```csharp
  var shouldVisualize =
      island is not null
      && media is not null
      && island.State == IslandState.Collapsed
      && ReferenceEquals(island.CollapsedWidget, media)
      && media.IsPlaying
      && !hiddenForFullScreen
      && SystemParameters.ClientAreaAnimation;
  media.SetVisualizerActive(shouldVisualize);
  ```
- In `OnExit`: calls `media?.SetVisualizerActive(false)` and `spectrumSource?.Dispose()`.

---

## 4. Error Handling & Edge Cases

| Scenario | Behavior |
|---|---|
| No default audio output device / WASAPI error / exclusive-mode app | Caught and logged to `ErrorLog`; capture stays inactive and bars rest quietly at `3 px`. |
| Track muted or silent passage | No `DataAvailable` for `> 80 ms` → `ReadBands` smoothly decays levels to `0` (`3 px` dots). |
| Headphones plugged in / output device switched | `CoreAudioMixer.DefaultDeviceChanged` calls `spectrumSource.Restart()`; capture seamlessly rebinds if active. |
| Island expanded, hidden, peeking, full-screen hidden, or preempted by Timer / AI alert | `SyncMediaVisualizer()` sets active to `false` → UI timer stops and WASAPI loopback stops & disposes immediately. |
| Windows "Animation effects" turned off | `SystemParameters.ClientAreaAnimation == false` → capture and timer never start; resting `3 px` indicator shown. |
| Track has no album art or grayscale cover | `AlbumAccentColor.TryExtract` returns `null` → bars automatically use `{DynamicResource IslaForeground}`. |
| Theme switches between Dark and Light presets | `ApplySettings` calls `media.SetPillBackground(background)` → `AccentBrush` recomputes contrast live. |

---

## 5. Testing Plan

- **`tests/Isla.Tests/SpectrumAnalyzerTests.cs`:**
  - Pure sine waves at 100 Hz, 400 Hz, 1,500 Hz, and 4,500 Hz each excite their corresponding band (0, 1, 2, 3) more strongly than the other bands.
  - Silence / zero buffers decay smoothly back to `0` via `DecayToSilence`.
  - Stereo float32 and 16-bit PCM byte-buffer paths produce matching non-zero energy.
  - Empty buffers, invalid channel counts, and `Reset` handle edge cases without throwing or producing `NaN`.
- **`tests/Isla.Tests/AlbumAccentColorTests.cs`:**
  - Saturated color blocks extract the matching hue.
  - Monochrome/gray or transparent pixel buffers return `null`.
  - Dark saturated art against `#FF0E0E0E` is lifted to meet `>= 4.5:1` WCAG contrast; bright saturated art against `#FFF2F2F2` is darkened to meet `>= 4.5:1` WCAG contrast.
- **`tests/Isla.Tests/NowPlayingWidgetViewModelTests.cs`:**
  - `SetVisualizerActive(true)` starts the fake `IAudioSpectrumSource` only while `IsPlaying == true`.
  - Pausing or clearing the session immediately deactivates `IAudioSpectrumSource` and sets `IsVisualizerActive == false`.
  - Resuming playback while host eligibility is `true` re-activates `IAudioSpectrumSource`.
  - `AccentBrush` updates when thumbnail changes, recomputes on `SetPillBackground`, and clears to `null` when the session ends or art is missing.
- **`tests/Isla.Tests/XamlHygieneTests.cs`:**
  - Full test suite runs and passes, confirming no encoding/mojibake or resource issues in updated XAML.
