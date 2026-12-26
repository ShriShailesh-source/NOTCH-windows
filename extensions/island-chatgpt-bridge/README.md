# ISLAND ChatGPT Browser Activity Bridge

Lightweight Manifest V3 extension that observes high-level ChatGPT Web UI state on `https://chatgpt.com` and `https://chat.openai.com` and sends anonymous status updates to ISLAND's loopback bridge (`http://127.0.0.1:47629/api/v1/chatgpt`).

## Privacy & Isolation Guarantees

- **No prompt or conversation text is read or transmitted.** Only lifecycle state (`idle`, `composing`, `sending`, `generating`, `completed`, `error`, `disconnected`), browser name, tab focus (`tab_active`), timestamp, and a one-way hashed per-tab conversation key are sent.
- **No cookies, tokens, or credentials** are accessed.
- **Strict Codex exclusion**: `/codex` routes are ignored so OpenAI Codex tasks are never mixed with ChatGPT web sessions.
- **Zero fabricated percentages**: ChatGPT web tasks display live activity state without synthetic progress percentages or ETAs.

## Installation — Google Chrome / Microsoft Edge / Brave

1. Open ISLAND **Settings -> Integrations** and click **Enable Browser Bridge** under ChatGPT; it is off by default (listening on `http://127.0.0.1:47629`).
2. Open your browser extensions page:
   - **Chrome**: `chrome://extensions`
   - **Edge**: `edge://extensions`
   - **Brave**: `brave://extensions`
3. Enable **Developer mode**.
4. Click **Load unpacked** and select this folder:
   `extensions/island-chatgpt-bridge` (or `<InstallDir>\app\extensions\island-chatgpt-bridge` from the installed app).
5. Open or reload `https://chatgpt.com` (or `https://chat.openai.com`).

## Installation — Mozilla Firefox

Firefox uses Gecko Manifest V3 `background.scripts` + `browser_specific_settings.gecko`:

1. Temporarily back up `manifest.json` (or copy the folder) and rename `manifest.firefox.json` to `manifest.json`.
2. Open `about:debugging#/runtime/this-firefox`.
3. Click **Load Temporary Add-on...** and select the Firefox `manifest.json`.
4. Note: Firefox temporary add-ons unload when Firefox closes unless packaged/signed locally for persistent install.
