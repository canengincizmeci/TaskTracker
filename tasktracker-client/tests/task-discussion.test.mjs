import assert from "node:assert/strict";
import { after, afterEach, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { act, createElement as h, useState, useCallback } from "react";
import { JSDOM } from "jsdom";
import { HubConnectionBuilder } from "@microsoft/signalr";
import { createServer } from "vite";

const originalHubBuild = HubConnectionBuilder.prototype.build;
const objectUrls = { create: URL.createObjectURL, revoke: URL.revokeObjectURL };
const originalBase = process.env.VITE_API_BASE_URL;
const originals = new Map();
const roots = [];
const hubs = [];
const revokedUrls = [];
let nextUrl = 0;
let dom, vite, client, createRoot, TaskDiscussion, TaskCollaborationPanel, AuthContext;
let TaskCreationForm, TaskMlConsentDialog, createEmptyTaskCreationValue;
let TaskInvitationDetailPage, TaskInvitationsPage, NotificationsPage, MemoryRouter, Routes, Route;
let TaskDetailPage, LocaleContext, notificationHubConnection;
const task = { id: 9, ownerId: 1, canViewParticipants: true, title: "Local work" };
const messagesPath = "/TaskWorkspace/9/messages";
const deliveryPath = messagesPath + "/delivery";
const filesPath = "/TaskAttachment/task/9";
const limits = { uploadsEnabled: true, maxFiles: 3, maxFileSizeBytes: 20, maxTotalBytes: 40 };

before(async () => {
  dom = new JSDOM("<html><body></body></html>", { url: "http://localhost/" });
  const dialog = dom.window.HTMLDialogElement.prototype;
  dialog.showModal = function () { this.open = true; };
  dialog.close = function () { this.open = false; };
  for (const [key, value] of Object.entries({ window: dom.window, document: dom.window.document,
    Node: dom.window.Node, HTMLElement: dom.window.HTMLElement, localStorage: dom.window.localStorage,
    sessionStorage: dom.window.sessionStorage, FormData: dom.window.FormData, File: dom.window.File,
    IS_REACT_ACT_ENVIRONMENT: true })) {
    originals.set(key, Object.getOwnPropertyDescriptor(globalThis, key));
    Object.defineProperty(globalThis, key, { configurable: true, value });
  }
  URL.createObjectURL = () => `blob:discussion-test-${++nextUrl}`;
  URL.revokeObjectURL = value => revokedUrls.push(value);
  HubConnectionBuilder.prototype.build = function () {
    const handlers = new Map();
    const listeners = new Map();
    hubs.push(handlers);
    const emit = (name, ...args) => Promise.all([...listeners.get(name) ?? []].map(callback => callback(...args)));
    return { on(name, callback) {
      const collection = listeners.get(name) ?? new Set();
      collection.add(callback); listeners.set(name, collection);
      handlers.set(name, (...args) => emit(name, ...args));
    }, off: (name, callback) => listeners.get(name)?.delete(callback), emit, start: async () => {}, stop: async () => {},
    invoke: async () => {}, onreconnecting() {}, onreconnected() {}, onclose() {} };
  };
  ({ createRoot } = await import("react-dom/client"));
  process.env.VITE_API_BASE_URL = "http://localhost/api";
  vite = await createServer({
    root: fileURLToPath(new URL("..", import.meta.url)), configFile: false, appType: "custom",
    plugins: [{
      name: "discussion-test-styles", enforce: "pre",
      resolveId(source) { if (source.endsWith(".css")) return "\0discussion-test-style"; },
      load(id) { if (id === "\0discussion-test-style") return "export default {}"; },
    }],
    optimizeDeps: { noDiscovery: true }, server: { middlewareMode: true, hmr: false, ws: false, watch: null },
  });
  ({ default: client } = await vite.ssrLoadModule("/src/api/axiosClient.ts"));
  ({ default: TaskDiscussion } = await vite.ssrLoadModule("/src/components/TaskDiscussion.tsx"));
  ({ default: TaskCollaborationPanel } = await vite.ssrLoadModule("/src/components/TaskCollaborationPanel.tsx"));
  ({ AuthContext } = await vite.ssrLoadModule("/src/context/authContextValue.ts"));
  ({ default: TaskCreationForm } = await vite.ssrLoadModule("/src/components/TaskCreationForm.tsx"));
  ({ default: TaskMlConsentDialog } = await vite.ssrLoadModule("/src/components/TaskMlConsentDialog.tsx"));
  ({ default: TaskInvitationDetailPage } = await vite.ssrLoadModule("/src/pages/TaskInvitationDetailPage.tsx"));
  ({ default: TaskInvitationsPage } = await vite.ssrLoadModule("/src/pages/TaskInvitationsPage.tsx"));
  ({ default: NotificationsPage } = await vite.ssrLoadModule("/src/pages/NotificationsPage.tsx"));
  ({ default: TaskDetailPage } = await vite.ssrLoadModule("/src/pages/TaskDetailPage.tsx"));
  ({ LocaleContext } = await vite.ssrLoadModule("/src/i18n/localeContext.ts"));
  ({ notificationHubConnection } = await vite.ssrLoadModule("/src/services/signalRService.ts"));
  ({ MemoryRouter, Routes, Route } = await import("react-router-dom"));
  ({ createEmptyTaskCreationValue } = await vite.ssrLoadModule("/src/types/taskCreationForm.ts"));
});

afterEach(async () => {
  await act(async () => roots.splice(0).forEach(root => root.unmount()));
  document.body.replaceChildren();
  hubs.length = 0;
  revokedUrls.length = 0;
});

after(async () => {
  await vite?.close();
  HubConnectionBuilder.prototype.build = originalHubBuild;
  URL.createObjectURL = objectUrls.create;
  URL.revokeObjectURL = objectUrls.revoke;
  if (originalBase === undefined) delete process.env.VITE_API_BASE_URL;
  else process.env.VITE_API_BASE_URL = originalBase;
  dom?.window.close();
  for (const [key, descriptor] of originals) {
    if (descriptor) Object.defineProperty(globalThis, key, descriptor);
    else delete globalThis[key];
  }
});

function mockDiscussion({ settings = limits, onSend } = {}) {
  const messages = [];
  const files = [];
  const requests = [];
  client.defaults.adapter = async config => {
    requests.push(config);
    if (config.url === deliveryPath) return { data: await onSend?.(config, messages, files) };
    if (config.url === messagesPath + "/attachment-settings") return { data: settings };
    if (config.url === messagesPath) return { data: messages.slice() };
    if (config.url === filesPath) return { data: files.slice() };
    if (config.url === "/TaskWorkspace/9/activity") return { data: [] };
    if (config.url.startsWith("/TaskAttachment/") && config.url.endsWith("/download")) {
      assert.equal(config.responseType, "blob");
      return { data: new Blob(["preview"]) };
    }
    throw new Error(`Unexpected request ${config.url}`);
  };
  return requests;
}

async function openDiscussion(userId = 1, Discussion = TaskDiscussion) {
  const host = document.createElement("main");
  document.body.append(host);
  const root = createRoot(host);
  roots.push(root);
  const identifier = "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier";
  const token = `head.${Buffer.from(JSON.stringify({ [identifier]: userId.toString() })).toString("base64url")}.sig`;
  const auth = { token, user: { role: "User", email: `user${userId}@example.test` } };
  function Harness() {
    const [revoked, setRevoked] = useState(false);
    const revoke = useCallback(() => setRevoked(true), []);
    return revoked ? h("p", null, "Access removed") :
      h(AuthContext.Provider, { value: auth }, h(TaskCollaborationPanel, {
        task, view: "discussion", onTaskChanged: () => undefined, onAccessRevoked: revoke,
      }, h(Discussion)));
  }
  await act(async () => root.render(h(Harness)));
  return host;
}

const button = (host, label) => [...host.querySelectorAll("button")].find(item => item.textContent.trim() === label);
const fileInput = host => host.querySelector('input[type="file"]');
const sent = requests => requests.filter(item => item.url === deliveryPath);

async function until(assertion) {
  let error;
  for (let attempt = 0; attempt < 80; attempt++) {
    try { assertion(); return; } catch (reason) { error = reason; }
    await act(async () => { await new Promise(resolve => setTimeout(resolve, 10)); });
  }
  throw error;
}

async function click(element) {
  assert.ok(element, "Expected an interactive element");
  await act(async () => element.click());
}

async function choose(host, ...files) {
  const input = fileInput(host);
  assert.ok(input?.multiple);
  Object.defineProperty(input, "files", { configurable: true, value: files });
  await act(async () => input.dispatchEvent(new dom.window.Event("change", { bubbles: true })));
}

async function enterText(host, text) {
  const textarea = host.querySelector("textarea");
  await act(async () => {
    Object.getOwnPropertyDescriptor(Object.getPrototypeOf(textarea), "value").set.call(textarea, text);
    textarea.dispatchEvent(new dom.window.Event("input", { bubbles: true }));
  });
}

function receipt(id, content, count) {
  return { id, content, deliveryFileCount: count, senderUserId: 1, senderUserName: "Owner", createdAt: "2026-11-21T08:00:00Z" };
}

test("history jumps use a visible message once and fall back to the tab if it aged out", async t => {
  const { requestAnimationFrame, cancelAnimationFrame } = globalThis;
  globalThis.requestAnimationFrame = fn => setTimeout(fn, 0);
  globalThis.cancelAnimationFrame = clearTimeout;
  t.after(() => {
    if (requestAnimationFrame) globalThis.requestAnimationFrame = requestAnimationFrame;
    else delete globalThis.requestAnimationFrame;
    if (cancelAnimationFrame) globalThis.cancelAnimationFrame = cancelAnimationFrame;
    else delete globalThis.cancelAnimationFrame;
  });
  const requests = mockDiscussion();
  const jumpRequest = { current: null };
  function Entry() {
    const [active, setActive] = useState(false);
    return h("section", null,
      h("button", { id: "tab-discussion", onClick: () => setActive(!active) }, "Toggle"),
      h(TaskDiscussion, { active, jumpRequest }));
  }
  const host = await openDiscussion(1, Entry);
  const live = hubs.find(hub => hub.has("TaskMessageCreated"));
  await act(async () => live.get("TaskMessageCreated")(receipt(7, "A visible message", 0)));
  const tab = host.querySelector("#tab-discussion");
  jumpRequest.current = 7;
  await click(tab);
  await until(() => assert.equal(document.activeElement.id, "discussion-message-7"));
  assert.equal(jumpRequest.current, null);
  await enterText(host, "Draft still in progress");
  await click(tab);
  jumpRequest.current = 4;
  await click(tab);
  await until(() => assert.equal(document.activeElement.id, "tab-discussion"));
  assert.equal(jumpRequest.current, null);
  assert.equal(host.querySelector("#workspace-message").value, "Draft still in progress");
  assert.equal(sent(requests).length, 0);
});

function attachment(id, messageId, name, mime) {
  return { id, taskRequestId: 9, taskMessageId: messageId, kind: "Message", fileName: name,
    contentType: mime, sizeBytes: 5, canDelete: false };
}

test("task creation defaults to no consent and submits with or without an explicit opt-in", async () => {
  const host = document.createElement("main");
  document.body.append(host);
  const root = createRoot(host);
  roots.push(root);
  const decisions = [];
  function Harness() {
    const [value, setValue] = useState(() => ({ ...createEmptyTaskCreationValue(),
      title: "Fixture task", description: "Complete draft", category: "Testing" }));
    return h(TaskCreationForm, {
      idPrefix: "test-task", value, onChange: setValue, onSubmit: draft => decisions.push(draft.mlConsentGranted),
      submitting: false, onCancel: () => {},
    });
  }
  await act(async () => root.render(h(Harness)));
  const checkbox = host.querySelector('input[name="mlConsentGranted"]');
  assert.equal(checkbox.checked, false);
  assert.equal(checkbox.required, false);
  await click(button(host, "Create task"));
  await click(checkbox);
  await click(button(host, "Create task"));
  assert.deepEqual(decisions, [false, true]);
});

test("live task counters measure the submitted UTF-16 text and keep oversized drafts editable", async () => {
  const host = document.createElement("main");
  document.body.append(host);
  const root = createRoot(host);
  roots.push(root);
  const submitted = [];
  function Harness() {
    const [value, setValue] = useState(() => ({ ...createEmptyTaskCreationValue(), description: "Complete draft", category: "Testing" }));
    return h(TaskCreationForm, { idPrefix: "counter-task", value, onChange: setValue,
      onSubmit: draft => submitted.push(draft.title), submitting: false, onCancel: () => {} });
  }
  await act(async () => root.render(h(LocaleContext.Provider, { value: { language: "tr" } }, h(Harness))));
  const title = host.querySelector('[name="title"]');
  const setTitle = async value => act(async () => {
    Object.getOwnPropertyDescriptor(Object.getPrototypeOf(title), "value").set.call(title, value);
    title.dispatchEvent(new dom.window.Event("input", { bubbles: true }));
  });
  const submit = () => act(async () => host.querySelector("form").dispatchEvent(new dom.window.Event("submit", { bubbles: true, cancelable: true })));
  await setTitle("\u0085İI\u0307🙂 ");
  assert.match(title.parentElement.textContent, /5 \/ 100/);
  assert.equal(title.hasAttribute("maxlength"), false);
  const hint = dom.window.document.getElementById(title.getAttribute("aria-describedby"));
  assert.equal(hint.getAttribute("aria-label"), "100 karakterden 5 kullanıldı");
  await submit();
  assert.deepEqual(submitted, ["İI\u0307🙂"]);
  await setTitle("ş".repeat(101));
  assert.equal(title.value.length, 101);
  assert.equal(title.getAttribute("aria-invalid"), "true");
  assert.match(title.parentElement.querySelector('[role="status"]').textContent, /En fazla 100 karakter/);
  await submit();
  assert.equal(submitted.length, 1);
  assert.equal(document.activeElement, title);
});

test("completed-task consent settings submit an explicit revoke with the task version", async () => {
  const host = document.createElement("main");
  document.body.append(host);
  const root = createRoot(host);
  roots.push(root);
  const requests = [];
  let saved = 0;
  client.defaults.adapter = async config => {
    requests.push({ url: config.url, method: config.method, body: JSON.parse(config.data) });
    return { data: "Saved" };
  };
  await act(async () => root.render(h(TaskMlConsentDialog, {
    task: { id: 9, version: 4, mlConsent: { granted: true }, status: "Completed" },
    onClose: () => {}, refreshTask: async () => 5, onSaved: async () => { saved++; },
  })));
  const checkbox = host.querySelector('input[name="mlConsentGranted"]');
  assert.equal(checkbox.checked, true);
  assert.equal(button(host, "Save consent").disabled, true);
  await click(checkbox);
  await click(button(host, "Save consent"));
  assert.deepEqual(requests, [{ url: "/TaskRequest/9/ml-consent", method: "put", body: { granted: false, version: 4 } }]);
  assert.equal(saved, 1);
});

for (const [description, select, accept, refreshPolicy] of [
  ["accepts without granting consent by default", false, true, false],
  ["includes the policy only when explicitly opted in", true, true, false],
  ["does not grant consent when declining", true, false, false],
  ["requires a new opt-in when the offered policy changes", true, true, true],
]) {
  test(`collaborative invitation ${description}`, async () => {
    let policyVersion = "collaborative-1.0";
    const requests = [];
    client.defaults.adapter = async config => {
      if (config.url === "/TaskShare/invitation-details/4") return { data: {
        id: 4, taskRequestId: 9, taskTitle: "Shared work", permission: "Edit", status: "Pending",
        canAccept: true, canReject: true, createdAt: new Date().toISOString(),
        collaborativeMlConsentPolicyVersion: policyVersion,
      } };
      assert.equal(config.url, "/TaskShare/invitations/4/respond");
      requests.push(JSON.parse(config.data));
      return { data: "Saved" };
    };
    const host = document.createElement("main");
    document.body.append(host);
    const root = createRoot(host);
    roots.push(root);
    await act(async () => root.render(h(AuthContext.Provider, { value: { user: { role: "User" } } },
      h(MemoryRouter, { initialEntries: ["/tasks/invitations/4"] }, h(Routes, {},
        h(Route, { path: "/tasks/invitations/:invitationId", element: h(TaskInvitationDetailPage) }),
        h(Route, { path: "*", element: h("p", {}, "Response saved") }))))));

    const consent = () => host.querySelector('input[name="collaborativeMlConsent"]');
    await until(() => assert.equal(consent()?.checked, false));
    assert.equal(consent().required, false);
    if (select) await click(consent());
    if (refreshPolicy) {
      policyVersion = "collaborative-2.0";
      await act(async () => window.dispatchEvent(new dom.window.Event("focus")));
      await until(() => assert.equal(consent()?.checked, false));
    }
    await click(button(host, accept ? "Accept invitation" : "Reject invitation"));
    await until(() => assert.match(host.textContent, /Response saved/));
    assert.deepEqual(requests, [{ accept, responseMessage: null,
      ...(select && accept && !refreshPolicy ? { collaborativeMlConsentPolicyVersion: policyVersion } : {}) }]);
  });
}

test("admin user can load invitation details and accept a pending invitation", async () => {
  const requests = [];
  client.defaults.adapter = async config => {
    if (config.url === "/TaskShare/invitation-details/4") return { data: {
      id: 4, taskRequestId: 9, taskTitle: "Admin invite task", permission: "Edit", status: "Pending",
      canAccept: true, canReject: true, createdAt: new Date().toISOString(),
    } };
    assert.equal(config.url, "/TaskShare/invitations/4/respond");
    requests.push(JSON.parse(config.data));
    return { data: "Saved" };
  };
  const host = document.createElement("main");
  document.body.append(host);
  const root = createRoot(host);
  roots.push(root);
  await act(async () => root.render(h(AuthContext.Provider, { value: { user: { role: "Admin" } } },
    h(MemoryRouter, { initialEntries: ["/tasks/invitations/4"] }, h(Routes, {},
      h(Route, { path: "/tasks/invitations/:invitationId", element: h(TaskInvitationDetailPage) }),
      h(Route, { path: "*", element: h("p", {}, "Response saved") }))))));

  await until(() => assert.match(host.textContent, /Admin invite task/));
  await click(button(host, "Accept invitation"));
  await until(() => assert.match(host.textContent, /Response saved/));
  assert.deepEqual(requests, [{ accept: true, responseMessage: null }]);
});

test("a workspace participant revokes only their collaborative consent through task settings", async () => {
  const host = document.createElement("main");
  document.body.append(host);
  const root = createRoot(host);
  roots.push(root);
  const requests = [];
  client.defaults.adapter = async config => {
    requests.push({ url: config.url, method: config.method, body: JSON.parse(config.data) });
    return { data: "Saved" };
  };
  await act(async () => root.render(h(TaskMlConsentDialog, {
    collaborative: true,
    task: { id: 9, version: 4, workspaceId: 1, collaborativeMlConsent: { granted: true, currentPolicyVersion: "collaborative-1.0" } },
    onClose: () => {}, refreshTask: async () => 5, onSaved: async () => {},
  })));
  const checkbox = host.querySelector('input[name="collaborativeMlConsent"]');
  assert.equal(checkbox.checked, true);
  assert.equal(button(host, "Save consent").disabled, true);
  await click(checkbox);
  await click(button(host, "Save consent"));
  assert.deepEqual(requests, [{ url: "/TaskRequest/9/collaborative-ml-consent", method: "put",
    body: { granted: false, version: 4, policyVersion: "collaborative-1.0" } }]);
});

test("text-only messages remain available when uploads are disabled", async () => {
  const requests = mockDiscussion({ settings: { ...limits, uploadsEnabled: false },
    onSend: config => receipt(1, config.data.get("content"), 0) });
  const view = await openDiscussion();
  await until(() => assert.match(view.textContent, /uploads are unavailable/));
  assert.ok(!fileInput(view));
  assert.equal(button(view, "Send").disabled, true);
  await enterText(view, "Text only");
  const original = Object.getOwnPropertyDescriptor(crypto, "randomUUID");
  Object.defineProperty(crypto, "randomUUID", { configurable: true, value: undefined });
  try { await click(button(view, "Send")); }
  finally {
    if (original) Object.defineProperty(crypto, "randomUUID", original);
    else delete crypto.randomUUID;
  }
  await until(() => assert.equal(view.querySelector(".tc-message article p")?.textContent, "Text only"));
  assert.equal(sent(requests).length, 1);
  assert.match(sent(requests)[0].data.get("clientRequestId"), /^[\da-f]{8}-(?:[\da-f]{4}-){1}4[\da-f]{3}-[89ab][\da-f]{3}-[\da-f]{12}$/);
  assert.equal(sent(requests)[0].data.getAll("files").length, 0);
});

test("different files with matching names and metadata remain individually selectable", async () => {
  const requests = mockDiscussion({ onSend: config => receipt(2, config.data.get("content") ?? "", 2) });
  const view = await openDiscussion();
  await until(() => assert.ok(fileInput(view)));
  await choose(view, new File(["1"], "plan.txt", { lastModified: 1000 }), new File(["2"], "plan.txt", { lastModified: 1000 }));
  assert.equal(view.querySelectorAll('[aria-label="Remove plan.txt"]').length, 2);
  await click(button(view, "Send"));
  assert.deepEqual(sent(requests)[0].data.getAll("files").map(file => file.name), ["plan.txt", "plan.txt"]);
});

test("file-only messages preview selections, restore removal focus, and send once while showing progress", async () => {
  let finish;
  const requests = mockDiscussion({ onSend: async (config, messages, files) => {
    config.onUploadProgress({ loaded: 5, total: 10 });
    const item = await new Promise(resolve => { finish = resolve; });
    messages.push(item);
    files.push(attachment(15, item.id, "draft.txt", "text/plain"));
    return item;
  } });
  const view = await openDiscussion();
  await until(() => assert.ok(fileInput(view)));
  await choose(view, new File(["1"], "remove.txt"), new File(["2"], "draft.txt"));
  assert.match(view.querySelector('[aria-label="Selected attachments"]').textContent, /remove.txt.*draft.txt/);
  const remove = view.querySelector('[aria-label="Remove remove.txt"]');
  remove.focus();
  await click(remove);
  assert.equal(document.activeElement.getAttribute("aria-label"), "Remove draft.txt");
  await click(button(view, "Send"));
  await until(() => assert.equal(view.querySelector("progress")?.value, 50));
  await act(async () => view.querySelector("form").dispatchEvent(new dom.window.Event("submit", { bubbles: true, cancelable: true })));
  assert.equal(sent(requests).length, 1);
  assert.equal(sent(requests)[0].data.get("content"), null);
  assert.deepEqual(sent(requests)[0].data.getAll("files").map(file => file.name), ["draft.txt"]);
  await act(async () => finish(receipt(3, "", 1)));
  await until(() => assert.ok(view.querySelector('[aria-label="Download draft.txt"]')));
  assert.match(view.textContent, /Message and attachments sent/);
});

test("an uncertain send retries the same batch and a second viewer receives the message and both attachments", async () => {
  let saved;
  let attempted = false;
  const requests = mockDiscussion({ onSend: async (config, messages, files) => {
    if (!attempted) {
      attempted = true;
      saved = receipt(7, config.data.get("content"), 2);
      messages.push(saved);
      files.push(attachment(26, 7, "diagram.png", "image/png"), attachment(27, 7, "source.txt", "text/plain"));
      for (const hub of hubs) {
        hub.get("TaskMessageCreated")(saved);
        hub.get("TaskAttachmentsChanged")();
      }
      throw { isAxiosError: true, response: { status: 500, data: {} } };
    }
    return saved;
  } });
  const author = await openDiscussion();
  const reader = await openDiscussion(2);
  await until(() => { assert.equal(hubs.length, 2); assert.ok(fileInput(author)); });
  await enterText(author, "Two attachments");
  await choose(author, new File(["image"], "diagram.png", { type: "image/png" }), new File(["text"], "source.txt"));
  await click(button(author, "Send"));
  await until(() => assert.match(author.textContent, /Delivery could not be confirmed/));
  assert.equal(author.querySelector("textarea").disabled, true);
  await click(button(author, "Retry delivery"));
  await until(() => assert.ok(reader.querySelector('[aria-label="Download source.txt"]')));
  await until(() => assert.ok(reader.querySelector('img[alt="Preview of diagram.png"]')));
  assert.equal(reader.querySelectorAll(".tc-message").length, 1);
  assert.equal(author.querySelectorAll(".tc-message").length, 1);
  assert.match(reader.querySelector(".tc-message").textContent, /Two attachments/);
  const deliveries = sent(requests);
  assert.equal(deliveries.length, 2);
  assert.equal(deliveries[0].data.get("clientRequestId"), deliveries[1].data.get("clientRequestId"));
  assert.deepEqual(deliveries[1].data.getAll("files").map(file => file.name), ["diagram.png", "source.txt"]);
  const preview = reader.querySelector('img[alt="Preview of diagram.png"]').getAttribute("src");
  await act(async () => hubs[1].get("TaskAccessRevoked")(9));
  assert.match(reader.textContent, /Access removed/);
  assert.doesNotMatch(reader.textContent, /Two attachments|diagram.png/);
  assert.ok(revokedUrls.includes(preview));
});

test("invalid selections are explained and scanner failures keep the draft editable", async () => {
  const requests = mockDiscussion({ settings: { ...limits, maxFiles: 1, maxFileSizeBytes: 5 },
    onSend: () => { throw { isAxiosError: true, response: { status: 503,
      data: { code: "file_scan_unavailable", message: "File scanning is unavailable." } } }; } });
  const view = await openDiscussion();
  await until(() => assert.ok(fileInput(view)));
  await choose(view, new File(["text"], "program.exe"));
  assert.match(view.textContent, /program.exe.*Choose a PDF/);
  await choose(view, new File(["larger"], "large.txt"));
  assert.match(view.textContent, /large.txt.*5 B limit/);
  await choose(view, new File(["1"], "one.txt"), new File(["2"], "two.txt"));
  assert.match(view.textContent, /Choose at most 1/);
  await choose(view, new File(["okay"], "valid.txt"));
  await click(button(view, "Send"));
  await until(() => assert.match(view.textContent, /File scanning is unavailable/));
  assert.equal(view.querySelector("textarea").disabled, false);
  assert.ok(view.querySelector('[aria-label="Remove valid.txt"]'));
  assert.equal(sent(requests).length, 1);
});

test("rejecting from the invitation list returns focus and announces the updated count", async () => {
  client.defaults.adapter = async config => {
    if (config.url === "/TaskShare/get-user-invitations") return { data: [{
      id: 4, taskTitle: "Keyboard invitation", permission: "View", status: "Pending",
      canAccept: true, canReject: true, createdAt: new Date().toISOString(),
    }] };
    assert.equal(config.url, "/TaskShare/reject-invitation/4");
    return { data: "Saved" };
  };

  const host = document.createElement("div");
  document.body.append(host);
  const root = createRoot(host);
  roots.push(root);
  await act(async () => root.render(h(AuthContext.Provider, { value: { user: { role: "User" } } },
    h(MemoryRouter, {}, h(TaskInvitationsPage)))));
  await until(() => assert.match(host.textContent, /1 pending invitation/));
  const reject = host.querySelector('button[aria-label="Reject invitation to Keyboard invitation"]');
  reject.focus();
  await click(reject);
  await until(() => assert.equal(document.activeElement, host.querySelector("h1")));
  assert.match(host.querySelector('[role="status"]').textContent, /0 pending invitations/);
});

test("marking a focused notification as read focuses the retained row", async () => {
  let count = 1;
  client.defaults.adapter = async config => {
    if (config.url === "/Notification/unread-count") return { data: { count } };
    if (config.url === "/Notification/user-notifications/page") return { data: { nextBeforeId: null, items: [{
      id: 4, title: "Keyboard notification", message: "Synthetic notification",
      isRead: false, createdAt: new Date().toISOString(),
    }] } };
    assert.equal(config.url, "/Notification/mark-as-read/4");
    count = 0;
    return { data: "Saved" };
  };

  const host = document.createElement("div");
  document.body.append(host);
  const root = createRoot(host);
  roots.push(root);
  await act(async () => root.render(h(AuthContext.Provider, { value: { token: "inbox-user" } }, h(MemoryRouter, {}, h(NotificationsPage)))));
  await until(() => assert.match(host.textContent, /Keyboard notification/));
  const mark = host.querySelector('button[aria-label="Mark Keyboard notification as read"]');
  mark.focus();
  await click(mark);
  await until(() => assert.equal(document.activeElement, host.querySelector(".inbox-row--read")));
  await until(() => assert.match(host.querySelector('[aria-live="polite"]').textContent, /0 unread/i));
});

test("notification pages keep the cursor stable across SignalR arrivals and show server unread totals", async () => {
  const requests = [];
  const notification = id => ({ id, title: `Notice ${id}`, message: "Synthetic notification", isRead: false,
    createdAt: "2026-12-04T12:00:00Z" });
  let count = 15;
  client.defaults.adapter = async config => {
    if (config.url === "/Notification/unread-count") return { data: { count } };
    assert.equal(config.url, "/Notification/user-notifications/page");
    requests.push(config.params.beforeId);
    return { data: config.params.beforeId === 4 ? { items: [notification(3)], nextBeforeId: null }
      : { items: [notification(5), notification(4)], nextBeforeId: 4 } };
  };
  const host = document.createElement("div");
  document.body.append(host);
  const root = createRoot(host);
  roots.push(root);
  await act(async () => root.render(h(AuthContext.Provider, { value: { token: "inbox-user" } }, h(MemoryRouter, {}, h(NotificationsPage)))));
  await until(() => assert.match(host.textContent, /15 unread/));
  count = 16;
  await act(async () => notificationHubConnection.emit("ReceiveNotification", notification(6)));
  await act(async () => notificationHubConnection.emit("ReceiveNotification", notification(6)));
  await until(() => assert.match(host.textContent, /16 unread/));
  await click(button(host, "Load more notifications"));
  assert.deepEqual(requests, [undefined, 4]);
  assert.deepEqual([...host.querySelectorAll(".inbox-row h3")].map(row => row.textContent), ["Notice 6", "Notice 5", "Notice 4", "Notice 3"]);
  assert.equal(button(host, "Load more notifications"), undefined);
});

test("localized legacy task errors retain their access and missing-record states", async () => {
  const host = document.createElement("div");
  document.body.append(host);
  const root = createRoot(host);
  roots.push(root);

  const cases = [
    ["en", "The requested record was not found.", "Task not found"],
    ["tr", "İstenen kayıt bulunamadı.", "Görev bulunamadı"],
    ["en", "You do not have permission to perform this action.", "Task unavailable"],
    ["tr", "Bu işlemi yapma yetkiniz yok.", "Göreve erişilemiyor"],
  ];
  for (const [language, data, heading] of cases) {
    client.defaults.adapter = async () => { throw { isAxiosError: true, response: { status: 400, data } }; };
    await act(async () => root.render(h(LocaleContext.Provider, { key: heading, value: { language } },
      h(AuthContext.Provider, { value: { token: "session" } },
        h(MemoryRouter, { initialEntries: ["/tasks/task-detail/9"] },
          h(Routes, {}, h(Route, { path: "/tasks/task-detail/:taskId", element: h(TaskDetailPage) })))))));
    await until(() => assert.equal(host.querySelector('[role="alert"] h1')?.textContent, heading));
    assert.equal(host.querySelector('[role="alert"] button'), null);
  }
});
