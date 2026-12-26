import assert from "node:assert/strict";
import { after, before, beforeEach, test } from "node:test";
import { fileURLToPath } from "node:url";
import axios, { AxiosError } from "axios";
import { JSDOM } from "jsdom";
import React from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { createServer } from "vite";

const baseUrl = process.env.VITE_API_BASE_URL;
const globalAdapter = axios.defaults.adapter;
const sessionMap = new Map();
const localMap = new Map();
let vite, client, auth, authSession, revokeSession, AuthContext, ProtectedRoute;

let jwtSeq = 0;

function makeJwt(offsetSeconds = 3600) {
  jwtSeq += 1;
  const header = Buffer.from(JSON.stringify({ alg: "HS256", typ: "JWT" })).toString("base64url");
  const payload = Buffer.from(JSON.stringify({
    jti: `jwt-${jwtSeq}`,
    exp: Math.floor(Date.now() / 1000) + offsetSeconds,
    "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/name": "Test User",
    "http://schemas.microsoft.com/ws/2008/06/identity/claims/role": "User",
    email: "test@example.test",
  })).toString("base64url");
  return `${header}.${payload}.sig`;
}

before(async () => {
  process.env.VITE_API_BASE_URL = "/api";
  const dom = new JSDOM("<!doctype html><html><body></body></html>", { url: "http://localhost/tasks" });
  globalThis.window = {
    ...dom.window,
    location: { href: "/tasks" },
    addEventListener: () => {},
    removeEventListener: () => {},
  };
  globalThis.document = dom.window.document;
  globalThis.sessionStorage = {
    getItem: key => sessionMap.get(key) ?? null,
    setItem: (key, value) => sessionMap.set(key, value),
    removeItem: key => sessionMap.delete(key),
  };
  globalThis.localStorage = {
    getItem: key => localMap.get(key) ?? null,
    setItem: (key, value) => localMap.set(key, value),
    removeItem: key => localMap.delete(key),
  };
  vite = await createServer({
    root: fileURLToPath(new URL("..", import.meta.url)), configFile: false, appType: "custom",
    optimizeDeps: { noDiscovery: true },
    server: { middlewareMode: true, hmr: false, ws: false, watch: null },
  });
  ({ default: client } = await vite.ssrLoadModule("/src/api/axiosClient.ts"));
  auth = await vite.ssrLoadModule("/src/utils/authStorage.ts");
  authSession = await vite.ssrLoadModule("/src/utils/authSession.ts");
  ({ revokeSession } = await vite.ssrLoadModule("/src/api/authService.ts"));
  ({ AuthContext } = await vite.ssrLoadModule("/src/context/authContextValue.ts"));
  ({ default: ProtectedRoute } = await vite.ssrLoadModule("/src/router/ProtectedRoute.tsx"));
});

beforeEach(() => {
  sessionMap.clear();
  localMap.clear();
  window.location.href = "/tasks";
  auth.startAuthSession(makeJwt(3600), new Date(Date.now() + 3600_000).toISOString());
  client.defaults.adapter = async config => {
    if (config.headers.get("Authorization")?.toString().startsWith("Bearer ")) {
      if (config.headers.get("Authorization") === `Bearer ${rotatedAccess}`) {
        return { status: 200, data: config.url, headers: {}, config };
      }
    }
    throw new AxiosError("Unauthorized", undefined, config, undefined, { status: 401, config });
  };
});

after(async () => {
  authSession?.closeCrossTabAuthSync();
  await vite?.close();
  axios.defaults.adapter = globalAdapter;
  delete globalThis.window;
  delete globalThis.document;
  delete globalThis.sessionStorage;
  delete globalThis.localStorage;
  if (baseUrl === undefined) delete process.env.VITE_API_BASE_URL;
  else process.env.VITE_API_BASE_URL = baseUrl;
});

let rotatedAccess = makeJwt(3600);

function pauseRefresh() {
  rotatedAccess = makeJwt(3600);
  const started = Promise.withResolvers();
  const completion = Promise.withResolvers();
  let calls = 0;
  axios.defaults.adapter = async config => {
    assert.equal(config.url, "/api/Auth/refresh-token");
    assert.equal(config.withCredentials, true);
    assert.deepEqual(JSON.parse(config.data), {});
    calls += 1;
    started.resolve();
    await completion.promise;
    return { status: 200, headers: {}, config, data: { data: {
      accessToken: rotatedAccess,
      accessTokenExpiration: new Date(Date.now() + 3600_000).toISOString(),
    } } };
  };
  return { started: started.promise, completion, calls: () => calls, rotatedAccess };
}

test("never stores refresh tokens in localStorage or sessionStorage", () => {
  assert.equal(auth.getRefreshToken(), null);
  assert.equal(sessionMap.has("refreshToken"), false);
  assert.equal(localMap.has("refreshToken"), false);
});

test("an in-flight refresh response cannot restore a signed-out session", async () => {
  const refresh = pauseRefresh();
  const rejected = assert.rejects(client.get("/protected"), { code: "ERR_CANCELED" });
  await refresh.started;
  auth.clearAuthTokens();
  refresh.completion.resolve();
  await rejected;
  assert.equal(auth.getAccessToken(), null);
  assert.equal(window.location.href, "/tasks");
});

test("an old refresh failure cannot clear or redirect a newer login", async () => {
  const refresh = pauseRefresh();
  const rejected = assert.rejects(client.get("/protected"), /outdated session/);
  await refresh.started;
  auth.clearAuthTokens();
  const newerJwt = makeJwt(7200);
  auth.startAuthSession(newerJwt, new Date(Date.now() + 7200_000).toISOString());
  refresh.completion.reject(new Error("outdated session"));
  await rejected;
  assert.equal(auth.getAccessToken(), newerJwt);
  assert.equal(window.location.href, "/tasks");
});

test("parallel unauthorized requests share one refresh and both retry", async () => {
  const refresh = pauseRefresh();
  const requests = Promise.all([client.get("/first"), client.get("/second")]);
  await refresh.started;
  refresh.completion.resolve();
  const responses = await requests;
  assert.deepEqual(responses.map(response => response.data), ["/first", "/second"]);
  assert.equal(refresh.calls(), 1);
  assert.equal(auth.getAccessToken(), refresh.rotatedAccess);
});

test("expired access token automatically refreshes via cookie before failing", async () => {
  const expiredJwt = makeJwt(-60);
  auth.startAuthSession(expiredJwt, new Date(Date.now() - 60_000).toISOString());
  const refresh = pauseRefresh();
  const req = client.get("/protected");
  await refresh.started;
  refresh.completion.resolve();
  const response = await req;
  assert.equal(response.data, "/protected");
  assert.equal(auth.getAccessToken(), refresh.rotatedAccess);
});

test("a rate-limited refresh preserves the local session for retry later", async () => {
  const initial = auth.getAccessToken();
  axios.defaults.adapter = async config => {
    throw new AxiosError("Too many requests", undefined, config, undefined, {
      status: 429, config, headers: { "Retry-After": "10" },
    });
  };
  await assert.rejects(client.get("/protected"), error => error.response?.status === 429);
  assert.equal(auth.getAccessToken(), initial);
  assert.equal(window.location.href, "/tasks");
});

test("server logout uses credentials without a bearer interceptor", async () => {
  axios.defaults.adapter = async config => {
    assert.equal(config.url, "/api/Auth/logout");
    assert.equal(config.withCredentials, true);
    assert.equal(config.headers.get("Authorization"), undefined);
    return { status: 204, headers: {}, config };
  };
  auth.clearAuthTokens();
  await revokeSession();
  assert.equal(auth.getAccessToken(), null);
});

test("ProtectedRoute waits for session restoration before redirecting", () => {
  const renderGuard = (value) => renderToStaticMarkup(
    React.createElement(
      AuthContext.Provider,
      { value },
      React.createElement(
        MemoryRouter,
        { initialEntries: ["/dashboard"] },
        React.createElement(
          Routes,
          null,
          React.createElement(Route, {
            path: "/dashboard",
            element: React.createElement(ProtectedRoute, null, React.createElement("div", null, "Secret")),
          }),
          React.createElement(Route, { path: "/login", element: React.createElement("div", null, "Login Page") })
        )
      )
    )
  );

  const restoringHtml = renderGuard({
    token: null, user: null, isAuthenticated: false, isRestoring: true,
    loginToContext: () => {}, logout: () => {},
  });
  assert.doesNotMatch(restoringHtml, /Login Page/);
  assert.doesNotMatch(restoringHtml, /Secret/);

  const authenticatedHtml = renderGuard({
    token: makeJwt(3600), user: { name: "Test", email: "t@e.com", role: "User" },
    isAuthenticated: true, isRestoring: false,
    loginToContext: () => {}, logout: () => {},
  });
  assert.match(authenticatedHtml, /Secret/);
});

test("cross-tab logout clears local tokens", () => {
  authSession.notifyCrossTabLogout();
  assert.notEqual(localMap.get("tasktracker:auth:event"), undefined);
  assert.equal(localMap.get("tasktracker:auth:event").includes("accessToken"), false);
});

test("restoreAuthSession adopts a valid token from another tab via BroadcastChannel without hitting refresh endpoint", async () => {
  auth.clearAuthTokens();
  const peer = new BroadcastChannel("tasktracker-auth");
  const sharedJwt = makeJwt(3600);
  const sharedExp = new Date(Date.now() + 3600_000).toISOString();
  let refreshCalls = 0;
  axios.defaults.adapter = async config => {
    refreshCalls += 1;
    throw new Error(`Unexpected network call: ${config.url}`);
  };
  peer.addEventListener("message", event => {
    if (event.data?.type === "REQUEST_TOKEN") {
      peer.postMessage({
        type: "TOKEN_RESPONSE",
        requestId: event.data.requestId,
        accessToken: sharedJwt,
        expiration: sharedExp,
        tabId: "other-tab",
      });
    }
  });

  try {
    const restored = await authSession.restoreAuthSession();
    assert.equal(restored, sharedJwt);
    assert.equal(auth.getAccessToken(), sharedJwt);
    assert.equal(refreshCalls, 0);
  } finally {
    peer.close();
  }
});
