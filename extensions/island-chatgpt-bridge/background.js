// Relays local UI-state signals exclusively to 127.0.0.1:47629 (ISLAND Loopback Bridge).
const BRIDGE_URL = "http://127.0.0.1:47629/api/v1/chatgpt";

chrome.runtime.onMessage.addListener((msg) => {
  if (!msg || msg.type !== "island_chatgpt_state" || !msg.payload) return;

  fetch(BRIDGE_URL, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(msg.payload)
  }).catch(() => {
    // Silent backoff when ISLAND or its optional bridge is paused/disabled.
  });
});
