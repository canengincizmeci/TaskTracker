import axios from "axios";
import {
  clearAuthTokens,
  getAccessToken,
  getAccessTokenExpiration,
  getAuthGeneration,
  saveAuthTokens,
  startAuthSession,
} from "./authStorage";
import { isTokenExpired } from "./jwtHelper";

const CHANNEL_NAME = "tasktracker-auth";
const STORAGE_EVENT_KEY = "tasktracker:auth:event";
const LOCK_NAME = "tasktracker-auth-refresh";
const TAB_ID = typeof crypto !== "undefined" && typeof crypto.randomUUID === "function"
  ? crypto.randomUUID()
  : `tab-${Math.random().toString(36).slice(2)}`;

type CrossTabMessage =
  | { type: "REQUEST_TOKEN"; requestId: string; tabId: string }
  | { type: "TOKEN_RESPONSE"; requestId: string; accessToken: string; expiration: string; tabId: string }
  | { type: "TOKEN_UPDATED"; accessToken: string; expiration: string; tabId: string }
  | { type: "LOGIN"; accessToken: string; expiration: string; tabId: string }
  | { type: "LOGOUT"; tabId: string };

type RefreshResponse = {
  data: {
    accessToken: string;
    accessTokenExpiration: string;
    refreshToken?: string;
  };
};

let pendingRefresh: { generation: number; promise: Promise<string> } | undefined;
let channel: BroadcastChannel | null = null;
let initialized = false;
const tokenWaiters = new Map<string, (token: { accessToken: string; expiration: string }) => void>();

function getApiBaseUrl() {
  return import.meta.env.VITE_API_BASE_URL ?? "/api";
}

function getChannel(): BroadcastChannel | null {
  if (typeof BroadcastChannel === "undefined") return null;
  if (!channel) {
    channel = new BroadcastChannel(CHANNEL_NAME);
  }
  return channel;
}

function postCrossTabMessage(message: CrossTabMessage) {
  try {
    getChannel()?.postMessage(message);
  } catch {
    // Ignore closed channel or restricted environment errors.
  }
}

function writeStorageEvent(type: "LOGOUT" | "SESSION_REFRESHED") {
  try {
    if (typeof localStorage === "undefined") return;
    localStorage.setItem(
      STORAGE_EVENT_KEY,
      JSON.stringify({ type, at: Date.now(), tabId: TAB_ID })
    );
  } catch {
    // Ignore storage access errors in restricted contexts.
  }
}

function hasValidToken(token: string | null): token is string {
  return Boolean(token && !isTokenExpired(token));
}

function handleCrossTabMessage(message: CrossTabMessage) {
  if (!message || message.tabId === TAB_ID) return;

  switch (message.type) {
    case "REQUEST_TOKEN": {
      const token = getAccessToken();
      const expiration = getAccessTokenExpiration();
      if (hasValidToken(token) && expiration) {
        postCrossTabMessage({
          type: "TOKEN_RESPONSE",
          requestId: message.requestId,
          accessToken: token,
          expiration,
          tabId: TAB_ID,
        });
      }
      break;
    }
    case "TOKEN_RESPONSE": {
      const waiter = tokenWaiters.get(message.requestId);
      if (waiter && hasValidToken(message.accessToken)) {
        tokenWaiters.delete(message.requestId);
        waiter({ accessToken: message.accessToken, expiration: message.expiration });
      }
      break;
    }
    case "TOKEN_UPDATED": {
      if (hasValidToken(message.accessToken)) {
        saveAuthTokens(message.accessToken, message.expiration);
      }
      break;
    }
    case "LOGIN": {
      if (hasValidToken(message.accessToken)) {
        startAuthSession(message.accessToken, message.expiration);
      }
      break;
    }
    case "LOGOUT": {
      clearAuthTokens();
      break;
    }
  }
}

export function initCrossTabAuthSync(): () => void {
  if (initialized) return () => {};
  initialized = true;

  const ch = getChannel();
  const onMessage = (event: MessageEvent<CrossTabMessage>) => {
    handleCrossTabMessage(event.data);
  };
  ch?.addEventListener("message", onMessage);

  const onStorage = (event: StorageEvent) => {
    if (event.key !== STORAGE_EVENT_KEY || !event.newValue) return;
    try {
      const payload = JSON.parse(event.newValue) as { type?: string; tabId?: string };
      if (payload.tabId === TAB_ID) return;
      if (payload.type === "LOGOUT") {
        clearAuthTokens();
      }
    } catch {
      // Ignore malformed storage events.
    }
  };
  if (typeof window !== "undefined" && typeof window.addEventListener === "function") {
    window.addEventListener("storage", onStorage);
  }

  return () => {
    ch?.removeEventListener("message", onMessage);
    if (typeof window !== "undefined" && typeof window.removeEventListener === "function") {
      window.removeEventListener("storage", onStorage);
    }
    initialized = false;
  };
}

function requestTokenFromOtherTabs(timeoutMs = 120): Promise<{ accessToken: string; expiration: string } | null> {
  const ch = getChannel();
  if (!ch) return Promise.resolve(null);

  initCrossTabAuthSync();
  const requestId = `${TAB_ID}-${Date.now()}-${Math.random().toString(36).slice(2)}`;
  return new Promise((resolve) => {
    const timer = setTimeout(() => {
      tokenWaiters.delete(requestId);
      resolve(null);
    }, timeoutMs);

    tokenWaiters.set(requestId, (payload) => {
      clearTimeout(timer);
      resolve(payload);
    });

    postCrossTabMessage({
      type: "REQUEST_TOKEN",
      requestId,
      tabId: TAB_ID,
    });
  });
}

async function withCrossTabRefreshLock<T>(work: () => Promise<T>): Promise<T> {
  const locks = typeof navigator !== "undefined" ? navigator.locks : undefined;
  if (locks && typeof locks.request === "function") {
    return locks.request(LOCK_NAME, work);
  }
  return work();
}

export function refreshAuthSession(generation = getAuthGeneration()): Promise<string> {
  if (pendingRefresh?.generation === generation) {
    return pendingRefresh.promise;
  }

  const previousToken = getAccessToken();

  const promise = withCrossTabRefreshLock(async () => {
    if (getAuthGeneration() !== generation) {
      throw new axios.CanceledError("The session changed.");
    }

    // Another tab may have refreshed and broadcast a new token while we waited for the lock.
    const latestToken = getAccessToken();
    if (latestToken && latestToken !== previousToken && hasValidToken(latestToken)) {
      return latestToken;
    }

    const { data: { data } } = await axios.post<RefreshResponse>(
      `${getApiBaseUrl()}/Auth/refresh-token`,
      {},
      { withCredentials: true }
    );

    if (getAuthGeneration() !== generation) {
      throw new axios.CanceledError("The session changed.");
    }

    saveAuthTokens(data.accessToken, data.accessTokenExpiration);
    postCrossTabMessage({
      type: "TOKEN_UPDATED",
      accessToken: data.accessToken,
      expiration: data.accessTokenExpiration,
      tabId: TAB_ID,
    });
    writeStorageEvent("SESSION_REFRESHED");
    return data.accessToken;
  }).finally(() => {
    if (pendingRefresh?.promise === promise) {
      pendingRefresh = undefined;
    }
  });

  pendingRefresh = { generation, promise };
  return promise;
}

export async function restoreAuthSession(): Promise<string | null> {
  initCrossTabAuthSync();

  const existing = getAccessToken();
  if (hasValidToken(existing)) {
    return existing;
  }

  const fromPeer = await requestTokenFromOtherTabs();
  if (fromPeer && hasValidToken(fromPeer.accessToken)) {
    startAuthSession(fromPeer.accessToken, fromPeer.expiration);
    return fromPeer.accessToken;
  }

  try {
    return await refreshAuthSession(getAuthGeneration());
  } catch (error) {
    if (axios.isAxiosError(error) && error.response?.status === 429) {
      return getAccessToken();
    }
    return null;
  }
}

export async function getValidAccessToken(): Promise<string | null> {
  const existing = getAccessToken();
  if (hasValidToken(existing)) {
    return existing;
  }
  try {
    return await refreshAuthSession(getAuthGeneration());
  } catch {
    return null;
  }
}

export function notifyCrossTabLogin(accessToken: string, expiration: string) {
  initCrossTabAuthSync();
  postCrossTabMessage({
    type: "LOGIN",
    accessToken,
    expiration,
    tabId: TAB_ID,
  });
}

export function notifyCrossTabLogout() {
  initCrossTabAuthSync();
  postCrossTabMessage({
    type: "LOGOUT",
    tabId: TAB_ID,
  });
  writeStorageEvent("LOGOUT");
}

export function closeCrossTabAuthSync() {
  channel?.close();
  channel = null;
  initialized = false;
  tokenWaiters.clear();
}
