import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { after, afterEach, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { act, createElement as h } from "react";
import { JSDOM } from "jsdom";
import { createServer } from "vite";

const apiBase = process.env.VITE_API_BASE_URL;
const globals = new Map();
let vite, client, dom, createRoot, AuthContext, LocaleProvider, SubTaskParticipationConsentSection, root;

const baseSubTask = {
  id: 41,
  taskRequestId: 12,
  createdByUserId: 1,
  assigneeUserId: 2,
  assigneeUserName: "Participant Two",
  participants: [
    { assignmentId: 202, userId: 2, userName: "Participant Two", status: "InProgress", latestSubmissionId: null, needsRevision: false },
  ],
  version: 5,
  status: "InProgress",
  priority: "Medium",
  title: "Draft compliance check",
  description: "Verify period consent UI",
  dueDate: null,
  createdAt: "2026-12-06T10:00:00Z",
  currentSubmissionId: null,
  capabilities: null,
};

function makeConsent(overrides = {}) {
  return {
    subTaskId: 41,
    assignmentId: 202,
    hasActiveAssignment: true,
    granted: false,
    grantedAtUtc: null,
    revokedAtUtc: null,
    policyVersion: null,
    currentPolicyVersion: "participation-1.0",
    workingAccessEpochId: 9,
    subTaskVersion: 5,
    canGrant: true,
    canWithdraw: false,
    eligibleForMlCollection: false,
    assignedAtUtc: "2026-12-06T10:00:00Z",
    removedAtUtc: null,
    history: [
      {
        assignmentId: 202,
        isActivePeriod: true,
        assignedAtUtc: "2026-12-06T10:00:00Z",
        removedAtUtc: null,
        granted: false,
        grantedAtUtc: null,
        revokedAtUtc: null,
        policyVersion: null,
        workingAccessEpochId: 9,
        canWithdraw: false,
      },
    ],
    ...overrides,
  };
}

function httpError(status, message = "Error") {
  return { isAxiosError: true, response: { status, data: { message } } };
}

before(async () => {
  dom = new JSDOM("<!doctype html><html><body></body></html>", { url: "http://localhost/" });
  const environment = {
    window: dom.window,
    document: dom.window.document,
    sessionStorage: dom.window.sessionStorage,
    localStorage: dom.window.localStorage,
    Node: dom.window.Node,
    HTMLElement: dom.window.HTMLElement,
    IS_REACT_ACT_ENVIRONMENT: true,
  };
  for (const [key, value] of Object.entries(environment)) {
    globals.set(key, Object.getOwnPropertyDescriptor(globalThis, key));
    Object.defineProperty(globalThis, key, { configurable: true, value });
  }
  const dialog = dom.window.HTMLDialogElement.prototype;
  dialog.showModal = function () {
    this.open = true;
    this.querySelector("input, button")?.focus();
  };
  dialog.close = function () {
    this.open = false;
    if (this.contains(document.activeElement)) document.activeElement.blur();
  };
  document.addEventListener("keydown", (event) => {
    if (event.key === "Escape" && event.target.closest("dialog[open]")) {
      event.target.closest("dialog[open]").dispatchEvent(new dom.window.Event("cancel", { cancelable: true }));
    }
  });
  ({ createRoot } = await import("react-dom/client"));
  process.env.VITE_API_BASE_URL = "http://localhost/api";
  vite = await createServer({
    root: fileURLToPath(new URL("..", import.meta.url)),
    configFile: false,
    appType: "custom",
    plugins: [
      {
        name: "dom-test-styles",
        enforce: "pre",
        resolveId(source) {
          if (source.endsWith(".css")) return "\0dom-test-style";
        },
        load(id) {
          if (id === "\0dom-test-style") return "export default {}";
        },
      },
    ],
    optimizeDeps: { noDiscovery: true, include: [] },
    server: { middlewareMode: true, hmr: false, ws: false, watch: null },
  });
  ({ default: client } = await vite.ssrLoadModule("/src/api/axiosClient.ts"));
  ({ AuthContext } = await vite.ssrLoadModule("/src/context/authContextValue.ts"));
  ({ LocaleProvider } = await vite.ssrLoadModule("/src/i18n/LocaleProvider.tsx"));
  ({ default: SubTaskParticipationConsentSection } = await vite.ssrLoadModule(
    "/src/components/SubTaskParticipationConsentSection.tsx"
  ));
});

afterEach(async () => {
  if (root) await act(async () => root.unmount());
  root = undefined;
  document.body.replaceChildren();
  localStorage.clear();
  sessionStorage.clear();
});

after(async () => {
  await vite?.close();
  if (apiBase === undefined) delete process.env.VITE_API_BASE_URL;
  else process.env.VITE_API_BASE_URL = apiBase;
  dom?.window.close();
  for (const [key, descriptor] of globals) {
    if (descriptor) Object.defineProperty(globalThis, key, descriptor);
    else delete globalThis[key];
  }
});

async function renderSection({ subTask = baseSubTask, currentUserId = 2, language = "en", onConsentChanged = () => {} } = {}) {
  localStorage.setItem("tasktracker.language", language);
  const host = document.createElement("div");
  document.body.append(host);
  root = createRoot(host);
  const authValue = {
    user: { id: currentUserId, userName: `User ${currentUserId}`, role: "User", preferredLanguage: language },
    token: "test-token",
    isAuthenticated: true,
    loading: false,
    login: async () => {},
    logout: async () => {},
    refreshSession: async () => true,
    setPreferredLanguage: async () => {},
  };
  await act(async () => {
    root.render(
      h(
        AuthContext.Provider,
        { value: authValue },
        h(
          LocaleProvider,
          null,
          h(SubTaskParticipationConsentSection, {
            taskId: subTask.taskRequestId,
            subTask,
            currentUserId,
            refreshKey: "r1",
            disabled: false,
            onConsentChanged,
          })
        )
      )
    );
  });
  await act(async () => {});
  return host;
}

const findButton = (host, text) =>
  Array.from(host.querySelectorAll("button")).find((btn) => btn.textContent?.includes(text));

test("grants participation consent only after server confirmation and announces live status", async () => {
  const requests = [];
  let resolvePut;
  const putPromise = new Promise((resolve) => {
    resolvePut = resolve;
  });

  client.defaults.adapter = async (config) => {
    requests.push({ method: config.method, url: config.url, body: config.data ? JSON.parse(config.data) : undefined });
    if (config.method === "get") return { data: makeConsent() };
    await putPromise;
    return {
      data: makeConsent({
        granted: true,
        grantedAtUtc: "2026-12-06T10:05:00Z",
        policyVersion: "participation-1.0",
        subTaskVersion: 6,
        canGrant: false,
        canWithdraw: true,
        eligibleForMlCollection: true,
      }),
    };
  };

  let changedCount = 0;
  const host = await renderSection({ onConsentChanged: () => changedCount++ });
  assert.match(host.textContent, /Awaiting consent/);
  assert.match(host.textContent, /Period #202/);
  assert.match(host.textContent, /Not eligible/);

  const grantBtn = findButton(host, "Grant consent");
  assert.ok(grantBtn);

  // Trigger grant without resolving server yet: must NOT optimistically show Granted.
  let clickTask;
  await act(async () => {
    clickTask = grantBtn.click();
  });
  assert.doesNotMatch(host.querySelector(".st-consent-badge")?.textContent ?? "", /^Granted$/);

  await act(async () => {
    resolvePut();
    await clickTask;
  });

  const putReq = requests.find((r) => r.method === "put");
  assert.deepEqual(putReq.body, {
    granted: true,
    version: 5,
    assignmentId: 202,
    policyVersion: "participation-1.0",
  });
  assert.equal(host.querySelector(".st-consent-badge")?.textContent, "Granted");
  assert.match(host.textContent, /Eligible for collection/);
  assert.equal(host.querySelector('[role="status"]')?.textContent, "Participation consent granted for this assignment period.");
  assert.equal(changedCount, 1);
});

test("withdraws consent via accessible confirmation dialog with Escape focus restoration", async () => {
  const requests = [];
  client.defaults.adapter = async (config) => {
    requests.push({ method: config.method, body: config.data ? JSON.parse(config.data) : undefined });
    if (config.method === "get") {
      return {
        data: makeConsent({
          granted: true,
          grantedAtUtc: "2026-12-06T10:05:00Z",
          policyVersion: "participation-1.0",
          canGrant: false,
          canWithdraw: true,
          eligibleForMlCollection: true,
        }),
      };
    }
    return {
      data: makeConsent({
        granted: false,
        grantedAtUtc: "2026-12-06T10:05:00Z",
        revokedAtUtc: "2026-12-06T10:10:00Z",
        policyVersion: "participation-1.0",
        subTaskVersion: 6,
        canGrant: true,
        canWithdraw: false,
        eligibleForMlCollection: false,
      }),
    };
  };

  const host = await renderSection();
  const withdrawBtn = findButton(host, "Withdraw consent");
  assert.ok(withdrawBtn);

  await act(async () => {
    withdrawBtn.click();
  });

  const dialog = document.querySelector("dialog[open]");
  assert.ok(dialog);
  assert.match(dialog.textContent, /Withdrawing consent stops future ML data collection/);

  // Escape cancels and restores focus to the Withdraw button.
  await act(async () => {
    dialog.querySelector("button")?.dispatchEvent(new dom.window.KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
  });
  assert.equal(document.querySelector("dialog[open]"), null);
  assert.equal(document.activeElement, withdrawBtn);

  // Reopen and confirm withdrawal.
  await act(async () => {
    withdrawBtn.click();
  });
  const confirmBtn = findButton(document.querySelector("dialog[open]"), "Confirm withdrawal");
  assert.ok(confirmBtn);
  await act(async () => {
    confirmBtn.click();
  });

  const putReq = requests.find((r) => r.method === "put");
  assert.deepEqual(putReq.body, {
    granted: false,
    version: 5,
    assignmentId: 202,
  });
  assert.equal(host.querySelector(".st-consent-badge")?.textContent, "Withdrawn");
  assert.match(host.textContent, /Not eligible/);
  assert.match(host.querySelector('[role="status"]')?.textContent ?? "", /withdrawn/);
});

test("reassignment and reopened periods do not inherit prior consent and preserve history", async () => {
  client.defaults.adapter = async () => ({
    data: makeConsent({
      assignmentId: 305,
      hasActiveAssignment: true,
      granted: false,
      canGrant: true,
      canWithdraw: false,
      history: [
        {
          assignmentId: 305,
          isActivePeriod: true,
          assignedAtUtc: "2026-12-06T11:00:00Z",
          removedAtUtc: null,
          granted: false,
          grantedAtUtc: null,
          revokedAtUtc: null,
          policyVersion: null,
          workingAccessEpochId: 10,
          canWithdraw: false,
        },
        {
          assignmentId: 202,
          isActivePeriod: false,
          assignedAtUtc: "2026-12-06T09:00:00Z",
          removedAtUtc: "2026-12-06T10:30:00Z",
          granted: true,
          grantedAtUtc: "2026-12-06T09:15:00Z",
          revokedAtUtc: null,
          policyVersion: "participation-1.0",
          workingAccessEpochId: 9,
          canWithdraw: true,
        },
      ],
    }),
  });

  const host = await renderSection();
  assert.equal(host.querySelector(".st-consent-badge")?.textContent, "Awaiting consent");
  assert.match(host.textContent, /Period #305/);
  assert.match(host.textContent, /never carry over automatically/i);

  const historyToggle = findButton(host, "Consent history (2)");
  assert.ok(historyToggle);
  assert.equal(historyToggle.getAttribute("aria-expanded"), "false");

  await act(async () => {
    historyToggle.click();
  });
  assert.equal(historyToggle.getAttribute("aria-expanded"), "true");
  const historyList = document.getElementById(historyToggle.getAttribute("aria-controls"));
  assert.ok(historyList);
  assert.match(historyList.textContent, /Period #202/);
  assert.match(historyList.textContent, /Closed/);
});

test("historical period, unknown/malformed payload, and non-participant views fail closed", async () => {
  // 1. Historical period (closed, no active assignment)
  client.defaults.adapter = async () => ({
    data: makeConsent({
      assignmentId: 202,
      hasActiveAssignment: false,
      granted: true,
      grantedAtUtc: "2026-12-06T09:15:00Z",
      removedAtUtc: "2026-12-06T10:30:00Z",
      policyVersion: "participation-1.0",
      canGrant: false,
      canWithdraw: true,
      eligibleForMlCollection: false,
    }),
  });
  let host = await renderSection();
  assert.equal(host.querySelector(".st-consent-badge")?.textContent, "Historical period");
  assert.equal(findButton(host, "Grant consent"), undefined);
  assert.ok(findButton(host, "Withdraw consent"));
  await act(async () => root.unmount());
  root = undefined;

  // 2. Malformed / unknown payload -> fails closed, never shows Granted
  client.defaults.adapter = async () => ({ data: { unexpected: true } });
  host = await renderSection();
  assert.equal(host.querySelector(".st-consent-badge")?.textContent, "Ineligible or unknown");
  assert.equal(findButton(host, "Grant consent"), undefined);
  await act(async () => root.unmount());
  root = undefined;

  // 3. Unauthorized owner/non-participant -> zero grant/withdraw buttons
  client.defaults.adapter = async () => ({
    data: makeConsent({
      assignmentId: null,
      hasActiveAssignment: false,
      granted: false,
      canGrant: false,
      canWithdraw: false,
      eligibleForMlCollection: false,
      history: [],
    }),
  });
  host = await renderSection({ currentUserId: 1 });
  assert.equal(findButton(host, "Grant consent"), undefined);
  assert.equal(findButton(host, "Withdraw consent"), undefined);
  assert.match(host.textContent, /Only the assigned participant/);
});

test("handles 409, 403, 503, 401 errors and Turkish localization switching", async () => {
  for (const [status, expectedPattern] of [
    [409, /changed\. Reloaded/i],
    [403, /not authorized/i],
    [503, /temporarily unavailable/i],
    [401, /session expired/i],
  ]) {
    let getCount = 0;
    client.defaults.adapter = async (config) => {
      if (config.method === "get") {
        getCount++;
        return { data: makeConsent() };
      }
      throw httpError(status);
    };
    const host = await renderSection();
    await act(async () => {
      findButton(host, "Grant consent")?.click();
    });
    assert.match(host.querySelector('[role="alert"]')?.textContent ?? "", expectedPattern);
    if (status === 409) assert.ok(getCount >= 2);
    await act(async () => root.unmount());
    root = undefined;
  }

  // Turkish localization verification
  client.defaults.adapter = async () => ({ data: makeConsent() });
  const trHost = await renderSection({ language: "tr" });
  assert.match(trHost.textContent, /Katılım dönemi ML veri izni/);
  assert.equal(trHost.querySelector(".st-consent-badge")?.textContent, "İzin bekleniyor");
  assert.ok(findButton(trHost, "İzin ver"));
});

test("subtasks.css defines compact responsive participation consent styles", () => {
  const css = readFileSync(new URL("../src/styles/subtasks.css", import.meta.url), "utf8");
  assert.match(css, /\.st-consent\s*\{/);
  assert.match(css, /\.st-consent-grid\s*\{/);
  assert.match(css, /\.st-consent-badge--granted/);
  assert.match(css, /\.st-consent-history\s*>/);
  assert.match(css, /@media \(max-width: 640px\)[\s\S]*\.st-consent-grid/);
});
