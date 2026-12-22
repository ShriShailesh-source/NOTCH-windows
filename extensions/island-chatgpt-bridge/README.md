# ISLAND ChatGPT Activity Bridge (Optional Local Browser Extension)

Reports only UI state (`idle`, `composing`, `sending`, `generating`, `completed`, `error`, `disconnected`) from `chatgpt.com` / `chat.openai.com` to `http://127.0.0.1:47629/api/v1/chatgpt`.

## Permissions & Privacy
- **Zero cookies, history, or tab enumeration permissions** (`permissions: []`).
- **Zero prompt or assistant reply text is read or transmitted.**
- Runs strictly locally on `127.0.0.1` inside Windows. Disable anytime from **ISLAND Settings → Integrations**.

## Install (Edge / Chrome / Brave)
1. Enable **ChatGPT Browser Bridge** in **ISLAND Settings → Integrations**.
2. Open `chrome://extensions` (or `edge://extensions`) and enable **Developer mode**.
3. Click **Load unpacked** and select this `island-chatgpt-bridge` folder.
