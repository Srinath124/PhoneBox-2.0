# AGENTS.md — PhoneBox 2.0

## Project
PhoneBox 2.0: turn an Android phone into a real Windows extended secondary touchscreen display via the existing PhoneBox app.

## Permanent engineering rules

1. Extend the existing PhoneBox application. Never create a separate replacement application.
2. Preserve all existing dashboard, widgets, authentication and ADB functionality.
3. Work only on `feature/secondary-display` unless explicitly instructed otherwise.
4. Never claim a feature works just because source code was added.
5. Distinguish implemented, unverified, and working functionality in every report.
6. No downloads, installations, SDK installations, driver installations, security-setting changes or reboots without explicit approval.
7. Do not run builds or tests until explicitly authorized.
8. Show commands and operations visibly. Never perform hidden background operations.
9. Never invent Windows driver IOCTL codes or undocumented protocols. Verify against authoritative driver documentation.
10. A real extended display must be registered by Windows as a separate monitor.
11. Touch input must travel from Android to Windows and produce actual Windows input events.
12. Handle socket framing, authentication, reconnection, cancellation, resource disposal and errors properly.
13. Never use 127.0.0.1 for phone-to-PC communication unless ADB reverse forwarding is explicitly configured.
14. Before implementing anything, inspect the existing architecture and avoid duplicate components.
15. Make small, focused commits with accurate commit messages.

## Current priority
Finish and connect the complete display streaming and touch-input pipeline before adding features.

## After every task, report
- Files changed
- What is actually implemented
- What remains incomplete
- Known bugs
- Whether builds/tests were run
- Commit hash
