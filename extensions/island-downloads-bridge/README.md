# ISLAND Downloads Bridge (Optional WebExtension)

Reports real-time download progress (`bytesReceived`, `totalBytes` exact percentage, `paused`, `completed`, `cancelled`, `interrupted`, and safe domain hostname) over local loopback (`http://127.0.0.1:47629/api/v1/downloads`) so Chromium (Chrome, Edge, Brave) and Firefox downloads show exact percentages and pause states immediately on NOTCH / ISLAND.

## Privacy Guarantees
- Requests **only** `"downloads"` and `"http://127.0.0.1/*"` (no tab access, no cookies, no page scripts, no full download URLs — only `URL.hostname` is forwarded locally).
- Completely optional: without this extension, ISLAND automatically monitors downloads using Windows `FileSystemWatcher`, Win32 Restart Manager PID attribution, and Windows BITS COM.

## Loading in Chrome / Edge / Brave
1. Open `chrome://extensions` (or `edge://extensions` / `brave://extensions`).
2. Enable **Developer mode**.
3. Click **Load unpacked** and select `extensions\island-downloads-bridge` (or `app\extensions\island-downloads-bridge`).

## Loading Temporarily in Firefox
1. Copy `manifest.firefox.json` over `manifest.json` in a copy of this folder, open `about:debugging#/runtime/this-firefox`, click **Load Temporary Add-on...**, and select `manifest.json`.
