const BRIDGE_ENDPOINT = "http://127.0.0.1:47629/api/v1/downloads";
const dlApi = (typeof browser !== "undefined" && browser.downloads) ? browser.downloads : chrome.downloads;

let pollTimer = null;

function detectBrowserName() {
  const ua = navigator.userAgent || "";
  if (ua.includes("Edg/")) return "Edge";
  if (ua.includes("Firefox/")) return "Firefox";
  if (ua.includes("OPR/")) return "Opera";
  if (navigator.brave || ua.includes("Brave")) return "Brave";
  return "Chrome";
}

function safeHostname(rawUrl) {
  if (!rawUrl) return "";
  try {
    return new URL(rawUrl).hostname || "";
  } catch {
    return "";
  }
}

function normalizeItem(item, overrideState = null) {
  return {
    downloadId: String(item.id),
    filename: item.filename || "",
    browser: detectBrowserName(),
    bytesReceived: Number(item.bytesReceived || 0),
    totalBytes: (typeof item.totalBytes === "number" && item.totalBytes > 0) ? item.totalBytes : null,
    state: overrideState || item.state || "in_progress",
    paused: Boolean(item.paused),
    error: item.error || "",
    safeDomain: safeHostname(item.finalUrl || item.url || "")
  };
}

async function sendEvents(events) {
  if (!events || events.length === 0) return;
  try {
    await fetch(BRIDGE_ENDPOINT, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ events })
    });
  } catch {
    // ISLAND may not be running; silently ignore without console noise
  }
}

async function pollActiveDownloads() {
  try {
    const items = await new Promise((resolve) => {
      dlApi.search({ state: "in_progress" }, (res) => resolve(res || []));
    });
    if (items.length === 0) {
      stopPolling();
      return;
    }
    await sendEvents(items.map((x) => normalizeItem(x)));
  } catch {
    stopPolling();
  }
}

function ensurePolling() {
  if (pollTimer !== null) return;
  pollTimer = setInterval(() => {
    pollActiveDownloads();
  }, 500);
}

function stopPolling() {
  if (pollTimer !== null) {
    clearInterval(pollTimer);
    pollTimer = null;
  }
}

dlApi.onCreated.addListener((item) => {
  sendEvents([normalizeItem(item)]);
  if (item.state === "in_progress") ensurePolling();
});

dlApi.onChanged.addListener((delta) => {
  dlApi.search({ id: delta.id }, (items) => {
    if (!items || items.length === 0) return;
    const item = items[0];
    sendEvents([normalizeItem(item)]);
    if (item.state === "in_progress") {
      ensurePolling();
    } else {
      pollActiveDownloads();
    }
  });
});

dlApi.onErased.addListener((id) => {
  sendEvents([{ downloadId: String(id), filename: `download-${id}`, browser: detectBrowserName(), state: "cancelled" }]);
});
