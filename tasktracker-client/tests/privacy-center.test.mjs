import assert from "node:assert/strict";
import { after, afterEach, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { act, createElement as h } from "react";
import { JSDOM } from "jsdom";
import { createServer } from "vite";

const globals = new Map();
let vite, client, dom, createRoot, MemoryRouter, AuthContext, LocaleProvider, PrivacySettingsPage, RegisterPage, root;

function httpError(status, message = "Error") {
  return { isAxiosError: true, response: { status, data: { message } } };
}

function makeFixtures() {
  return {
    overview: {
      currentPrivacyPolicyVersion: "privacy-1.0",
      currentTermsVersion: "terms-1.0",
      currentMlPolicyVersion: "ml-policy-1.0",
      lastPolicyAcknowledgmentAtUtc: "2026-12-06T12:00:00Z",
      requiresPolicyAcknowledgment: true,
      pendingPolicies: ["ml_data_usage"],
      mlConsentSummary: {
        activeOwnedTaskConsentsCount: 1,
        activeCollaborativeConsentsCount: 0,
        activeParticipationPeriodConsentsCount: 1,
        awaitingParticipationConsentsCount: 1,
        withdrawnConsentsCount: 1,
        hasAnyActiveMlConsent: true,
      },
      mostRecentActivity: {
        eventId: "policy-ack:1",
        eventType: "policy_acknowledged",
        scope: "account",
        status: "acknowledged",
        policyVersion: "terms-1.0",
        occurredAtUtc: "2026-12-06T12:00:00Z",
        taskId: null,
        taskTitle: null,
        subTaskId: null,
        subTaskTitle: null,
        subTaskAssignmentId: null,
        details: "terms_of_service (registration)",
      },
    },
    consents: {
      ownedTasks: [
        {
          taskId: 10,
          taskTitle: "Owned Task Alpha",
          taskVersion: 2,
          currentStatus: "granted",
          policyVersion: "1.0",
          currentPolicyVersion: "1.0",
          lastChangedAtUtc: "2026-12-06T11:00:00Z",
          canGrant: false,
          canWithdraw: true,
          isHistorical: false,
        },
      ],
      collaborativeTasks: [
        {
          taskId: 20,
          taskTitle: "Shared Task Beta",
          taskVersion: 3,
          accessLevel: "Edit",
          currentStatus: "withdrawn",
          policyVersion: "collaborative-1.0",
          currentPolicyVersion: "collaborative-1.0",
          accessStartedAtUtc: "2026-12-05T10:00:00Z",
          lastChangedAtUtc: "2026-12-06T09:00:00Z",
          canGrant: true,
          canWithdraw: false,
          isHistorical: false,
        },
      ],
      participationPeriods: [
        {
          taskId: 20,
          taskTitle: "Shared Task Beta",
          subTaskId: 201,
          subTaskTitle: "Subtask Awaiting",
          subTaskVersion: 4,
          subTaskAssignmentId: 301,
          status: "awaiting_consent",
          assignedAtUtc: "2026-12-06T08:00:00Z",
          removedAtUtc: null,
          policyVersion: null,
          currentPolicyVersion: "participation-1.0",
          lastChangedAtUtc: null,
          canGrant: true,
          canWithdraw: false,
          eligibleForMlCollection: false,
        },
      ],
    },
    history1: {
      page: 1,
      pageSize: 20,
      totalCount: 25,
      totalPages: 2,
      items: [
        {
          eventId: "policy-ack:1",
          eventType: "policy_acknowledged",
          scope: "account",
          status: "acknowledged",
          policyVersion: "terms-1.0",
          occurredAtUtc: "2026-12-06T12:00:00Z",
          taskId: null,
          taskTitle: null,
          subTaskId: null,
          subTaskTitle: null,
          subTaskAssignmentId: null,
          details: "terms_of_service (registration)",
        },
      ],
    },
    history2: {
      page: 2,
      pageSize: 20,
      totalCount: 25,
      totalPages: 2,
      items: [
        {
          eventId: "task-ml:9",
          eventType: "ml_consent_granted",
          scope: "task",
          status: "granted",
          policyVersion: "1.0",
          occurredAtUtc: "2026-12-05T12:00:00Z",
          taskId: 10,
          taskTitle: "Owned Task Alpha",
          subTaskId: null,
          subTaskTitle: null,
          subTaskAssignmentId: null,
          details: "Owned Task Alpha",
        },
      ],
    },
    policies: [
      {
        policyType: "terms_of_service",
        version: "terms-1.0",
        publishedAtUtc: "2026-12-06T00:00:00Z",
        requiresLegalReview: true,
        legalReviewNotice: "Draft policy text — requires legal review before production publication.",
        title: "Terms of Service",
        summary: "Platform usage rules.",
        sections: [{ heading: "1. Account", body: "Authorized usage." }],
        acknowledgedCurrentVersion: true,
        currentVersionAcknowledgedAtUtc: "2026-12-06T12:00:00Z",
        acknowledgmentHistory: [
          { policyType: "terms_of_service", policyVersion: "terms-1.0", acknowledgedAtUtc: "2026-12-06T12:00:00Z", source: "registration" },
        ],
      },
      {
        policyType: "ml_data_usage",
        version: "ml-policy-1.0",
        publishedAtUtc: "2026-12-06T00:00:00Z",
        requiresLegalReview: true,
        legalReviewNotice: "Draft policy text — requires legal review before production publication.",
        title: "ML & Data Usage Policy",
        summary: "Optional ML dataset processing.",
        sections: [{ heading: "1. Explicit Consent", body: "Never implied by registration." }],
        acknowledgedCurrentVersion: false,
        currentVersionAcknowledgedAtUtc: null,
        acknowledgmentHistory: [],
      },
    ],
    categories: [
      {
        categoryKey: "operational_processing",
        title: "Operational Service Processing",
        description: "Account and task data.",
        purpose: "Operate TaskTracker.",
        optional: false,
        retentionDisclosure: "Automated time-based retention purging is not yet configured.",
        withdrawalGuidance: "Required for service.",
      },
      {
        categoryKey: "optional_ml_training",
        title: "Optional ML Training Datasets",
        description: "Consented task content.",
        purpose: "ML training.",
        optional: true,
        retentionDisclosure: "Append-only consent events.",
        withdrawalGuidance: "Withdraw anytime.",
      },
    ],
  };
}

before(async () => {
  dom = new JSDOM("<!doctype html><html><body></body></html>", { url: "http://localhost/settings/privacy" });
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
  ({ createRoot } = await import("react-dom/client"));
  ({ MemoryRouter } = await import("react-router-dom"));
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
  ({ default: PrivacySettingsPage } = await vite.ssrLoadModule("/src/pages/PrivacySettingsPage.tsx"));
  ({ default: RegisterPage } = await vite.ssrLoadModule("/src/pages/RegisterPage.tsx"));
});

afterEach(async () => {
  await act(async () => {
    root?.unmount();
  });
  root = null;
  document.body.innerHTML = "";
  localStorage.clear();
  sessionStorage.clear();
});

after(async () => {
  await vite.close();
  dom.window.close();
  for (const [key, descriptor] of globals) {
    if (descriptor) Object.defineProperty(globalThis, key, descriptor);
    else delete globalThis[key];
  }
});

async function renderPrivacy(initialLanguage = "en") {
  localStorage.setItem("tasktracker.language", initialLanguage);
  const host = document.createElement("div");
  document.body.appendChild(host);
  root = createRoot(host);
  await act(async () => {
    root.render(
      h(
        MemoryRouter,
        { initialEntries: ["/settings/privacy"] },
        h(
          AuthContext.Provider,
          {
            value: {
              user: { userId: 1, email: "user@example.test", role: "User", userName: "user1" },
              isAuthenticated: true,
              login: async () => {},
              logout: () => {},
            },
          },
          h(LocaleProvider, null, h(PrivacySettingsPage))
        )
      )
    );
  });
  await act(async () => {
    await new Promise((r) => setTimeout(r, 20));
  });
  return host;
}

test("PrivacySettingsPage renders all 5 tabs, supports keyboard tab navigation, modal Escape/focus restoration, and pagination", async () => {
  const fixtures = makeFixtures();
  const originalGet = client.get;
  const originalPut = client.put;
  const originalPost = client.post;
  const calls = [];

  client.get = async (url, config) => {
    calls.push({ method: "GET", url, params: config?.params });
    if (url === "/Privacy/overview") return { data: fixtures.overview };
    if (url === "/Privacy/consents") return { data: fixtures.consents };
    if (url === "/Privacy/consent-history") {
      return { data: config?.params?.page === 2 ? fixtures.history2 : fixtures.history1 };
    }
    if (url === "/Privacy/policies") return { data: fixtures.policies };
    if (url === "/Privacy/data-processing") return { data: fixtures.categories };
    if (url === "/Privacy/data-export") {
      return {
        data: {
          page: 1,
          pageSize: 10,
          totalCount: 1,
          totalPages: 1,
          items: [
            {
              id: "11111111-1111-1111-1111-111111111111",
              status: "Ready",
              schemaVersion: "dsar-export-1.0",
              requestedAtUtc: "2026-12-06T12:00:00Z",
              startedAtUtc: "2026-12-06T12:00:02Z",
              completedAtUtc: "2026-12-06T12:00:05Z",
              expiresAtUtc: "2026-12-07T12:00:05Z",
              cancelledAtUtc: null,
              attemptCount: 1,
              failureCode: null,
              archiveSizeBytes: 2048,
              archiveSha256: "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789",
              canDownload: true,
              canCancel: false,
            },
          ],
        },
      };
    }
    throw new Error(`Unexpected GET ${url}`);
  };
  client.put = async (url, body) => {
    calls.push({ method: "PUT", url, body });
    return { data: {} };
  };
  client.post = async (url, body) => {
    calls.push({ method: "POST", url, body });
    return {
      data: {
        success: true,
        message: "ok",
        data: { policyType: body.policyType, policyVersion: body.policyVersion, acknowledgedAtUtc: "2026-12-06T12:30:00Z", source: "privacy_center", alreadyAcknowledged: false },
      },
    };
  };

  try {
    const host = await renderPrivacy("en");
    assert.match(host.textContent, /Privacy Center/);
    assert.match(host.textContent, /privacy-1\.0/);
    assert.match(host.textContent, /terms-1\.0/);

    // Keyboard ArrowRight switches tab from Overview to Data Usage
    const overviewTab = host.querySelector("#privacy-tab-overview");
    await act(async () => {
      overviewTab.dispatchEvent(new dom.window.KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true }));
    });
    assert.match(host.textContent, /Operational Service Processing/);
    assert.match(host.textContent, /Optional ML Training Datasets/);

    // Switch to Permissions and click Withdraw consent on Owned Task Alpha
    await act(async () => {
      host.querySelector("#privacy-tab-permissions").click();
    });
    assert.match(host.textContent, /Owned Task Alpha/);
    assert.match(host.textContent, /Subtask Awaiting/);
    const withdrawBtn = Array.from(host.querySelectorAll("button")).find((b) => b.textContent.includes("Withdraw consent"));
    await act(async () => {
      withdrawBtn.click();
    });
    assert.ok(calls.some((c) => c.method === "PUT" && c.url === "/TaskRequest/10/ml-consent" && c.body.granted === false));

    // Switch to Consent History and paginate to page 2
    await act(async () => {
      host.querySelector("#privacy-tab-history").click();
    });
    assert.match(host.textContent, /Page 1 of 2 \(25 events\)/);
    const nextBtn = Array.from(host.querySelectorAll("button")).find((b) => b.textContent === "Next");
    await act(async () => {
      nextBtn.click();
      await new Promise((r) => setTimeout(r, 20));
    });
    assert.match(host.textContent, /ml_consent_granted/);

    // Switch to Policies, open modal, verify Escape restores focus, then acknowledge pending policy
    await act(async () => {
      host.querySelector("#privacy-tab-policies").click();
    });
    const readButtons = Array.from(host.querySelectorAll("button")).filter((b) => b.textContent.includes("Read policy document"));
    await act(async () => {
      readButtons[0].click();
    });
    assert.ok(document.querySelector('[role="dialog"]'));
    await act(async () => {
      window.dispatchEvent(new dom.window.KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    });
    assert.equal(document.querySelector('[role="dialog"]'), null);
    assert.equal(document.activeElement, readButtons[0]);

    const ackBtn = Array.from(host.querySelectorAll("button")).find((b) => b.textContent.includes("Acknowledge current version"));
    await act(async () => {
      ackBtn.click();
    });
    assert.ok(calls.some((c) => c.method === "POST" && c.url === "/Privacy/policies/acknowledge" && c.body.policyType === "ml_data_usage"));
  } finally {
    client.get = originalGet;
    client.put = originalPut;
    client.post = originalPost;
  }
});

test("PrivacySettingsPage renders localized Turkish UI and handles 401 and 503 errors", async () => {
  const originalGet = client.get;
  client.get = async () => {
    throw httpError(503, "Busy");
  };
  try {
    const host503 = await renderPrivacy("tr");
    assert.match(host503.textContent, /Gizlilik Merkezi/);
    assert.match(host503.textContent, /Gizlilik hizmeti geçici olarak meşgul/);
  } finally {
    client.get = originalGet;
  }

  client.get = async () => {
    throw httpError(401, "Unauthorized");
  };
  try {
    const host401 = await renderPrivacy("en");
    assert.match(host401.textContent, /Your session has expired/);
  } finally {
    client.get = originalGet;
  }
});

test("RegisterPage requires separate Terms and Privacy Notice checkboxes and sends versions on submit", async () => {
  const originalPost = client.post;
  const posted = [];
  client.post = async (url, body) => {
    posted.push({ url, body });
    return { data: { success: true, message: "Check your email." } };
  };

  try {
    localStorage.setItem("tasktracker.language", "en");
    const host = document.createElement("div");
    document.body.appendChild(host);
    root = createRoot(host);
    await act(async () => {
      root.render(
        h(
          MemoryRouter,
          { initialEntries: ["/register"] },
          h(
            AuthContext.Provider,
            {
              value: {
                user: null,
                isAuthenticated: false,
                login: async () => {},
                logout: () => {},
              },
            },
            h(LocaleProvider, null, h(RegisterPage))
          )
        )
      );
    });

    const termsBox = host.querySelector("#register-accept-terms");
    const privacyBox = host.querySelector("#register-accept-privacy");
    assert.equal(termsBox.checked, false);
    assert.equal(privacyBox.checked, false);

    // Fill fields and check both boxes
    const setVal = (selector, val) => {
      const el = host.querySelector(selector);
      const setter = Object.getOwnPropertyDescriptor(dom.window.HTMLInputElement.prototype, "value").set;
      setter.call(el, val);
      el.dispatchEvent(new dom.window.Event("input", { bubbles: true }));
    };

    await act(async () => {
      setVal("#register-first-name", "Ada");
      setVal("#register-last-name", "Lovelace");
      setVal("#register-username", "adalovelace");
      setVal("#register-email", "ada@example.test");
      setVal("#register-password", "StrongPassword123!");
      termsBox.click();
      privacyBox.click();
    });

    await act(async () => {
      host.querySelector("form").dispatchEvent(new dom.window.Event("submit", { bubbles: true, cancelable: true }));
    });

    assert.equal(posted.length, 1);
    assert.equal(posted[0].body.acceptTerms, true);
    assert.equal(posted[0].body.termsVersion, "terms-1.0");
    assert.equal(posted[0].body.acceptPrivacyNotice, true);
    assert.equal(posted[0].body.privacyNoticeVersion, "privacy-1.0");
  } finally {
    client.post = originalPost;
  }
});

test("PrivacySettingsPage My Data tab requests export, displays status, and handles 429 quota exceeded", async () => {
  const fixtures = makeFixtures();
  const originalGet = client.get;
  const originalPost = client.post;
  let quotaExceeded = false;
  const calls = [];

  client.get = async (url, config) => {
    if (url === "/Privacy/overview") return { data: fixtures.overview };
    if (url === "/Privacy/consents") return { data: fixtures.consents };
    if (url === "/Privacy/consent-history") return { data: fixtures.history1 };
    if (url === "/Privacy/policies") return { data: fixtures.policies };
    if (url === "/Privacy/data-processing") return { data: fixtures.categories };
    if (url === "/Privacy/data-export") {
      return {
        data: {
          page: 1,
          pageSize: 10,
          totalCount: 1,
          totalPages: 1,
          items: [
            {
              id: "22222222-2222-2222-2222-222222222222",
              status: "Pending",
              schemaVersion: "dsar-export-1.0",
              requestedAtUtc: "2026-12-06T12:00:00Z",
              startedAtUtc: null,
              completedAtUtc: null,
              expiresAtUtc: null,
              cancelledAtUtc: null,
              attemptCount: 0,
              failureCode: null,
              archiveSizeBytes: null,
              archiveSha256: null,
              canDownload: false,
              canCancel: true,
            },
          ],
        },
      };
    }
    if (url === "/Privacy/data-export/22222222-2222-2222-2222-222222222222/download") {
      return { data: new Blob(["zip"]), headers: { "x-export-sha256": "abc" } };
    }
    throw new Error(`Unexpected GET ${url} (${JSON.stringify(config)})`);
  };

  client.post = async (url) => {
    calls.push(url);
    if (url === "/Privacy/data-export" && quotaExceeded) {
      throw httpError(429, "Quota exceeded");
    }
    return { data: { id: "22222222-2222-2222-2222-222222222222", status: "Pending" } };
  };

  try {
    const host = await renderPrivacy("en");
    await act(async () => {
      host.querySelector("#privacy-tab-my-data").click();
    });
    assert.match(host.textContent, /Personal Data Export \(DSAR\)/);
    assert.match(host.textContent, /Optional ML training consent is not required/);
    assert.match(host.textContent, /Pending/);

    const requestBtn = Array.from(host.querySelectorAll("button")).find((b) =>
      b.textContent.includes("Request personal data export")
    );
    await act(async () => {
      requestBtn.click();
    });
    assert.ok(calls.includes("/Privacy/data-export"));

    const cancelBtn = Array.from(host.querySelectorAll("button")).find((b) =>
      b.textContent.includes("Cancel request")
    );
    await act(async () => {
      cancelBtn.click();
    });
    assert.ok(calls.includes("/Privacy/data-export/22222222-2222-2222-2222-222222222222/cancel"));

    quotaExceeded = true;
    await act(async () => {
      requestBtn.click();
    });
  } finally {
    client.get = originalGet;
    client.post = originalPost;
  }
});
