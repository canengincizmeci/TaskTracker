const ACCESS_TOKEN_KEY = "accessToken";
const LEGACY_REFRESH_TOKEN_KEY = "refreshToken";
const ACCESS_TOKEN_EXPIRATION_KEY = "accessTokenExpiration";

let authGeneration = 0;
let memoryAccessToken: string | null = null;
let memoryAccessTokenExpiration: string | null = null;

type AuthStorageListener = () => void;
const listeners = new Set<AuthStorageListener>();

function notifyListeners() {
  for (const listener of listeners) {
    try {
      listener();
    } catch {
      // Ignore subscriber errors so storage updates stay consistent.
    }
  }
}

function readSessionStorage(key: string): string | null {
  try {
    return typeof sessionStorage !== "undefined" ? sessionStorage.getItem(key) : null;
  } catch {
    return null;
  }
}

function writeSessionStorage(key: string, value: string) {
  try {
    if (typeof sessionStorage !== "undefined") {
      sessionStorage.setItem(key, value);
    }
  } catch {
    // Ignore storage quota or restricted context errors.
  }
}

function removeSessionStorage(key: string) {
  try {
    if (typeof sessionStorage !== "undefined") {
      sessionStorage.removeItem(key);
    }
  } catch {
    // Ignore restricted context errors.
  }
}

function getAuthGeneration() {
  return authGeneration;
}

function startAuthSession(accessToken: string, expirationOrRefresh: string, maybeExpiration?: string) {
  authGeneration += 1;
  saveAuthTokens(accessToken, maybeExpiration ?? expirationOrRefresh);
}

function saveAuthTokens(accessToken: string, expirationOrRefresh: string, maybeExpiration?: string) {
  const expiration = maybeExpiration ?? expirationOrRefresh;
  memoryAccessToken = accessToken;
  memoryAccessTokenExpiration = expiration;
  writeSessionStorage(ACCESS_TOKEN_KEY, accessToken);
  writeSessionStorage(ACCESS_TOKEN_EXPIRATION_KEY, expiration);
  removeSessionStorage(LEGACY_REFRESH_TOKEN_KEY);
  notifyListeners();
}

function getAccessToken() {
  return readSessionStorage(ACCESS_TOKEN_KEY) ?? memoryAccessToken;
}

function getRefreshToken(): string | null {
  // Refresh tokens are stored in HttpOnly cookies, never in browser Web Storage.
  return null;
}

function getAccessTokenExpiration() {
  return readSessionStorage(ACCESS_TOKEN_EXPIRATION_KEY) ?? memoryAccessTokenExpiration;
}

function clearAuthTokens() {
  authGeneration += 1;
  memoryAccessToken = null;
  memoryAccessTokenExpiration = null;
  removeSessionStorage(ACCESS_TOKEN_KEY);
  removeSessionStorage(LEGACY_REFRESH_TOKEN_KEY);
  removeSessionStorage(ACCESS_TOKEN_EXPIRATION_KEY);
  notifyListeners();
}

function isAuthenticated() {
  return !!getAccessToken();
}

function subscribeAuthStorage(listener: AuthStorageListener) {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

export {
  getAuthGeneration,
  startAuthSession,
  saveAuthTokens,
  getAccessToken,
  getRefreshToken,
  getAccessTokenExpiration,
  clearAuthTokens,
  isAuthenticated,
  subscribeAuthStorage,
};
