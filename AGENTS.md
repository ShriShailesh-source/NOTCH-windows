# AGENTS.md — ISLAND Autonomous Engineering Guide

## Project Overview
**ISLAND** is a native Windows 11 desktop customization application inspired by Apple's Dynamic Island, built in C# and .NET 8 (`net8.0-windows10.0.22621.0`) using WPF, Win32 P/Invoke, and Windows Runtime (WinRT) APIs.

## Recovery & Continuation Protocol
At the start of every session or resumed run:
1. Read `AGENTS.md`, `PROGRESS.md`, `TASKS.md`, `ARCHITECTURE.md`, and `DECISIONS.md`.
2. Inspect the current workspace files and verify the last completed checkpoint by running `dotnet build` and `dotnet test`.
3. Continue directly from the exact `Next Action` recorded in `PROGRESS.md`.
4. Never restart from scratch or overwrite working verified code without a documented technical reason.
5. After every milestone, update `PROGRESS.md` and `TASKS.md`, run tests, and record results accurately.

## Environment & Tooling
- **Toolchain**: .NET 8 SDK installed at `%USERPROFILE%\.dotnet\dotnet.exe` (or on PATH).
- **Target Framework**: `net8.0-windows10.0.22621.0` (Application) / `net8.0-windows` (Core & Tests).
- **Key Commands**:
  - Build: `dotnet build Island.sln -c Release`
  - Test: `dotnet test Island.sln -c Release`
  - Publish (Self-Contained): `dotnet publish src/Island.App/Island.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false`

## Engineering Rules
- **No Fake Data**: Never hardcode fake songs, fake CPU/RAM/temperature readings, fake agent activity, or unverified connection badges. Keep test fixtures strictly inside `tests/`.
- **No Browser**: Do not use Electron, WebView2, or background browser processes.
- **No Unnecessary Focus Stealing**: The floating island window must use `WS_EX_NOACTIVATE` and `WS_EX_TOOLWINDOW` and `ShowActivated = false` unless user explicitly clicks an input control.
- **Vector Iconography**: Never use emoji as primary UI icons. Use crisp vector geometries (`Path`) or `Segoe Fluent Icons`.
- **Clean Architecture**: Keep WinRT/Win32 services, multi-provider agent adapters (`CodexAdapter`, `ClaudeCodeAdapter`, `AntigravityAdapter`, `ChatGPTAdapter`), models, state machine, and settings persistence in `Island.Core` (testable without UI) and UI/animations/views in `Island.App`.
- **Event-Driven & Low Idle Overhead**: Avoid tight polling loops. Use event-driven SMTC sessions, Named Pipe IPC, power notifications, and adaptive/coarse timers only when expanded or when lightweight sampling is needed.
