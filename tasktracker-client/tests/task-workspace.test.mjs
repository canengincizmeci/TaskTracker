import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { after, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";
import { localCalendarDate } from "../src/utils/localCalendarDate.ts";
import { deliveryFileIds, sameFiles, workflowSubmission } from "../src/utils/taskWorkflowState.ts";

test("the task workflow points to the exact revision, not the final item in a stale list", () => {
  const first = { id: 41, revisionNumber: 1 };
  const second = { id: 42, revisionNumber: 2 };
  assert.equal(workflowSubmission(42, [first]), undefined);
  assert.equal(workflowSubmission(42, [second, first]), second);
  assert.equal(workflowSubmission(null, [first, second]), undefined);
});

test("revision file snapshots detect late attachments without including reference or other revision files", () => {
  const files = [
    { id: 1, kind: "Task", taskSubmissionId: null },
    { id: 2, kind: "Submission", taskSubmissionId: 41, fileName: "notes.txt", sizeBytes: 8, uploaderUserId: 3 },
    { id: 3, kind: "Submission", taskSubmissionId: 42, fileName: "notes.txt", sizeBytes: 8, uploaderUserId: 3 },
    { id: 4, kind: "Submission", taskSubmissionId: 42, fileName: "appendix.txt", sizeBytes: 12, uploaderUserId: 3 },
  ];
  assert.deepEqual(deliveryFileIds(files, 42), [3, 4]);
  assert.equal(sameFiles([3, 4], [4, 3]), true);
  assert.equal(sameFiles([3], deliveryFileIds(files, 42)), false);
});

test("local calendar day is stable at midnight across UTC offsets", () => {
  const original = process.env.TZ;
  try {
    process.env.TZ = "Europe/Istanbul";
    assert.equal(localCalendarDate(new Date("2026-12-31T20:59:59Z")), "2026-12-31");
    assert.equal(localCalendarDate(new Date("2026-12-31T21:00:00Z")), "2027-01-01");
    process.env.TZ = "Pacific/Kiritimati";
    assert.equal(localCalendarDate(new Date("2026-12-31T10:00:00Z")), "2027-01-01");
    process.env.TZ = "America/Los_Angeles";
    assert.equal(localCalendarDate(new Date("2027-01-01T07:59:59Z")), "2026-12-31");
    assert.equal(localCalendarDate(new Date("2027-01-01T08:00:00Z")), "2027-01-01");
  } finally {
    if (original === undefined) delete process.env.TZ;
    else process.env.TZ = original;
  }
});

let vite, client, createAttachmentCollection, getWorkspaceView;
const sessionStorageDescriptor = Object.getOwnPropertyDescriptor(globalThis, "sessionStorage");

before(async () => {
  Object.defineProperty(globalThis, "sessionStorage", { configurable: true, value: { getItem: () => null } });
  vite = await createServer({ root: fileURLToPath(new URL("..", import.meta.url)), configFile: false, appType: "custom",
    optimizeDeps: { noDiscovery: true }, server: { middlewareMode: true, hmr: false, ws: false, watch: null } });
  ({ default: client } = await vite.ssrLoadModule("/src/api/axiosClient.ts"));
  ({ createAttachmentCollection } = await vite.ssrLoadModule("/src/hooks/useTaskAttachments.ts"));
  ({ getWorkspaceView } = await vite.ssrLoadModule("/src/utils/taskWorkspaceViews.ts"));
});
after(async () => {
  await vite?.close();
  if (sessionStorageDescriptor) Object.defineProperty(globalThis, "sessionStorage", sessionStorageDescriptor);
  else delete globalThis.sessionStorage;
});

test("canonical tabs and old activity links resolve within the viewer's access", () => {
  assert.equal(getWorkspaceView({ search: "", hash: "#task-history" }, true), "activity");
  assert.equal(getWorkspaceView({ search: "?view=files&people=share", hash: "#task-history" }, true), "files");
  assert.equal(getWorkspaceView({ search: "?view=files", hash: "#task-discussion" }, false), "work");
  assert.equal(getWorkspaceView({ search: "?view=unknown", hash: "" }, true), "work");
});

test("concurrent consumers share a request and a committed upload invalidates an older read", async () => {
  const requests = [];
  client.defaults.adapter = config => new Promise(resolve => requests.push({ config, resolve }));
  const cache = createAttachmentCollection(4, "owner", assert.fail);
  const oldRead = cache.refresh();
  assert.equal(cache.refresh(), oldRead);
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(requests.length, 1);
  const newRead = cache.invalidate();
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(requests.length, 2);
  assert.equal(requests[0].config.signal.aborted, true);
  const files = [{ id: 2, taskRequestId: 4, fileName: "review.txt" }];
  requests[1].resolve({ data: files });
  await newRead;
  requests[0].resolve({ data: [] });
  await assert.rejects(oldRead);
  assert.deepEqual(await cache.refreshIfStale(), files);
  assert.deepEqual(cache.getSnapshot().files, files);
  assert.equal(requests.length, 2);
});

test("a denied list clears private files and closes the authorized workspace", async () => {
  let revoked = 0;
  const cache = createAttachmentCollection(4, "member", () => revoked++);
  client.defaults.adapter = async () => ({ data: [{ id: 3 }] });
  await cache.refresh();
  client.defaults.adapter = async () => { throw { isAxiosError: true, response: { status: 403 } }; };
  await assert.rejects(cache.refresh());
  assert.deepEqual(cache.getSnapshot().files, []);
  assert.equal(revoked, 1);
  assert.ok(cache.getSnapshot().error);
});

test("public task metadata never triggers a private attachment read", async () => {
  let requests = 0;
  client.defaults.adapter = async () => { requests++; return { data: [] }; };
  const cache = createAttachmentCollection(4, null, assert.fail);
  await assert.rejects(cache.refresh(), /unavailable/);
  assert.equal(requests, 0);
});

test("the display identity preserves UTF-8 names in a base64url JWT payload", async () => {
  const { decodeJwt } = await vite.ssrLoadModule("/src/utils/jwtHelper.ts");
  const claims = { name: "İpek Öğrenci", note: "📝" };
  const payload = Buffer.from(JSON.stringify(claims)).toString("base64url");
  assert.deepEqual(decodeJwt(`header.${payload}.signature`), claims);
  assert.equal(decodeJwt("header.%.signature"), null);
});

test("only pending invitations expire on the sender and recipient surfaces", async () => {
  const { invitationStatus } = await vite.ssrLoadModule("/src/hooks/useInvitationDeadline.ts");
  const expiresAt = "2026-11-17T12:00:00Z";
  const deadline = Date.parse(expiresAt);
  assert.equal(invitationStatus({ status: "Pending", expiresAt }, deadline - 1), "Pending");
  assert.equal(invitationStatus({ status: "Pending", expiresAt }, deadline), "Expired");
  for (const status of ["Accepted", "Rejected", "Cancelled"]) {
    assert.equal(invitationStatus({ status, expiresAt, respondedAt: expiresAt }, deadline + 1), status);
  }
});

test("theme tokens resolve system and stored preferences and synchronize document data-theme attributes", async () => {
  const { applyTheme, getStoredTheme, resolveInitialTheme } = await vite.ssrLoadModule("/src/utils/theme.ts");
  const storage = new Map();
  const rootAttributes = new Map();
  const dispatched = [];
  const originalWindow = globalThis.window;
  const originalDocument = globalThis.document;

  try {
    globalThis.window = {
      localStorage: {
        getItem: (key) => storage.get(key) ?? null,
        setItem: (key, value) => storage.set(key, String(value)),
      },
      matchMedia: (query) => ({ matches: query.includes("light") ? false : true }),
      dispatchEvent: (event) => { dispatched.push(event); return true; },
    };
    globalThis.document = {
      documentElement: {
        style: {},
        getAttribute: (name) => rootAttributes.get(name) ?? null,
        setAttribute: (name, value) => rootAttributes.set(name, String(value)),
      },
    };

    assert.equal(getStoredTheme(), null);
    assert.equal(resolveInitialTheme(), "dark");

    applyTheme("light", true);
    assert.equal(rootAttributes.get("data-theme"), "light");
    assert.equal(globalThis.document.documentElement.style.colorScheme, "light");
    assert.equal(getStoredTheme(), "light");
    assert.equal(resolveInitialTheme(), "light");

    applyTheme("dark", true);
    assert.equal(rootAttributes.get("data-theme"), "dark");
    assert.equal(globalThis.document.documentElement.style.colorScheme, "dark");
    assert.equal(getStoredTheme(), "dark");
    assert.equal(dispatched.length, 2);
  } finally {
    if (originalWindow === undefined) delete globalThis.window;
    else globalThis.window = originalWindow;
    if (originalDocument === undefined) delete globalThis.document;
    else globalThis.document = originalDocument;
  }
});

test("work, subtasks, discussion, and files stylesheets define all required component selectors and hide native file inputs", () => {
  const workflowCss = readFileSync(new URL("../src/styles/task-workflow.css", import.meta.url), "utf8");
  const collaborationCss = readFileSync(new URL("../src/styles/task-collaboration.css", import.meta.url), "utf8");
  const subtasksCss = readFileSync(new URL("../src/styles/subtasks.css", import.meta.url), "utf8");

  for (const selector of [
    ".wf-progress",
    ".wf-progress-mark",
    ".wf-next-row",
    ".wf-paper",
    ".wf-revision-body",
    ".wf-summary",
    ".wf-verdict",
    ".wf-form",
    ".wf-review",
    ".wf-compose-actions",
    ".wf-buttons",
    ".wf-warning",
    ".wf-recovery",
    ".wf-history-entry summary",
  ]) {
    assert.ok(workflowCss.includes(selector), `Missing selector in task-workflow.css: ${selector}`);
  }
  assert.match(workflowCss, /\.wf-progress\s*\{[^}]*list-style:\s*none/s);

  for (const selector of [
    ".tc-native-picker",
    ".tc-picker__row",
    ".tc-picker__label",
    ".tc-selected",
    ".tc-selected-files",
    ".tc-discussion-picker",
    ".tc-file-index",
    ".tc-file-chips",
    ".tc-file-row",
    ".tc-file-chip",
    ".tc-file-download",
    ".tc-file-type",
    ".tc-file-info",
    ".tc-download-icon",
    ".tc-file-remove",
    ".tc-confirm",
    ".tc-messages",
    ".tc-composer-tools",
  ]) {
    assert.ok(collaborationCss.includes(selector), `Missing selector in task-collaboration.css: ${selector}`);
  }
  assert.match(collaborationCss, /\.tc-native-picker\s*\{[^}]*clip-path:\s*inset\(50%\)/s);
  assert.match(collaborationCss, /\.tc-file-index,\s*\.tc-file-chips,\s*\.tc-messages\s*\{[^}]*list-style:\s*none/s);

  for (const selector of [
    ".st-heading",
    ".st-progress",
    ".st-list > li",
    ".st-select",
    ".st-actions",
    ".st-delivery",
    ".st-draft",
    ".st-history",
    ".st-events",
  ]) {
    assert.ok(subtasksCss.includes(selector), `Missing selector in subtasks.css: ${selector}`);
  }
  assert.match(subtasksCss, /\.st-list,\s*\.st-events\s*\{[^}]*list-style:\s*none/s);
});

test("TaskSubmissionPanel survives status transitions when browser translation wraps text nodes", async () => {
  const { JSDOM } = await import("jsdom");
  const React = (await import("react")).default;
  const { act } = await import("react");
  const { createRoot } = await import("react-dom/client");
  const dom = new JSDOM("<!doctype html><html><body><div id='root'></div></body></html>");
  const saved = new Map();
  for (const key of ["window", "document", "Node", "HTMLElement", "IS_REACT_ACT_ENVIRONMENT"]) {
    saved.set(key, Object.getOwnPropertyDescriptor(globalThis, key));
  }
  Object.assign(globalThis, {
    window: dom.window,
    document: dom.window.document,
    Node: dom.window.Node,
    HTMLElement: dom.window.HTMLElement,
    IS_REACT_ACT_ENVIRONMENT: true,
  });
  const vite = await createServer({
    root: fileURLToPath(new URL("..", import.meta.url)),
    logLevel: "silent",
    server: { middlewareMode: true },
    appType: "custom",
  });
  let root;
  try {
    const [{ default: TaskSubmissionPanel }, { LocaleProvider }, { AuthContext }, { ConversationContext }, { AttachmentContext }] =
      await Promise.all([
        vite.ssrLoadModule("/src/components/TaskSubmissionPanel.tsx"),
        vite.ssrLoadModule("/src/i18n/LocaleProvider.tsx"),
        vite.ssrLoadModule("/src/context/authContextValue.ts"),
        vite.ssrLoadModule("/src/hooks/useTaskConversation.ts"),
        vite.ssrLoadModule("/src/hooks/useTaskAttachments.ts"),
      ]);
    const container = dom.window.document.getElementById("root");
    root = createRoot(container);
    const noop = () => {};
    const baseTask = {
      id: 26,
      title: "Translated workflow task",
      description: "Long description ".repeat(20),
      category: "Tests",
      priority: "Medium",
      activity: true,
      dueDate: null,
      status: "Pending",
      workspaceId: null,
      version: 1,
      ownerId: 1,
      ownerUserName: "Owner",
      assigneeUserId: null,
      assigneeUserName: null,
      isOwner: true,
      canEdit: true,
      canDelete: true,
      canStart: true,
      canComplete: false,
      canSubmit: false,
      canReview: false,
      canShare: false,
      canViewParticipants: true,
      canManageResponsibility: true,
      workflowSubmissionId: null,
    };
    const workflow = {
      submissions: [],
      latest: undefined,
      loading: false,
      busy: false,
      operation: null,
      needsRefresh: false,
      historyError: "",
      failure: "",
      success: "",
      content: "",
      file: null,
      feedback: "",
      pendingUpload: undefined,
      canAttach: false,
      canRetryAttachment: false,
      reviewFilesReady: true,
      reviewFileNotice: "",
      setContent: noop,
      setFile: noop,
      setFeedback: noop,
      setRetryFile: noop,
      submit: async () => {},
      review: async () => {},
      reviewSnapshot: () => ({ files: [] }),
      attachToRevision: async () => {},
      dismissUpload: noop,
      reloadHistory: async () => {},
      sync: async () => {},
    };
    const conversationValue = {
      taskId: 26,
      currentUserId: 1,
      canViewParticipants: true,
      activities: [],
      messages: [],
      activityError: "",
      messageError: "",
      liveError: "",
      loading: false,
      rosterRevision: 0,
      taskRevision: 0,
      reload: async () => {},
      addMessage: noop,
    };
    const attachmentValue = {
      files: [],
      loading: false,
      error: "",
      version: 1,
      uploadsEnabled: false,
      maxFiles: 5,
      maxFileSizeBytes: 1024,
      maxTotalBytes: 2048,
      refresh: async () => {},
      refreshIfStale: async () => {},
      invalidate: async () => {},
      cancel: noop,
    };
    const renderPanel = (task, openSubTasks = 0, completionBlocked = false) =>
      React.createElement(
        AuthContext.Provider,
        {
          value: {
            token: null,
            user: null,
            isAuthenticated: false,
            isRestoring: false,
            loginToContext: noop,
            logout: noop,
          },
        },
        React.createElement(
          LocaleProvider,
          null,
          React.createElement(
            ConversationContext.Provider,
            { value: conversationValue },
            React.createElement(
              AttachmentContext.Provider,
              { value: attachmentValue },
              React.createElement(TaskSubmissionPanel, {
                task,
                workflow,
                openSubTasks,
                statusBusy: false,
                completionBlocked,
                onStart: noop,
                onComplete: noop,
              })
            )
          )
        )
      );

    act(() => {
      root.render(renderPanel(baseTask));
    });

    // Simulate Chrome Translate wrapping every non-empty text node inside .tw-brief in <font><font>...</font></font>.
    const brief = container.querySelector(".tw-brief");
    assert.ok(brief);
    const walker = dom.window.document.createTreeWalker(brief, dom.window.NodeFilter.SHOW_TEXT);
    const textNodes = [];
    while (walker.nextNode()) {
      if (walker.currentNode.nodeValue && walker.currentNode.nodeValue.trim()) {
        textNodes.push(walker.currentNode);
      }
    }
    assert.ok(textNodes.length > 0);
    for (const node of textNodes) {
      const outer = dom.window.document.createElement("font");
      const inner = dom.window.document.createElement("font");
      node.parentNode.insertBefore(outer, node);
      outer.appendChild(inner);
      inner.appendChild(node);
    }

    // Pending -> InProgress (blocked by open subtask)
    act(() => {
      root.render(renderPanel({ ...baseTask, status: "InProgress", canStart: false, version: 2 }, 1, true));
    });
    assert.ok(container.querySelector(".wf-jump"));

    // InProgress (blocked -> unblocked Complete task)
    act(() => {
      root.render(renderPanel({ ...baseTask, status: "InProgress", canStart: false, canComplete: true, version: 3 }, 0, false));
    });
    assert.match(container.textContent, /Complete task|Görevi tamamla/);

    // Toggle collapsible TaskDescription while translated
    const toggle = container.querySelector(".tw-description .tw-inline-action");
    assert.ok(toggle);
    act(() => {
      toggle.click();
    });

    // InProgress -> Completed
    act(() => {
      root.render(renderPanel({ ...baseTask, status: "Completed", canStart: false, canComplete: false, version: 4 }, 0, false));
    });
    assert.match(container.textContent, /Work complete|İş tamamlandı/);
  } finally {
    if (root) act(() => root.unmount());
    await vite.close();
    dom.window.close();
    for (const [key, desc] of saved) {
      if (desc) Object.defineProperty(globalThis, key, desc);
      else delete globalThis[key];
    }
  }
});
