(() => {
  const api = typeof browser !== "undefined" ? browser : chrome;
  const tabNonce = typeof crypto !== "undefined" && typeof crypto.randomUUID === "function"
    ? crypto.randomUUID().slice(0, 12)
    : Math.random().toString(36).slice(2, 14);

  let detectedBrowser = "Browser";
  let lastState = "";
  let lastSentAt = 0;
  let lastTabActive = document.visibilityState === "visible" && document.hasFocus();
  let wasGenerating = false;
  let sendingUntil = 0;
  let completedUntil = 0;
  let activeConversationKey = computeConversationKey();
  let lastSessionId = buildSessionId(activeConversationKey);

  resolveBrowserName().then((name) => {
    detectedBrowser = name;
    evaluateAndReport(true);
  });

  async function resolveBrowserName() {
    try {
      if (navigator.brave && typeof navigator.brave.isBrave === "function") {
        if (await navigator.brave.isBrave()) {
          return "Brave";
        }
      }
    } catch {
      // Ignore browser vendor API restriction
    }

    const ua = navigator.userAgent || "";
    if (ua.includes("Edg/")) return "Microsoft Edge";
    if (ua.includes("Firefox/")) return "Mozilla Firefox";
    if (ua.includes("OPR/") || ua.includes("Opera/")) return "Opera";
    if (ua.includes("Chrome/")) return "Google Chrome";
    return "Browser";
  }

  function hashPathSegment(input) {
    let h = 0x811c9dc5;
    for (let i = 0; i < input.length; i++) {
      h ^= input.charCodeAt(i);
      h = Math.imul(h, 0x01000193);
    }
    return (h >>> 0).toString(16).padStart(8, "0");
  }

  function computeConversationKey() {
    const path = (location.pathname || "/").toLowerCase();
    if (path === "/" || path === "") {
      return "new";
    }
    // Hash conversation path so multi-tab / multi-conversation sessions stay isolated without sending raw path slugs.
    return "c_" + hashPathSegment(path);
  }

  function buildSessionId(conversationKey) {
    return `chatgpt-web-${tabNonce}-${conversationKey}`;
  }

  function isCodexRoute() {
    const path = (location.pathname || "").toLowerCase();
    return path === "/codex" || path.startsWith("/codex/");
  }

  function getComposerElement() {
    return document.querySelector(
      '#prompt-textarea, [data-testid="prompt-textarea"], form div[contenteditable="true"][role="textbox"], form textarea, textarea[placeholder*="Message" i]'
    );
  }

  function isComposerNonEmpty(el) {
    if (!el) return false;
    const raw = typeof el.value === "string" ? el.value : (el.textContent || "");
    return raw.trim().length > 0;
  }

  function hasStopButton() {
    return Boolean(
      document.querySelector(
        'button[data-testid="stop-button"], button[aria-label*="Stop streaming" i], button[aria-label*="Stop generating" i], form button[aria-label*="Stop" i], [data-is-streaming="true"], [data-message-author-role="assistant"].result-streaming, [data-message-author-role="assistant"] .result-streaming'
      )
    );
  }

  function hasErrorBanner() {
    const explicit = document.querySelector(
      '[data-testid="error-message"], [data-testid="toast-error"], button[data-testid="regenerate-thread-error-button"], main .text-token-text-error'
    );
    if (explicit) return true;

    const alerts = document.querySelectorAll('main [role="alert"]:not([aria-hidden="true"])');
    for (const alert of alerts) {
      if (alert && alert.offsetParent !== null) {
        return true;
      }
    }
    return false;
  }

  function computeState() {
    const now = Date.now();
    if (hasStopButton()) {
      wasGenerating = true;
      sendingUntil = 0;
      completedUntil = 0;
      return "generating";
    }

    if (wasGenerating) {
      wasGenerating = false;
      sendingUntil = 0;
      if (hasErrorBanner()) {
        completedUntil = 0;
        return "error";
      }
      completedUntil = now + 12000;
      return "completed";
    }

    if (now < sendingUntil) {
      return "sending";
    }

    const composer = getComposerElement();
    if (isComposerNonEmpty(composer)) {
      completedUntil = 0;
      return "composing";
    }

    if (hasErrorBanner()) {
      return "error";
    }

    if (now < completedUntil) {
      return "completed";
    }

    return "idle";
  }

  function sendPayload(payload) {
    try {
      api.runtime.sendMessage({ type: "island-chatgpt-state", payload }, () => {
        void api.runtime.lastError;
      });
    } catch {
      // Extension context may be reloading
    }
  }

  function reportTransition(sessionId, conversationKey, state, tabActive) {
    sendPayload({
      provider: "chatgpt",
      source: "browser-extension",
      session_id: sessionId,
      conversation_key: conversationKey,
      state,
      browser: detectedBrowser,
      origin: location.origin,
      tab_active: Boolean(tabActive),
      timestamp: new Date().toISOString()
    });
  }

  function evaluateAndReport(force = false) {
    if (isCodexRoute()) {
      return;
    }

    const nextConvKey = computeConversationKey();
    const nextSessionId = buildSessionId(nextConvKey);
    const tabActive = document.visibilityState === "visible" && document.hasFocus();

    if (nextSessionId !== lastSessionId) {
      // Do not erase completed conversation history; settle only an unfinished composing/sending turn on the previous route.
      if (lastState === "composing" || lastState === "sending") {
        reportTransition(lastSessionId, activeConversationKey, "idle", false);
      }
      activeConversationKey = nextConvKey;
      lastSessionId = nextSessionId;
      wasGenerating = false;
      sendingUntil = 0;
      completedUntil = 0;
      lastState = "";
      force = true;
    }

    const state = computeState();
    const now = Date.now();
    const activeHeartbeat = (state === "generating" || state === "sending") && (now - lastSentAt > 12000);
    if (!force && state === lastState && tabActive === lastTabActive && !activeHeartbeat && (now - lastSentAt < 25000)) {
      return;
    }

    lastState = state;
    lastTabActive = tabActive;
    lastSentAt = now;

    reportTransition(lastSessionId, activeConversationKey, state, tabActive);
  }

  function triggerSendingWindow() {
    if (isCodexRoute()) return;
    sendingUntil = Date.now() + 4500;
    completedUntil = 0;
    evaluateAndReport(true);
  }

  // A streaming reply changes the page many times a second; checking four times is enough.
  let checkPending = false;
  const observer = new MutationObserver(() => {
    if (checkPending) return;
    checkPending = true;
    setTimeout(() => {
      checkPending = false;
      evaluateAndReport(false);
    }, 250);
  });
  observer.observe(document.documentElement, {
    childList: true,
    subtree: true,
    attributes: true,
    attributeFilter: ["data-testid", "data-is-streaming", "aria-label", "class", "disabled"]
  });

  document.addEventListener("input", () => evaluateAndReport(false), true);

  document.addEventListener(
    "keydown",
    (e) => {
      if (e.key !== "Enter" || e.shiftKey || e.isComposing) return;
      const target = e.target;
      if (!(target instanceof Element)) return;
      const composer = target.closest(
        '#prompt-textarea, [data-testid="prompt-textarea"], [contenteditable="true"][role="textbox"], form textarea, textarea[placeholder*="Message" i]'
      );
      if (composer && isComposerNonEmpty(composer)) {
        triggerSendingWindow();
      }
    },
    true
  );

  document.addEventListener(
    "click",
    (e) => {
      const target = e.target;
      if (!(target instanceof Element)) return;
      if (target.closest('button[data-testid="send-button"], button[aria-label*="Send" i], form button[type="submit"]')) {
        triggerSendingWindow();
      }
    },
    true
  );

  document.addEventListener(
    "submit",
    (e) => {
      const target = e.target;
      if (target instanceof HTMLFormElement) {
        triggerSendingWindow();
      }
    },
    true
  );

  document.addEventListener("visibilitychange", () => evaluateAndReport(true));
  window.addEventListener("focus", () => evaluateAndReport(true));
  window.addEventListener("blur", () => evaluateAndReport(true));
  window.addEventListener("popstate", () => evaluateAndReport(true));

  try {
    const origPushState = history.pushState;
    history.pushState = function (...args) {
      const res = origPushState.apply(this, args);
      queueMicrotask(() => evaluateAndReport(true));
      return res;
    };
    const origReplaceState = history.replaceState;
    history.replaceState = function (...args) {
      const res = origReplaceState.apply(this, args);
      queueMicrotask(() => evaluateAndReport(false));
      return res;
    };
  } catch {
    // Ignore read-only history wrapper edge cases
  }

  window.addEventListener("pagehide", () => {
    if (isCodexRoute()) return;
    reportTransition(lastSessionId, activeConversationKey, "disconnected", false);
  });

  setInterval(() => evaluateAndReport(false), 4000);
  evaluateAndReport(true);
})();
