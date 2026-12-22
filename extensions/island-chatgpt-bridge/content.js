// ISLAND ChatGPT Local UI State Observer
// Observes ONLY UI state signals (input presence, send/stop controls, error banners).
// Never reads or transmits conversation text, prompts, assistant replies, or cookies.
(function () {
  if (window.__islandChatGptObserverLoaded) return;
  if (location.pathname && location.pathname.toLowerCase().startsWith("/codex")) return;
  window.__islandChatGptObserverLoaded = true;

  const sessionId = "browser-" + (crypto.randomUUID ? crypto.randomUUID().slice(0, 10) : Math.random().toString(36).slice(2, 12));
  let lastState = "";
  let wasGenerating = false;
  let pendingSending = false;
  let debounceTimer = null;

  function detectBrowserName() {
    const ua = navigator.userAgent || "";
    if (ua.includes("Edg/")) return "Microsoft Edge";
    if (ua.includes("Chrome/")) return "Google Chrome";
    if (ua.includes("Firefox/")) return "Firefox";
    return "Browser";
  }

  function detectUiState() {
    const errorBanner = document.querySelector('[data-testid="error-message"], .text-token-text-error');
    if (errorBanner && errorBanner.offsetParent !== null) {
      pendingSending = false;
      wasGenerating = false;
      return "error";
    }

    const stopBtn = document.querySelector('[data-testid="stop-button"], button[aria-label*="Stop streaming"], button[aria-label*="Stop generating"]');
    if (stopBtn && stopBtn.offsetParent !== null) {
      pendingSending = false;
      wasGenerating = true;
      return "generating";
    }

    if (wasGenerating) {
      wasGenerating = false;
      pendingSending = false;
      return "completed";
    }

    if (pendingSending) {
      return "sending";
    }

    const promptBox = document.querySelector('#prompt-textarea, textarea[data-id="root"], [contenteditable="true"]#prompt-textarea');
    if (promptBox) {
      const hasText = ("value" in promptBox ? promptBox.value : promptBox.textContent || "").trim().length > 0;
      if (hasText) return "composing";
    }

    return "idle";
  }

  function onSubmitIntent() {
    if (location.pathname && location.pathname.toLowerCase().startsWith("/codex")) return;
    pendingSending = true;
    emitState("sending");
    setTimeout(() => { pendingSending = false; scheduleCheck(); }, 4000);
  }

  function emitState(state) {
    if (state === lastState) return;
    lastState = state;
    try {
      chrome.runtime.sendMessage({
        type: "island_chatgpt_state",
        payload: {
          session_id: sessionId,
          state: state,
          browser: detectBrowserName(),
          sourceHost: location.hostname,
          timestampUtc: new Date().toISOString()
        }
      });
    } catch (_) {
    }
  }

  function scheduleCheck() {
    clearTimeout(debounceTimer);
    debounceTimer = setTimeout(() => emitState(detectUiState()), 140);
  }

  const observer = new MutationObserver(scheduleCheck);
  observer.observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ["disabled", "aria-label", "data-testid"] });
  document.addEventListener("input", scheduleCheck, { passive: true });
  document.addEventListener("click", (e) => {
    const btn = e.target && e.target.closest ? e.target.closest('[data-testid="send-button"], button[aria-label*="Send"]') : null;
    if (btn) onSubmitIntent();
  }, { passive: true });
  document.addEventListener("keydown", (e) => {
    if (e.key === "Enter" && !e.shiftKey && e.target && e.target.id === "prompt-textarea") onSubmitIntent();
  }, { passive: true });
  window.addEventListener("beforeunload", () => emitState("disconnected"));

  emitState(detectUiState());
})();
