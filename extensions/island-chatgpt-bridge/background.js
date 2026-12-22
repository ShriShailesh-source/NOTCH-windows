const ENDPOINT = "http://127.0.0.1:47629/api/v1/chatgpt";
const api = typeof browser !== "undefined" ? browser : chrome;

api.runtime.onMessage.addListener((message, _sender, sendResponse) => {
  if (!message || message.type !== "island-chatgpt-state") {
    return false;
  }

  fetch(ENDPOINT, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(message.payload)
  })
    .then((res) => sendResponse({ ok: res.ok, status: res.status }))
    .catch(() => sendResponse({ ok: false, status: 0 }));

  return true;
});
