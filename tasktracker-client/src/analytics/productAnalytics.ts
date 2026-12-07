import axiosClient from "../api/axiosClient";

export type ProductAnalyticsEventType =
  | "page_view"
  | "page_exit"
  | "route_transition"
  | "navigation_source"
  | "session_started"
  | "session_ended"
  | "session_duration"
  | "feature_opened"
  | "feature_used"
  | "feature_abandoned"
  | "navigation_completed"
  | "form_started"
  | "form_abandoned"
  | "form_submitted"
  | "search_performed"
  | "search_results_returned"
  | "search_no_results"
  | "frontend_error"
  | "client_error"
  | "page_performance";

export type ProductAnalyticsEventInput = {
  eventId: string;
  stream: "product_analytics";
  eventType: ProductAnalyticsEventType;
  schemaVersion: "pa-1.0";
  occurredAtUtc: string;
  source: "web_client";
  sessionId: string;
  properties: Record<string, string | null>;
};

const SCHEMA_VERSION = "pa-1.0";
const MAX_BATCH = 25;
const DEDUP_WINDOW_MS = 1200;
const MAX_PERF_MS = 600_000;

let consentGranted = false;
let currentSessionId = "";
let sessionEndedForId = "";
let queue: ProductAnalyticsEventInput[] = [];
let flushTimer: ReturnType<typeof setTimeout> | null = null;
let lastPageViewKey = "";
let lastPageViewAt = 0;
let lastPerfKey = "";
let lastPerfAt = 0;

export function sanitizeRoutePath(rawRoute: string): string {
  const trimmed = (rawRoute || "/").trim();
  const withoutQueryOrHash = trimmed.split(/[?#]/, 1)[0] || "/";
  return (withoutQueryOrHash.startsWith("/") ? withoutQueryOrHash : `/${withoutQueryOrHash}`).slice(0, 128);
}

function nextId(): string {
  if (typeof crypto !== "undefined" && typeof crypto.randomUUID === "function") {
    return crypto.randomUUID();
  }
  return "xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx".replace(/[xy]/g, (c) => {
    const r = (Math.random() * 16) | 0;
    const v = c === "x" ? r : (r & 0x3) | 0x8;
    return v.toString(16);
  });
}

function ensureSession(): string {
  if (!currentSessionId) {
    currentSessionId = nextId();
  }
  return currentSessionId;
}

export function setProductAnalyticsConsent(granted: boolean): void {
  const wasGranted = consentGranted;
  consentGranted = granted;
  if (!granted) {
    queue = [];
    if (flushTimer) {
      clearTimeout(flushTimer);
      flushTimer = null;
    }
    return;
  }
  if (!wasGranted && granted) {
    ensureSession();
    enqueue("session_started", {});
  }
}

export function setProductAnalyticsSessionId(sessionId: string | null | undefined): void {
  const normalized = typeof sessionId === "string" ? sessionId.trim() : "";
  if (normalized && normalized !== currentSessionId) {
    currentSessionId = normalized;
    sessionEndedForId = "";
  }
}

export function clearProductAnalyticsSession(): void {
  queue = [];
  currentSessionId = "";
  sessionEndedForId = "";
  if (flushTimer) {
    clearTimeout(flushTimer);
    flushTimer = null;
  }
}

export function getProductAnalyticsConsent(): boolean {
  return consentGranted;
}

export function resetProductAnalyticsForTests(): void {
  consentGranted = false;
  currentSessionId = "";
  sessionEndedForId = "";
  queue = [];
  lastPageViewKey = "";
  lastPageViewAt = 0;
  lastPerfKey = "";
  lastPerfAt = 0;
  if (flushTimer) {
    clearTimeout(flushTimer);
    flushTimer = null;
  }
}

export function enqueue(
  eventType: ProductAnalyticsEventType,
  properties: Record<string, string | null> = {}
): void {
  if (!consentGranted) return;

  if (eventType === "page_view") {
    const route = properties.route ?? "";
    const now = Date.now();
    // Guard against React StrictMode double-mount and immediate duplicate renders
    if (route === lastPageViewKey && now - lastPageViewAt < DEDUP_WINDOW_MS) {
      return;
    }
    lastPageViewKey = route;
    lastPageViewAt = now;
  }

  queue.push({
    eventId: nextId(),
    stream: "product_analytics",
    eventType,
    schemaVersion: SCHEMA_VERSION,
    occurredAtUtc: new Date().toISOString(),
    source: "web_client",
    sessionId: ensureSession(),
    properties,
  });

  if (queue.length >= MAX_BATCH) {
    void flushProductAnalytics();
  } else if (!flushTimer) {
    flushTimer = setTimeout(() => {
      flushTimer = null;
      void flushProductAnalytics();
    }, 1500);
  }
}

export async function flushProductAnalytics(): Promise<void> {
  if (flushTimer) {
    clearTimeout(flushTimer);
    flushTimer = null;
  }
  if (!consentGranted || queue.length === 0) return;

  const batch = queue.splice(0, MAX_BATCH);
  try {
    await axiosClient.post("/ProductAnalytics/events", { events: batch });
  } catch {
    // Fail safely: never surface telemetry network errors to the user
  }
}

export function flushProductAnalyticsKeepalive(accessToken?: string | null): void {
  if (flushTimer) {
    clearTimeout(flushTimer);
    flushTimer = null;
  }
  if (!consentGranted || queue.length === 0 || !accessToken || typeof fetch !== "function") {
    return;
  }
  while (queue.length > 0) {
    const batch = queue.splice(0, MAX_BATCH);
    try {
      void fetch("/api/ProductAnalytics/events", {
        method: "POST",
        keepalive: true,
        headers: {
          "Content-Type": "application/json",
          Authorization: `Bearer ${accessToken}`,
        },
        body: JSON.stringify({ events: batch }),
      }).catch(() => {
        // Fail safely: never surface telemetry network errors to the user
      });
    } catch {
      // Fail safely
    }
  }
}

export function trackPageView(route: string, previousRoute?: string): void {
  enqueue("page_view", {
    route: sanitizeRoutePath(route),
    ...(previousRoute ? { previousRoute: sanitizeRoutePath(previousRoute) } : {}),
  });
}

export function trackPageExit(route: string, durationMs: number): void {
  enqueue("page_exit", {
    route: sanitizeRoutePath(route),
    durationMs: String(Math.max(0, Math.round(durationMs))),
  });
}

export function trackRouteTransition(
  route: string,
  previousRoute: string,
  navigationSource: string
): void {
  enqueue("route_transition", {
    route: sanitizeRoutePath(route),
    previousRoute: sanitizeRoutePath(previousRoute),
    navigationSource: navigationSource.slice(0, 64),
  });
}

export function trackNavigationSource(route: string, navigationSource: string): void {
  enqueue("navigation_source", {
    route: sanitizeRoutePath(route),
    navigationSource: navigationSource.slice(0, 64),
  });
}

export function trackSessionDuration(durationMs: number): void {
  const sec = Math.max(0, Math.round(durationMs / 1000));
  const bucket = sec < 30 ? "<30s" : sec < 300 ? "30s-5m" : sec < 1800 ? "5m-30m" : "30m+";
  enqueue("session_duration", {
    durationMs: String(Math.max(0, Math.round(durationMs))),
    durationBucket: bucket,
  });
}

export function trackFeatureOpened(feature: string): void {
  enqueue("feature_opened", { feature: feature.slice(0, 128) });
}

export function trackFeatureUsed(feature: string): void {
  enqueue("feature_used", { feature: feature.slice(0, 128) });
}

export function trackFeatureAbandoned(feature: string): void {
  enqueue("feature_abandoned", { feature: feature.slice(0, 128) });
}

export function trackFormLifecycle(
  phase: "form_started" | "form_abandoned" | "form_submitted",
  formName: string
): void {
  enqueue(phase, { formName: formName.slice(0, 128) });
}

export function trackSearch(searchScope: string, resultCount: number): void {
  trackSearchResults(searchScope, resultCount);
}

export function trackSearchResults(searchCategory: string, resultCount: number): void {
  const safeCount = Math.max(0, Math.round(resultCount));
  const bucket =
    safeCount === 0 ? "0" : safeCount <= 5 ? "1-5" : safeCount <= 20 ? "6-20" : "20+";
  const props = {
    searchCategory: searchCategory.slice(0, 64),
    resultCount: String(safeCount),
    resultCountBucket: bucket,
  };
  enqueue("search_performed", props);
  enqueue(safeCount === 0 ? "search_no_results" : "search_results_returned", props);
}

export function trackFrontendError(errorCode: string, route: string): void {
  enqueue("frontend_error", {
    errorCode: errorCode.slice(0, 64),
    route: sanitizeRoutePath(route),
  });
}

export function trackClientError(errorCategory: string, route: string): void {
  enqueue("client_error", {
    errorCategory: errorCategory.slice(0, 64),
    route: sanitizeRoutePath(route),
  });
}

export function trackPagePerformance(
  route: string,
  loadTimeMs: number,
  ttfbMs?: number,
  navigationSource?: string
): void {
  if (!Number.isFinite(loadTimeMs) || loadTimeMs <= 0) return;

  const safeRoute = sanitizeRoutePath(route);
  const safeSource = navigationSource ? navigationSource.slice(0, 64) : "initial_load";
  const dedupKey = `${safeSource}:${safeRoute}`;
  const now = Date.now();
  if (dedupKey === lastPerfKey && now - lastPerfAt < DEDUP_WINDOW_MS) {
    return;
  }
  lastPerfKey = dedupKey;
  lastPerfAt = now;

  const safeLoad = Math.min(MAX_PERF_MS, Math.max(1, Math.round(loadTimeMs)));
  const safeTtfb =
    typeof ttfbMs === "number" && Number.isFinite(ttfbMs) && ttfbMs >= 0
      ? Math.min(MAX_PERF_MS, Math.round(ttfbMs))
      : undefined;

  enqueue("page_performance", {
    route: safeRoute,
    loadTimeMs: String(safeLoad),
    ...(safeTtfb !== undefined ? { ttfbMs: String(safeTtfb) } : {}),
    ...(navigationSource ? { navigationSource: safeSource } : {}),
  });
}

export function measureInitialNavigationPerformance(): { loadTimeMs: number; ttfbMs?: number } | null {
  if (typeof performance === "undefined") return null;

  let nav: PerformanceNavigationTiming | undefined;
  if (typeof performance.getEntriesByType === "function") {
    const entries = performance.getEntriesByType("navigation");
    nav = entries?.[0] as PerformanceNavigationTiming | undefined;
  }

  let rawLoad = 0;
  if (nav) {
    if (typeof nav.loadEventEnd === "number" && nav.loadEventEnd > 0) {
      rawLoad = nav.loadEventEnd - (nav.startTime || 0);
    } else if (typeof nav.domContentLoadedEventEnd === "number" && nav.domContentLoadedEventEnd > 0) {
      rawLoad = nav.domContentLoadedEventEnd - (nav.startTime || 0);
    } else if (typeof nav.duration === "number" && nav.duration > 0) {
      rawLoad = nav.duration;
    }
  }

  if ((!Number.isFinite(rawLoad) || rawLoad <= 0) && typeof performance.now === "function") {
    const isComplete = typeof document === "undefined" || document.readyState === "complete";
    if (!isComplete) return null;
    rawLoad = performance.now();
  }

  if (!Number.isFinite(rawLoad) || rawLoad <= 0) return null;

  const ttfbMs =
    nav && typeof nav.responseStart === "number" && nav.responseStart > 0
      ? Math.max(0, nav.responseStart - (nav.requestStart > 0 ? nav.requestStart : nav.startTime || 0))
      : undefined;

  return {
    loadTimeMs: Math.min(MAX_PERF_MS, Math.max(1, Math.round(rawLoad))),
    ...(ttfbMs !== undefined && Number.isFinite(ttfbMs)
      ? { ttfbMs: Math.min(MAX_PERF_MS, Math.round(ttfbMs)) }
      : {}),
  };
}

export async function endProductAnalyticsSession(outcome = "explicit_logout"): Promise<void> {
  if (!consentGranted || !currentSessionId || sessionEndedForId === currentSessionId) return;
  sessionEndedForId = currentSessionId;
  enqueue("session_ended", { outcome: outcome.slice(0, 64) });
  await flushProductAnalytics();
  currentSessionId = "";
}
