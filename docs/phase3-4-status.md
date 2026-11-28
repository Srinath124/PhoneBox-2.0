# Phase 3/4 Prototype & Status

## Phase 3 user-mode prototype (scaffolded)
- `prototype/stream_server.py`: GDI-based primary-monitor capture -> raw RGB frames over TCP (prototype; not encoded, not a real monitor).
- `prototype/touch_mapper.py`: maps touch coords (0..1) to virtual display pixel space with orientation support.

## Not yet implemented
- H.264 encoding (needs ffmpeg/NVENC or Media Foundation).
- Android decoder client.
- ADB reverse tunnel wiring (reuse PhoneBox's existing channel).
- Pointer injection (SendInput/InjectTouchInput) — needs elevated agent.
- Real extended monitor (requires signed virtual display driver: parsec-vdd).

## Phase 4 blockers
- No .NET SDK / Java / Gradle on this PC -> cannot build agent or APK here.
- No signed virtual display driver installed -> cannot register a real monitor.
- Android System WebView too old on J7 (Android 6.0.1) -> PhoneBox panel won't render until WebView updated.

## Clearly labeled
The prototype streams a captured screen; it is NOT a genuine Windows extended monitor.
