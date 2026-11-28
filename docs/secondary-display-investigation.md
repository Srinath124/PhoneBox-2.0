# Secondary Display Investigation (PhoneBox-2.0)

## Approaches for genuine Windows extended display

### 1. IddCx (Indirect Display Driver) — recommended for "real monitor"
- Microsoft's API for virtual monitors. Driver runs in user-mode (IddCx 1.4+), paired with a UMDF driver.
- Registers a monitor in Windows Display Settings; windows can be moved onto it; supports hot-plug.
- Requires: driver signing (WHQL or test-signing), admin install, reboot. Test-signing needs `bcdedit /set testsigning on` + reboot (user approval required).
- Not feasible to fully implement in this environment without WDK + signing cert.

### 2. Existing open-source virtual display drivers
- **usbmmidd / usbmmid** (Amyuni): signed virtual monitor, free for personal use, limited resolutions. Could integrate as a bundled signed driver (no custom kernel code). License: free non-commercial; redistribution terms must be checked.
- **parsec-vdd** (Parsec): open-source (MIT-ish) virtual display driver, signed by Parsec. Well-maintained, supports up to 4K. Best candidate for integration.
- **IddSampleDriver** (Microsoft sample): unsigned sample, test-signing only, good reference.

### 3. User-mode streaming prototype (no driver)
- Use Windows Graphics Capture (WGC) on a chosen window/monitor + Media Foundation / NVENC encoding -> H.264 over ADB reverse tunnel -> Android MediaCodec decode.
- This is screen mirroring, NOT a real extended monitor. Clearly labeled as prototype.
- Touch: SendInput / InjectTouchInput for pointer injection (requires UIAccess or elevated agent). Touch coordinate mapping via resolution scaling.

### 4. Transport
- ADB reverse: `adb reverse tcp:8766 tcp:8766` (already used by PhoneBox). Reuse authenticated PhoneBox channel.
- USB bandwidth: ~40MB/s practical; H.264 1080p30 ~3-5Mbps, well within budget. Latency target <100ms achievable with low-latency decode.

### 5. Android side
- SurfaceView + MediaCodec (H.264) decoder, full-screen, keep screen on.
- Touch events -> scaled coords -> JSON over existing PhoneBox WebSocket.

## Decision
- Genuine monitor requires a signed virtual display driver. Best path: integrate **parsec-vdd** (signed, open source) for monitor registration, plus our own streaming/input layer on top. No custom kernel code needed.
- User-mode prototype validates streaming/decode/input without driver.

## Blockers requiring user approval
- Installing any driver (signed or not) and reboot.
- Enabling test-signing (only if using unsigned driver).
- Android System WebView update on phone (already in progress).

## Tooling gaps
- No .NET SDK or Java/Gradle installed on this PC -> cannot build agent/Android here. Need install or use CI.
