# NOTCH for Windows (ISLAND)

A Dynamic Island for Windows 11. A small black pill sits at the top of your screen, shows what is happening, and opens into more when you hover over it.

![Claude starts working, the pill tucks away, a small pet swings along the top of the screen, then the pet drops down waving a DONE sign](docs/images/pet-and-done-sign.png)

Built with C#, .NET 8 and WPF. No Electron, WebView or background browser.

## What it does

**On the pill**
- Music, timers, downloads and file copies as they happen; long text scrolls
- A second bubble when two things run at once, such as music and a timer
- A date card when you first hover, then the full panel
- Scroll to change the volume; swipe sideways to skip songs
- A small pet that peeks out from underneath. It looks up when you come near and turns orange when an agent needs you

**While an AI agent works**
- The pill shows for 4 seconds, then tucks away at the top of the screen. Point at the top to see it again
- Meanwhile a half-size pet swings hand over hand along the top edge. Clicks go straight through it
- When it finishes, the pet drops down and waves a green **DONE** sign for a few seconds. With the pet off, a split-flap board flips to **CLAUDE DONE** instead
- When it is waiting for you, the board says **CLAUDE NEEDS YOU** and stays until you deal with it. Click it to go to that agent's terminal or app, or point at it and press the ✕ to put it away. When Claude in a terminal asks for permission, you can press Allow or Deny right there. If you are already in that terminal, you only get a small orange dot. Come back after a break and one message sums up what your agents finished. Codex, Antigravity and ChatGPT get their own
- Timers have a board too: **TIME'S UP**

Prefer the pill to stay, or no pet? Both are switches in Settings > Behaviour.

**Pop-ups**
- Charging, headphones connected, volume and brightness
- Screenshots, with Copy, Delete and drag-out
- A Join button when a meeting with a link starts
- A dot when the microphone is muted

**Panels**
- **Home**, in six styles: Default, Record deck, Dot matrix, Titanium, Studio and Stealth. The palette button shows them all side by side
- **Now Playing**: album art, scrub bar and volume
- **Agents**: what Claude Code and Codex are doing, with alerts when they are done or waiting
- **Companion**: weather, daily briefing, tasks, notes, reminders, world clocks and stopwatch
- **Calendar**: your own events, plus Windows calendar events (read-only)
- **Control Centre**: audio mixer, network and Windows quick settings
- **Command Centre** (`Ctrl+Alt+Space`, or pick another shortcut in Settings): app launcher and quick commands
- **Mini Tools** and a **File Drop** shelf

<img src="docs/images/agents.png" width="480" alt="The Agents panel with sample tasks from Antigravity and Codex">

It stays out of the way of other windows when idle, and shows nothing at all while a video, game or other app is full screen.

## Install (testers)

Windows 11, 64-bit. No developer tools needed.

1. Download `ISLAND-beta.zip` from [Releases](https://github.com/ShriShailesh-source/NOTCH-windows/releases/latest).
2. Right-click it, choose **Extract All**, and open the folder.
3. Double-click `Install.bat`.

The app is not code-signed, so Windows may warn you. Choose **More info > Run anyway** only if you got the zip from the link above.

**Update it:** ISLAND tells you when a new version is out. Click the alert, or go to Settings > Behaviour > Version, and it downloads, installs and restarts itself. Version 9.0.2 and older can't do this, so install the next one by hand.

**Remove it:** Windows Settings > Apps > Installed apps > ISLAND > Uninstall. Your settings and notes stay in `%LocalAppData%\ISLAND`; delete that folder to remove them too.

**Report a problem:** open an [issue](https://github.com/ShriShailesh-source/NOTCH-windows/issues) and say what you did and what happened.

## Build from source

You need Windows 11 and the .NET 8 SDK. In PowerShell, from the repository folder:

```powershell
dotnet publish src\Island.App\Island.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o dist\ISLAND-win-x64\app
dotnet publish src\Island.Bridge\Island.Bridge.csproj -c Release -r win-x64 --self-contained true -o dist\ISLAND-win-x64\app
Copy-Item installer\* dist\ISLAND-win-x64\
powershell -ExecutionPolicy Bypass -File dist\ISLAND-win-x64\Install-ISLAND.ps1 -LaunchAfterInstall
```

It installs to `%LocalAppData%\Programs\ISLAND`. `Uninstall-ISLAND.ps1` removes it. `tools\Make-Release.ps1` builds the zip for testers.

## Agent support

`ISLAND-Bridge.exe` passes hook events from Claude Code, Codex and Google Antigravity to the island. An optional browser extension in [`extensions/island-chatgpt-bridge`](extensions/island-chatgpt-bridge/) reports whether ChatGPT is generating, without reading your prompts or cookies.

## Privacy

Your data stays on your PC, including an activity history (recent downloads, builds and AI agent tasks, with the commands they run). It is off until you turn it on in the welcome tour or in Settings, where you can also clear it. The app goes online for weather (Open-Meteo, for the city you type in) and currency rates (open.er-api.com), makes a tiny check with Cloudflare (or Google, if that gets no answer) while the Network tab is open to see whether the internet works, and asks GitHub about once a day whether there is a new version. Settings > Behaviour > Look for updates turns that last one off. Clipboard preview is off until you turn it on. Screenshot pop-ups can be turned off with notifications in Settings.

## Testing

```powershell
dotnet test tests\Island.Tests\Island.Tests.csproj -c Release
```

To save pictures of the screens and run the click-through self-test:

```powershell
& "$env:LOCALAPPDATA\Programs\ISLAND\ISLAND.exe" --qa-render "$env:USERPROFILE\Downloads\island-shots"
```

## Licence

[MIT](LICENSE). The fonts Inter and Doto have their own licence (SIL OFL), kept next to them in `src/Island.App/Fonts`.
