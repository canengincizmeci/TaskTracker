import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { after, afterEach, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { act, createElement as h, useCallback, useLayoutEffect, useState } from "react";
import { JSDOM } from "jsdom";
import { HubConnectionBuilder } from "@microsoft/signalr";
import { createServer } from "vite";

const originalHubBuild = HubConnectionBuilder.prototype.build;
const objectUrls = { create: URL.createObjectURL, revoke: URL.revokeObjectURL };
const revokedUrls = [];
let nextPreviewUrl = 0;
const apiBase = process.env.VITE_API_BASE_URL;
const hubs = [];
let vite, client, dom, createRoot, MemoryRouter, useLocation, TaskWorkspace, TaskCollaborationPanel, AuthContext, AppRouter, DashboardPage, root;
const globals = new Map();
const taskId = 8;
const collection = `/TaskRequest/${taskId}/subtasks`;
const route = `/tasks/task-detail/${taskId}`;
const id = 27;
const resource = `${collection}/${id}`;
const initialParent = {
  id: taskId, title: "Parent task", description: "Parent description", category: "Tests", priority: "Medium",
  activity: true, dueDate: null, status: "InProgress", workspaceId: null, version: 97, ownerId: 1, ownerUserName: "Owner",
  assigneeUserId: null, assigneeUserName: null, isOwner: true, canViewParticipants: true, canManageResponsibility: true,
};
function item(overrides = {}) {
  return {
    id, taskRequestId: taskId, createdByUserId: 1, title: "Check citations", description: "Verify the references",
    assigneeUserId: null, assigneeUserName: null, status: "Pending", priority: "High", dueDate: "2099-04-07",
    createdAt: "2026-09-08T10:00:00Z", version: 3, currentSubmissionId: null,
    capabilities: { canEdit: true, canDelete: true, canAssign: true, canStart: true, canComplete: true, canCancel: true },
    ...overrides,
  };
}
function error(status, message) {
  return { isAxiosError: true, response: { status, data: { message } } };
}
function mockApi({ children = [], revisions = {}, activity = {}, files = {}, extra = {}, mutate, listError } = {}) {
  const requests = [];
  client.defaults.adapter = async config => {
    const body = typeof config.data === "string" ? JSON.parse(config.data) : config.data;
    const request = { method: config.method, url: config.url, body, params: config.params, signal: config.signal,
      onUploadProgress: config.onUploadProgress };
    requests.push(request);
    if (config.method !== "get") return { data: await mutate?.(request) };
    if (config.url === collection) {
      const failure = listError?.();
      if (failure) throw failure;
      return { data: children.slice() };
    }
    if (config.url.startsWith(collection + "/")) {
      const [, key, kind] = config.url.slice(collection.length).split("/");
      const child = children.find(value => value.id === Number(key));
      if (!child) throw error(404, "Not found");
      return { data: kind === "submissions" ? revisions[key] ?? [] : kind === "activity" ? activity[key] ?? [] :
        kind === "submission-files" ? files[key] ?? { version: child.version, uploadsEnabled: false, uploadSubmissionId: null, files: [] } : child };
    }
    if (Object.hasOwn(extra, config.url)) return { data: extra[config.url] };
    if (config.url.startsWith("/TaskWorkspace/") || config.url.startsWith("/TaskAttachment/") ||
        config.url === `/TaskRequest/${taskId}/submissions` || config.url.startsWith("/TaskShare/"))
      return { data: [] };
    throw new Error(`Unexpected request ${config.method} ${config.url}`);
  };
  return requests;
}

before(async () => {
  dom = new JSDOM("<!doctype html><html><body></body></html>", { url: "http://localhost/" });
  const environment = { window: dom.window, document: dom.window.document, sessionStorage: dom.window.sessionStorage,
    localStorage: dom.window.localStorage, Node: dom.window.Node, HTMLElement: dom.window.HTMLElement,
    FormData: dom.window.FormData, File: dom.window.File,
    IS_REACT_ACT_ENVIRONMENT: true };
  for (const [key, value] of Object.entries(environment)) {
    globals.set(key, Object.getOwnPropertyDescriptor(globalThis, key));
    Object.defineProperty(globalThis, key, { configurable: true, value });
  }
  URL.createObjectURL = () => `blob:subtask-preview-${++nextPreviewUrl}`;
  URL.revokeObjectURL = value => revokedUrls.push(value);
  // Model the native dialog lifecycle and Escape's cancel event in the Node DOM.
  const dialog = dom.window.HTMLDialogElement.prototype;
  dialog.showModal = function () {
    this.open = true;
    this.querySelector("input, button")?.focus();
  };
  dialog.close = function () {
    this.open = false;
    if (this.contains(document.activeElement)) document.activeElement.blur();
  };
  document.addEventListener("keydown", event => {
    if (event.key === "Escape" && event.target.closest("dialog[open]")) {
      event.target.closest("dialog[open]").dispatchEvent(new dom.window.Event("cancel", { cancelable: true }));
    }
  });
  HubConnectionBuilder.prototype.build = function () {
    const handlers = new Map();
    const hub = { handlers, start: async () => {}, stop: async () => {}, invoke: async () => {},
      on: (event, handler) => handlers.set(event, handler), onreconnecting() {}, onreconnected() {}, onclose() {} };
    hubs.push(hub);
    return hub;
  };
  ({ createRoot } = await import("react-dom/client"));
  ({ MemoryRouter, useLocation } = await import("react-router-dom"));
  process.env.VITE_API_BASE_URL = "http://localhost/api";
  vite = await createServer({ root: fileURLToPath(new URL("..", import.meta.url)), configFile: false, appType: "custom",
    plugins: [{
      name: "dom-test-styles", enforce: "pre",
      resolveId(source) { if (source.endsWith(".css")) return "\0dom-test-style"; },
      load(id) { if (id === "\0dom-test-style") return "export default {}"; },
    }],
    optimizeDeps: { noDiscovery: true, include: [] }, server: { middlewareMode: true, hmr: false, ws: false, watch: null } });
  ({ default: client } = await vite.ssrLoadModule("/src/api/axiosClient.ts"));
  ({ default: TaskWorkspace } = await vite.ssrLoadModule("/src/components/TaskWorkspace.tsx"));
  ({ default: TaskCollaborationPanel } = await vite.ssrLoadModule("/src/components/TaskCollaborationPanel.tsx"));
  ({ AuthContext } = await vite.ssrLoadModule("/src/context/authContextValue.ts"));
  ({ default: AppRouter } = await vite.ssrLoadModule("/src/router/AppRouter.tsx"));
  ({ default: DashboardPage } = await vite.ssrLoadModule("/src/pages/DashboardPage.tsx"));
});

afterEach(async () => {
  if (root) await act(async () => root.unmount());
  root = undefined;
  document.body.replaceChildren();
  sessionStorage.clear();
  hubs.length = 0;
  revokedUrls.length = 0;
});

after(async () => {
  await vite?.close();
  URL.createObjectURL = objectUrls.create;
  URL.revokeObjectURL = objectUrls.revoke;
  if (apiBase === undefined) delete process.env.VITE_API_BASE_URL;
  else process.env.VITE_API_BASE_URL = apiBase;
  HubConnectionBuilder.prototype.build = originalHubBuild;
  dom?.window.close();
  for (const [key, descriptor] of globals) {
    if (descriptor) Object.defineProperty(globalThis, key, descriptor);
    else delete globalThis[key];
  }
});

async function render(element, entry = route) {
  const host = document.createElement("div");
  document.body.append(host);
  root = createRoot(host);
  await act(async () => root.render(h(MemoryRouter, { initialEntries: [entry] }, element)));
}

async function workspace(parent = {}, entry = route, userId = 1) {
  const task = { ...initialParent, ...parent };
  const refreshTask = async () => task.version;
  const token = `fixtures.${Buffer.from(JSON.stringify({
    "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier": String(userId),
  })).toString("base64url")}.token`;
  function Harness() {
    const [revoked, revoke] = useState(false);
    const accessRevoked = useCallback(() => revoke(true), []);
    const { search } = useLocation();
    const view = new URLSearchParams(search).get("view") ?? "work";
    if (revoked) return h("p", null, "Access removed");
    return h(AuthContext.Provider, { value: { token, user: { role: "User", email: "fixture@example.test" } } },
      h(TaskCollaborationPanel, { task, view, onTaskChanged: refreshTask, onAccessRevoked: accessRevoked },
        h(TaskWorkspace, { task, view, refreshTask, refreshFailed: false })));
  }
  await render(h(Harness), entry);
}

const text = () => document.body.textContent;
const button = (label, scope = document) => [...scope.querySelectorAll("button")].find(element => element.textContent.trim() === label);
const field = (label, scope = document) => [...scope.querySelectorAll("label")]
  .find(element => element.firstChild?.textContent.trim() === label)?.control;
const dialog = () => document.querySelector("dialog[open]");
const detail = () => document.querySelector(".st-detail");
const writes = requests => requests.filter(request => request.method !== "get");
const reads = (requests, url) => requests.filter(request => request.method === "get" && request.url === url);
async function until(check) {
  let failure;
  for (let attempt = 0; attempt < 80; attempt++) {
    try { check(); return; } catch (reason) { failure = reason; }
    await act(async () => { await new Promise(resolve => setTimeout(resolve, 10)); });
  }
  throw failure;
}
async function click(element) {
  assert.ok(element, "Expected an interactive element");
  await act(async () => element.click());
}
async function fill(element, value) {
  assert.ok(element, "Expected a labelled field");
  await act(async () => {
    Object.getOwnPropertyDescriptor(Object.getPrototypeOf(element), "value").set.call(element, value);
    element.dispatchEvent(new dom.window.Event(element.tagName === "SELECT" ? "change" : "input", { bubbles: true }));
  });
}

test("a completed task requires a reason before the owner can reopen it", async () => {
  const requests = mockApi({ mutate: () => "Task reopened." });
  await workspace({ status: "Completed" });
  await click(document.querySelector('button[aria-label="More task actions"]'));
  await click(button("Reopen task"));
  assert.equal(button("Reopen task", dialog()).disabled, true);
  await fill(field("Reopening reason", dialog()), "   ");
  assert.equal(button("Reopen task", dialog()).disabled, true);
  assert.deepEqual(writes(requests), []);
  await fill(field("Reopening reason", dialog()), " Add final verification ");
  await click(button("Reopen task", dialog()));
  assert.deepEqual(writes(requests).map(({ url, body }) => ({ url, body })), [{
    url: `/TaskRequest/${taskId}/reopen`,
    body: { version: initialParent.version, reason: "Add final verification" },
  }]);
});

test("creates and displays a subtask, preserves zero-subtask parent controls, and restores dialog focus on Escape", async () => {
  const children = [];
  const requests = mockApi({ children, mutate: ({ body }) => {
    const created = item({ ...body });
    children.push(created);
    return created;
  } });
  await workspace();
  await until(() => assert.equal(button("Complete task")?.disabled, false));
  assert.match(text(), /No subtasks yet/);
  assert.doesNotMatch(text(), /all open subtasks are resolved/);
  const opener = button("New subtask");
  opener.focus();
  await click(opener);
  assert.equal(document.getElementById(dialog().getAttribute("aria-labelledby")).textContent, "Create subtask");
  assert.ok(dialog().contains(document.activeElement));
  await act(async () => document.activeElement.dispatchEvent(new dom.window.KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
  assert.ok(!dialog(), "Escape closes the dialog");
  assert.ok(document.activeElement === opener, "Escape restores focus to the opener");
  await click(opener);
  await fill(field("Title", dialog()), "Check citations");
  await fill(field("Description", dialog()), "Verify the references");
  await fill(field("Priority", dialog()), "High");
  await fill(field("Due date", dialog()), "2099-04-07");
  await click(button("Create subtask", dialog()));
  await until(() => assert.equal(detail()?.querySelector("h3").textContent, "Check citations"));
  assert.ok(document.activeElement === detail().querySelector("h3"), "Creation focuses the selected detail heading");
  assert.match(text(), /0 of 1 completed/);
  assert.match(text(), /High priority/);
  assert.match(text(), /Unassigned/);
  assert.equal(button("Complete task").disabled, true);
  assert.match(text(), /all open subtasks are resolved/);
  assert.deepEqual(writes(requests).map(({ method, url }) => [method, url]), [["post", collection]]);
  await click(button("Close details"));
  assert.ok(document.activeElement === button("Check citations"), "Closing details restores focus to the row");
});

const assigneeOptions = () => [...dialog().querySelectorAll("[role=option]")].map(option => option.textContent);
const removeAssignee = name => dialog().querySelector(`button[aria-label="Remove ${name}"]`);
async function pickAssignee(name) {
  await fill(field("Assignees", dialog()), name);
  await click([...dialog().querySelectorAll("[role=option]")].find(option => option.textContent === name));
}

test("assignment lists eligible users and sends the child version for assignment and unassignment", async () => {
  const children = [item()];
  const requests = mockApi({ children, extra: { [`/TaskShare/task-participants/${taskId}`]: [
    { userId: 4, userName: "Editor", permission: "Edit" }, { userId: 5, userName: "Viewer", permission: "View" },
  ] }, mutate: ({ body }) => {
    children[0] = item({ version: children[0].version + 1, assigneeUserId: body.assigneeUserId ?? null,
      assigneeUserName: body.assigneeUserId ? "Editor" : null });
  } });
  await workspace({}, route + "?subtask=" + id);
  await until(() => assert.equal(button("Assign subtask")?.disabled, false));
  await click(button("Assign subtask"));
  await until(() => assert.equal(field("Assignees", dialog())?.disabled, false));
  await click(field("Assignees", dialog()));
  assert.deepEqual(assigneeOptions(), ["Owner", "Editor"]);
  await pickAssignee("Editor");
  await click(button("Save assignment", dialog()));
  await until(() => assert.equal(button("Change assignee")?.disabled, false));
  assert.match(detail().textContent, /Editor/);
  await click(button("Change assignee"));
  await until(() => assert.equal(field("Assignees", dialog())?.disabled, false));
  await click(removeAssignee("Editor"));
  assert.equal(button("Unassign subtask", dialog()).disabled, true);
  await fill(field("Reason for removal", dialog()), "Legacy assignment ended");
  await click(button("Unassign subtask", dialog()));
  assert.deepEqual(writes(requests).map(({ url, body }) => [url, body]), [
    [resource + "/assign", { version: 3, assigneeUserId: 4 }],
    [resource + "/unassign", { version: 4, removalReason: "Legacy assignment ended" }],
  ]);
});

test("an open subtask assignee list refreshes after an Edit invitation is accepted", async () => {
  const { Routes, Route } = await import("react-router-dom");
  const { default: TaskDetailPage } = await vite.ssrLoadModule("/src/pages/TaskDetailPage.tsx");
  const taskDetail = `/TaskRequest/get-task/${taskId}`;
  const roster = `/TaskShare/task-participants/${taskId}`;
  const participants = [{ userId: 5, userName: "Viewer", permission: "View" }];
  const extra = { [taskDetail]: { ...initialParent }, [roster]: participants };
  const requests = mockApi({ children: [item()], extra });
  const token = `fixtures.${Buffer.from(JSON.stringify({
    "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier": String(initialParent.ownerId),
  })).toString("base64url")}.token`;
  await render(h(AuthContext.Provider, { value: { token, user: { role: "User", email: "fixture@example.test" } } },
    h(Routes, null, h(Route, { path: "/tasks/task-detail/:taskId", element: h(TaskDetailPage) }))),
  route + "?subtask=" + id);

  await until(() => assert.equal(button("Assign subtask")?.disabled, false));
  await click(button("Assign subtask"));
  await until(() => assert.equal(field("Assignees", dialog())?.disabled, false));
  await click(field("Assignees", dialog()));
  await until(() => assert.deepEqual(assigneeOptions(), ["Owner"]));
  const initialParentReads = reads(requests, taskDetail).length;

  participants.push({ userId: 4, userName: "New editor", permission: "Edit" });
  extra[taskDetail] = { ...initialParent, version: initialParent.version + 1 };
  const taskChanged = hubs.find(hub => hub.handlers.has("TaskChanged"))?.handlers.get("TaskChanged");
  assert.ok(taskChanged);
  await act(async () => taskChanged(taskId));

  await until(() => assert.ok(reads(requests, taskDetail).length > initialParentReads));
  await until(() => assert.deepEqual(assigneeOptions(), ["Owner", "New editor"]));
  assert.equal(reads(requests, roster).length, 2);
});

test("creating with an eligible assignee uses a single request", async () => {
  const children = [];
  const requests = mockApi({ children, extra: { [`/TaskShare/task-participants/${taskId}`]: [
    { userId: 4, userName: "Editor", permission: "Edit" }, { userId: 5, userName: "Viewer", permission: "View" },
  ] }, mutate: ({ body }) => {
    const created = item({ ...body, assigneeUserName: "Editor" });
    children.push(created);
    return created;
  } });
  await workspace();
  await until(() => assert.equal(button("New subtask")?.disabled, false));
  await click(button("New subtask"));
  await until(() => assert.equal(field("Assignees", dialog())?.disabled, false));
  assert.match(dialog().textContent, /View-only collaborators and pending invitees are ineligible/);
  await click(field("Assignees", dialog()));
  assert.ok(!assigneeOptions().includes("Viewer"));
  await fill(field("Title", dialog()), "Assigned at creation");
  await fill(field("Description", dialog()), "Assigned with the first save");
  await pickAssignee("Editor");
  await click(button("Create subtask", dialog()));
  await until(() => assert.match(detail()?.textContent ?? "", /Editor/));
  assert.deepEqual(writes(requests).map(({ url, body }) => [url, body.assigneeUserId]), [[collection, 4]]);
});

test("the searchable picker supports multiple assignees, removes chips, blocks duplicates, and sends plural IDs", async () => {
  const requests = mockApi({ extra: { [`/TaskShare/task-participants/${taskId}`]: [
    { userId: 4, userName: "Editor Alpha", permission: "Edit" },
    { userId: 5, userName: "Editor Bravo", permission: "Edit" },
  ] }, mutate: ({ body }) => item(body) });
  await workspace();
  await until(() => assert.equal(button("New subtask")?.disabled, false));
  await click(button("New subtask"));
  const input = field("Assignees", dialog());
  await until(() => assert.equal(input.disabled, false));
  await pickAssignee("Editor Alpha");
  await fill(input, "alpha");
  assert.deepEqual(assigneeOptions(), []);
  assert.match(dialog().textContent, /No matching assignees/);
  await click(removeAssignee("Editor Alpha"));
  await pickAssignee("Owner");
  await fill(input, "bravo");
  assert.equal(dialog().querySelector("[role=option]").getAttribute("aria-disabled"), "true");
  await click(removeAssignee("Owner"));
  await pickAssignee("Editor Alpha");
  await pickAssignee("Editor Bravo");
  assert.match(dialog().textContent, /2 selected/);
  await fill(field("Title", dialog()), "Parallel work");
  await fill(field("Description", dialog()), "Two contributions");
  await click(button("Create subtask", dialog()));
  assert.deepEqual(writes(requests).map(({ url, body }) => [url, body.assigneeUserIds, body.assigneeUserId]),
    [[collection, [4, 5], undefined]]);
});

test("the assignment picker starts with active participants and saves version and removal justification only on confirmation", async () => {
  const participants = [
    { assignmentId: 10, userId: 4, userName: "Editor Alpha", status: "InProgress", latestSubmissionId: null },
    { assignmentId: 11, userId: 5, userName: "Editor Bravo", status: "Pending", latestSubmissionId: null },
  ];
  const requests = mockApi({ children: [item({ participants })], extra: { [`/TaskShare/task-participants/${taskId}`]:
    participants.map(person => ({ ...person, permission: "Edit" })) } });
  await workspace({}, route + "?subtask=" + id);
  await until(() => assert.equal(button("Manage assignees")?.disabled, false));
  await click(button("Manage assignees"));
  assert.ok(removeAssignee("Editor Alpha") && removeAssignee("Editor Bravo"));
  assert.equal(button("Save assignments", dialog()).disabled, true);
  await click(removeAssignee("Editor Alpha"));
  assert.equal(button("Save assignments", dialog()).disabled, true);
  await click(button("Go back", dialog()));
  assert.deepEqual(writes(requests), []);
  await click(button("Manage assignees"));
  assert.ok(removeAssignee("Editor Alpha"));
  await click(removeAssignee("Editor Alpha"));
  await fill(field("Reason for removal", dialog()), "  Work transferred  ");
  await until(() => assert.equal(button("Save assignments", dialog()).disabled, false));
  await click(button("Save assignments", dialog()));
  assert.deepEqual(writes(requests).map(({ url, body }) => [url, body]),
    [[resource + "/assignments", { version: 3, userIds: [5], removalReason: "Work transferred" }]]);
});

test("delegated submission retains its draft across selection and a 409, then sends only after an explicit retry", async () => {
  const children = [item({ assigneeUserId: 4, assigneeUserName: "Editor", capabilities: { canStart: true } }),
    item({ id: 29, title: "Other subtask", capabilities: {} })];
  let rejectSubmission = true;
  const requests = mockApi({ children, mutate: ({ url }) => {
    if (url.endsWith("/start")) { children[0] = { ...children[0], status: "InProgress", version: 4, capabilities: { canSubmit: true } }; return; }
    if (rejectSubmission) {
      rejectSubmission = false;
      children[0] = { ...children[0], version: 5 };
      throw error(409, "The subtask changed.");
    }
    children[0] = { ...children[0], version: 6, status: "InReview", capabilities: {} };
  } });
  await workspace({ isOwner: false, canManageResponsibility: false, currentUserPermission: "Edit" }, route + "?subtask=" + id, 4);
  await until(() => assert.equal(button("Start subtask")?.disabled, false));
  assert.ok(!button("Assign subtask"));
  await click(button("Start subtask"));
  await until(() => assert.ok(field("Subtask work summary")));
  await fill(field("Subtask work summary"), "Draft linked to this subtask");
  await click(button("Other subtask"));
  await until(() => assert.equal(detail()?.querySelector("h3").textContent, "Other subtask"));
  await click(button("Check citations"));
  await until(() => assert.equal(field("Subtask work summary")?.value, "Draft linked to this subtask"));
  await click(button("Submit for review"));
  await until(() => assert.equal(button("Submit for review")?.disabled, false));
  assert.match(detail().textContent, /The subtask changed.*Check the latest state/);
  assert.equal(writes(requests).length, 2);
  assert.equal(field("Subtask work summary").value, "Draft linked to this subtask");
  await click(button("Submit for review"));
  await until(() => assert.match(detail().textContent, /Waiting for review/));
  assert.doesNotMatch(detail().textContent, /Unsent subtask draft|Attach delivery file|Choose subtask delivery file|Upload delivery file/);
  assert.deepEqual(writes(requests).map(({ url, body }) => [
    url,
    body instanceof FormData ? { version: body.get("version"), content: body.get("content") } : body,
  ]), [
    [resource + "/start", { version: 3 }],
    [resource + "/submissions/delivery", { version: "4", content: "Draft linked to this subtask" }],
    [resource + "/submissions/delivery", { version: "5", content: "Draft linked to this subtask" }],
  ]);
});

test("review actions name revisions and use the child's current submission even when the parent has another revision", async () => {
  const previous = { id: 121, revisionNumber: 1, submittedByUserName: "Editor", createdAt: "2026-11-19T10:00:00Z",
    content: "First pass", review: { decision: "ChangesRequested", feedback: "Correct the citations",
      reviewerUserName: "Owner", createdAt: "2026-11-19T11:00:00Z" } };
  const current = { ...previous, id: 125, revisionNumber: 2, content: "Second pass", review: null };
  const children = [item({ status: "InReview", currentSubmissionId: current.id, capabilities: { canReview: true } })];
  const history = [current, previous];
  const requests = mockApi({ children, revisions: { [id]: history }, activity: { [id]: [
    { id: 14, createdAt: current.createdAt, actorUserName: "Editor", activityType: "SubmissionCreated", submissionId: current.id },
  ] }, mutate: ({ body }) => {
    children[0] = { ...children[0], version: children[0].version + 1, currentSubmissionId: null,
      status: body.decision === "Approved" ? "Completed" : "InProgress", capabilities: {} };
  } });
  await workspace({ workflowSubmissionId: 9001 }, route + "?subtask=" + id);
  await until(() => assert.equal(button("Approve subtask")?.disabled, false));
  assert.match(detail().textContent, /Review revision 2/);
  assert.match(detail().textContent, /Revision 1/);
  assert.match(detail().textContent, /Correct the citations/);
  assert.match(detail().textContent, /Editor submitted work · Revision 2/);
  assert.doesNotMatch(detail().textContent, /\b125\b|\b9001\b/);
  assert.equal(button("Request changes", detail()).disabled, true);
  await fill(field("Subtask review feedback"), "One citation still needs a page number");
  await click(button("Request changes", detail()));
  await until(() => assert.match(detail().textContent, /Changes requested\./));
  const next = { ...current, id: 126, revisionNumber: 3, content: "Final pass" };
  history.unshift(next);
  children[0] = { ...children[0], version: 6, currentSubmissionId: next.id, status: "InReview", capabilities: { canReview: true } };
  await act(async () => hubs[0].handlers.get("TaskChanged")(taskId));
  await until(() => assert.match(detail().textContent, /Review revision 3/));
  await click(button("Approve subtask"));
  assert.match(dialog().textContent, /parent task keeps its current status/);
  await click(button("Confirm approval", dialog()));
  await until(() => assert.match(text(), /1 of 1 completed/));
  assert.equal(button("Complete task").disabled, false);
  assert.deepEqual(writes(requests).map(({ url, body }) => [url, body]), [
    [resource + "/submissions/125/review", { version: 3, decision: "ChangesRequested", feedback: "One citation still needs a page number" }],
    [resource + "/submissions/126/review", { version: 6, decision: "Approved", feedback: null }],
  ]);
});

test("participant progress counts only their own approved submission", async () => {
  const participants = [
    { assignmentId: 10, userId: 4, userName: "Editor Alpha", status: "Completed", latestSubmissionId: 121 },
    { assignmentId: 11, userId: 5, userName: "Editor Bravo", status: "InProgress", latestSubmissionId: 122, needsRevision: true },
  ];
  const submissions = participants.map((person, index) => ({
    id: person.latestSubmissionId, assignmentId: person.assignmentId, revisionNumber: index + 1, participantRevision: 1,
    submittedByUserName: person.userName, content: "Synthetic work", createdAt: "2026-11-19T10:00:00Z",
    review: { decision: index === 0 ? "Approved" : "ChangesRequested", createdAt: "2026-11-19T11:00:00Z" },
  }));
  mockApi({ children: [item({ participants, status: "InProgress" })], revisions: { [id]: submissions } });
  await workspace({}, route + "?subtask=" + id);
  const progress = () => detail()?.querySelector('[aria-label="Participant progress"]');
  await until(() => assert.match(progress()?.textContent ?? "", /1 of 2 participants approved/));
  const rows = [...progress().querySelectorAll("li")].map(row => row.textContent);
  assert.match(rows[0], /Editor AlphaApproved/);
  assert.match(rows[1], /Editor BravoRevision required/);
});

test("a participant review opens the linked submission even when another is newer", async () => {
  const first = { id: 121, revisionNumber: 1, participantRevision: 1, submittedByUserName: "Editor",
    createdAt: "2026-11-19T10:00:00Z", content: "First participant", review: null };
  const second = { ...first, id: 125, revisionNumber: 2, submittedByUserName: "Contributor", content: "Second participant" };
  const participants = [
    { assignmentId: 10, userId: 2, userName: "Editor", status: "InReview", latestSubmissionId: first.id },
    { assignmentId: 11, userId: 3, userName: "Contributor", status: "InReview", latestSubmissionId: second.id },
  ];
  const children = [item({ status: "InReview", currentSubmissionId: null, participants, capabilities: { canReview: true } })];
  const requests = mockApi({ children, revisions: { [id]: [second, first] } });
  await workspace({}, route + "?subtask=" + id + "&submission=" + first.id);
  await until(() => assert.equal(button("Approve subtask")?.disabled, false));
  assert.equal(field("Submission to review").value, String(first.id));
  await click(button("Approve subtask"));
  assert.match(dialog().textContent, /selected participant/);
  await click(button("Confirm approval", dialog()));
  await until(() => assert.equal(writes(requests)[0]?.url, resource + "/submissions/121/review"));
});

test("403 refreshes capabilities, removes unauthorized controls and explains the denial", async () => {
  const children = [item({ capabilities: { canStart: true } })];
  const requests = mockApi({ children, mutate: () => {
    children[0] = { ...children[0], capabilities: {} };
    throw error(403, "Forbidden");
  } });
  await workspace({}, route + "?subtask=" + id);
  await until(() => assert.equal(button("Start subtask")?.disabled, false));
  await click(button("Start subtask"));
  await until(() => assert.ok(!button("Start subtask")));
  assert.match(detail().textContent, /current permissions do not allow/);
  assert.equal(writes(requests).length, 1);
  assert.ok(reads(requests, resource).length >= 2);
});

test("the existing SignalR handler coalesces task refreshes and discards private data on revocation", async () => {
  const children = [item()];
  const requests = mockApi({ children });
  await workspace({}, route + "?subtask=" + id);
  await until(() => assert.equal(button("Start subtask")?.disabled, false));
  await act(async () => { await new Promise(resolve => setTimeout(resolve, 100)); });
  const original = reads(requests, collection).length;
  const selectedReads = reads(requests, resource).length;
  assert.equal(hubs.length, 1);
  children[0] = item({ version: 8, title: "Updated from another client" });
  await act(async () => {
    const changed = hubs[0].handlers.get("TaskChanged");
    changed(taskId + 1);
    changed(taskId);
    changed(taskId);
  });
  await until(() => assert.equal(detail()?.querySelector("h3").textContent, "Updated from another client"));
  assert.equal(reads(requests, collection).length, original + 1);
  assert.equal(reads(requests, resource).length, selectedReads + 1);
  assert.equal(hubs.length, 1);
  await act(async () => hubs[0].handlers.get("TaskAccessRevoked")(taskId));
  assert.match(text(), /Access removed/);
  assert.doesNotMatch(text(), /Updated from another client|Verify the references/);
});

test("an in-review parent blocks approval while leaving parent changes requested available and subtasks read-only", async () => {
  mockApi({ children: [item()], extra: { [`/TaskRequest/${taskId}/submissions`]: [
    { id: 46, revisionNumber: 1, content: "Parent delivery", createdAt: "2026-11-19T09:00:00Z", submittedByUserId: 4,
      submittedByUserName: "Editor", review: null },
  ] } });
  await workspace({ status: "InReview", canReview: true, workflowSubmissionId: 46, assigneeUserId: 4,
    assigneeUserName: "Editor" }, route + "?subtask=" + id);
  await until(() => assert.equal(button("Request changes")?.disabled, false));
  assert.equal(button("Approve & complete")?.disabled, true);
  assert.ok(!button("New subtask"));
  assert.ok(!button("Start subtask"));
  assert.match(text(), /read-only while the parent is in review/);
});

test("the default dashboard uses one paged work feed for subtasks, filters, and refresh", async () => {
  const requests = mockApi({ extra: {
    "/work-dashboard/summary": { assignedToMeCount: 1, awaitingMyReviewCount: 0, overdueCount: 0,
      pendingTaskInvitationsCount: 0, pendingWorkspaceInvitationsCount: 0 },
    "/work-dashboard/tasks": { page: 1, pageSize: 20, totalCount: 1, totalPages: 1, items: [{
      taskId, subTaskId: id, parentTitle: "Parent task", title: "Assigned child", priority: "High",
      status: "Pending", dueDate: null, nextAction: "Start", isAssigned: true, ownerUserName: "Owner",
    }] } } });
  await render(h(DashboardPage), "/dashboard");
  await until(() => assert.equal(document.querySelector(".dashboard-work-item h3 a")?.getAttribute("href"), route + "?subtask=" + id));
  assert.equal(document.querySelectorAll(".dashboard-work-item").length, 1);
  assert.match(text(), /Assigned child.*Subtask of Parent task/);
  await click(button("Assigned"));
  await until(() => assert.equal(reads(requests, "/work-dashboard/tasks").at(-1)?.params.scope, "assigned"));
  await fill(field("Priority"), "High");
  await until(() => assert.equal(reads(requests, "/work-dashboard/tasks").at(-1)?.params.priority, "High"));
  const prior = reads(requests, "/work-dashboard/tasks").length;
  await click(document.querySelector('[aria-label="Refresh work"]'));
  await until(() => assert.equal(reads(requests, "/work-dashboard/tasks").length, prior + 1));
  assert.equal(reads(requests, "/TaskRequest/assigned-subtasks").length, 0);
});

async function openAuthenticatedRoute(entry, roles) {
  const claims = { exp: Math.floor(Date.now() / 1000) + 300 };
  if (roles !== undefined) claims["http://schemas.microsoft.com/ws/2008/06/identity/claims/role"] = roles;
  sessionStorage.setItem("accessToken", `header.${Buffer.from(JSON.stringify(claims)).toString("base64url")}.signature`);
  const visits = [];
  function TrackedRouter() {
    const location = useLocation();
    useLayoutEffect(() => { visits.push(`${location.pathname}${location.search}`); }, [location]);
    return visits.length < 5 ? h(AppRouter) : h("p", null, "Navigation did not settle");
  }
  await render(h(TrackedRouter), entry);
  return visits;
}

const emptyDashboard = {
  "/work-dashboard/summary": { assignedToMeCount: 0, awaitingMyReviewCount: 0, overdueCount: 0,
    pendingTaskInvitationsCount: 0, pendingWorkspaceInvitationsCount: 0 },
  "/work-dashboard/tasks": { page: 1, pageSize: 20, totalCount: 0, totalPages: 1, items: [] },
};

test("the fallback map, list, connections and board keep the selected child review in sync", async t => {
  const child = {
    taskId, subTaskId: id, assigneeUserId: 21, assigneeUserName: "Editor", parentTitle: "Parent task",
    title: "Check citations", priority: "High", status: "InReview", nextAction: "Review", latestSubmissionId: 92,
  };
  const items = [{...initialParent, taskId, subTaskId: null, nextAction: "View"}, child];
  const requests = mockApi({ extra: {
    ...emptyDashboard,
    "/work-dashboard/tasks": {...emptyDashboard["/work-dashboard/tasks"], items, totalCount: items.length},
  }});
  // Let React commit the change before running the map's focus callback.
  let nextFrame;
  dom.window.requestAnimationFrame = callback => { nextFrame = callback; return 1; };
  dom.window.HTMLElement.prototype.scrollIntoView = () => {};
  t.after(() => {
    delete dom.window.requestAnimationFrame;
    delete dom.window.HTMLElement.prototype.scrollIntoView;
  });
  await render(h(DashboardPage), "/dashboard");
  await until(() => assert.equal(document.querySelectorAll(".map-fallback ~ [data-node]").length,items.length));
  const assertSelected = expected => {
    assert.equal(document.querySelector("#map-open").getAttribute("href"), expected);
    assert.equal(document.querySelector('[data-work-item][data-selected="true"] h3 a').getAttribute("href"), expected);
    assert.equal(document.activeElement.dataset.node, document.querySelector('[data-node][aria-pressed="true"]').dataset.node);
  };
  const review = route + "?subtask=" + id + "&submission=92";
  await act(async () => document.querySelector(".map-modes button").dispatchEvent(
    new dom.window.KeyboardEvent("keydown", {key: "ArrowRight", bubbles: true})));
  nextFrame();
  assertSelected(review);
  await click(button("Connections"));
  assert.equal(document.querySelector(".map-card").getAttribute("aria-pressed"), "true");
  await click(document.querySelector(".desk-views button:last-child"));
  await click(document.querySelector(`[data-work-item="${taskId}:task"] .work-locate`));
  nextFrame();
  assertSelected(route);
  await click(document.querySelector(`[data-work-item="${taskId}:${id}:21"] .work-locate`));
  nextFrame();
  assertSelected(review);
  assert.equal(reads(requests, "/work-dashboard/tasks").length, 1);
  assert.deepEqual(writes(requests), []);
});

test("keyboard browsing previews children without opening their inspector or issuing writes", async () => {
  const requests = mockApi({children: [item(), item({id:id+1, title:"Second child"})]});
  await workspace();
  await until(() => assert.ok(document.querySelector(".st-list [data-subtask]")));
  const first = document.querySelector(".st-list [data-subtask]");
  first.focus();
  await act(async () => first.dispatchEvent(new dom.window.KeyboardEvent("keydown", {bubbles:true, key:"ArrowUp"})));
  assert.equal(document.activeElement.textContent, "Second child");
  assert.equal(detail(), null);
  assert.equal(reads(requests, collection+"/"+(id+1)).length, 0);
  await click(document.activeElement);
  await until(() => assert.match(detail().textContent, /Second child/));
  assert.deepEqual(writes(requests), []);
});

test("the dashboard accepts an authenticated User role in an array without redirecting", async () => {
  const requests = mockApi({ extra: emptyDashboard });
  const visits = await openAuthenticatedRoute("/dashboard?scope=owned", ["Admin", "User"]);

  assert.deepEqual(visits, ["/dashboard?scope=owned"]);
  await until(() => assert.equal(reads(requests, "/work-dashboard/tasks").length, 1));
  assert.equal(reads(requests, "/work-dashboard/tasks")[0].params.scope, "owned");
  assert.equal(document.querySelector("#dashboard-work-heading")?.textContent, "My work");
});

test("a signed-in account without a dashboard role gets a stable access denied page", async () => {
  const requests = mockApi({ extra: emptyDashboard });
  const visits = await openAuthenticatedRoute("/dashboard");

  assert.deepEqual(visits, ["/dashboard"]);
  assert.equal(document.querySelector("h1")?.textContent, "Access denied");
  assert.equal(reads(requests, "/work-dashboard/tasks").length, 0);
});

test("a User visiting the admin dashboard is redirected once to the authorized dashboard", async () => {
  const requests = mockApi({ extra: emptyDashboard });
  const visits = await openAuthenticatedRoute("/admin-dashboard", "User");

  assert.deepEqual(visits, ["/admin-dashboard", "/dashboard"]);
  await until(() => assert.equal(reads(requests, "/work-dashboard/tasks").length, 1));
  assert.equal(document.querySelector("#dashboard-work-heading")?.textContent, "My work");
});

test("403, 404 and 500 work feed failures stay on the dashboard and can be retried", async () => {
  let status = 403;
  client.defaults.adapter = async config => {
    if (config.url === "/work-dashboard/tasks" && status) throw error(status, `Work feed error ${status}`);
    return { data: emptyDashboard[config.url] };
  };
  const visits = await openAuthenticatedRoute("/dashboard", "User");
  for (const next of [404, 500, 0]) {
    await until(() => assert.equal(document.querySelector(".dashboard-work-state--error p")?.textContent,
      `Work feed error ${status}`));
    status = next;
    await click(button("Retry", document.querySelector(".dashboard-work-state--error")));
  }
  await until(() => assert.ok(document.querySelector(".dashboard-work-empty")));
  assert.deepEqual(visits, ["/dashboard"]);
  assert.equal(document.querySelector("#dashboard-work-heading")?.textContent, "My work");
});

test("review feedback stays isolated per revision and selection without refetching or stealing focus on tab return", async () => {
  const children = [item({ status: "InReview", currentSubmissionId: 41, capabilities: { canReview: true } }),
    item({ id: 28, title: "Another subtask", status: "InReview", currentSubmissionId: 42, capabilities: { canReview: true } })];
  const revision = id => ({ id, revisionNumber: 1, content: "Ready", submittedByUserName: "Editor",
    createdAt: "2026-11-19T10:00:00Z", review: null });
  const requests = mockApi({ children, revisions: { 27: [revision(41)], 28: [revision(42)] } });
  await workspace({}, route + "?subtask=" + id);
  await until(() => assert.equal(button("Approve subtask")?.disabled, false));
  await fill(field("Subtask review feedback"), "Keep the original source reference");
  const readCount = reads(requests, resource).length;
  const tab = name => document.getElementById("tab-" + name);
  for (const name of ["files", "discussion", "activity", "work"]) {
    tab(name).focus();
    await click(tab(name));
  }
  assert.equal(field("Subtask review feedback").value, "Keep the original source reference");
  assert.equal(reads(requests, resource).length, readCount);
  assert.ok(document.activeElement === tab("work"), "Returning to Work keeps keyboard focus on its tab");
  await click(button("Another subtask"));
  await until(() => assert.equal(detail()?.querySelector("h3").textContent, "Another subtask"));
  assert.equal(field("Subtask review feedback").value, "");
  await fill(field("Subtask review feedback"), "Other feedback");
  await click(button("Check citations"));
  await until(() => assert.equal(field("Subtask review feedback")?.value, "Keep the original source reference"));
});

test("Launch check preserves separate review targets and invalidates a changed or revoked assignment", async () => {
  const participants = [4,5].map(userId => ({ userId, userName: "Same name", assignmentId: userId + 7,
    status: "InReview", latestSubmissionId: 200 + userId, needsRevision: false }));
  const children = [item({ participants, status: "InReview", capabilities: { canReview: true } })];
  const requests = mockApi({ children });
  await workspace();
  const get = selector => document.querySelector(selector);
  await until(() => assert.ok(get(".tw-launch")));
  await click(get(".tw-launch"));
  await until(() => assert.ok(get(".lc-static")));
  assert.equal(get(".lc-duty a").getAttribute("href"), route + "?subtask=27&submission=204");
  await click(get(".lc-duty button"));
  assert.equal(get(".lc-core strong").textContent, "1");
  await click(get('.lc-duty button[aria-pressed="false"]'));
  assert.ok(get(".lc-core strong svg"));
  children[0] = item({ version: 4, participants: [{ ...participants[0], latestSubmissionId: 209 }],
    status: "InReview", capabilities: { canReview: false } });
  await act(async () => hubs[0].handlers.get("TaskChanged")(taskId));
  await until(() => assert.equal(get(".lc-core strong").textContent, "1"));
  assert.equal(get(".lc-duty a"), null);
  assert.equal(get(".lc-duty button").getAttribute("aria-pressed"), "false");
  await act(async () => hubs[0].handlers.get("TaskAccessRevoked")());
  assert.equal(dialog(), null);
  assert.doesNotMatch(text(), /Same name/);
  assert.deepEqual(writes(requests), []);
});

test("Flight recorder stays pinned across live activity, then releases a displaced anchor", async () => {
  const event = i => ({ id: i, actorUserId: 3, actorUserName: "Member", activityType: "TaskDetailsUpdated",
    createdAt: new Date(Date.UTC(2026,10,2,0,i)).toISOString() });
  const events = Array.from({length: 99}, (_,i) => event(i+1));
  const requests = mockApi({extra: { ["/TaskWorkspace/" + taskId + "/activity"]: events }});
  await workspace({},route + "?view=activity");
  const get = selector => document.querySelector(selector);
  await until(() => assert.equal(get(".fr-count")?.textContent, "99 / 99"));
  await fill(get(".fr-seek"), "0");
  await click(get(".fr-anchor"));
  await fill(get(".fr-seek"), "5");
  assert.equal(get(".fr-stats b").textContent, "5m");
  const arrive = i => act(async () => hubs[0].handlers.get("TaskActivityCreated")(event(i)));
  await arrive(100);
  assert.equal(get(".fr-count").textContent, "6 / 100");
  assert.equal(get(".fr-stats b").textContent, "5m");
  await arrive(101);
  assert.equal(get(".fr-count").textContent, "5 / 100");
  assert.equal(get(".fr-range"), null);
  assert.equal(get(".fr-anchor").getAttribute("aria-pressed"), "false");
  assert.deepEqual(writes(requests), []);
});

test("a missing or temporarily unavailable subtask list preserves parent access until revocation is confirmed", async () => {
  let status = 404;
  mockApi({ children: [item()], listError: () => status ? error(status, "Unavailable") : undefined });
  await workspace();
  await until(() => assert.match(text(), /The subtask list was not found/));
  assert.match(text(), /Parent task/);
  assert.doesNotMatch(text(), /Access removed|Check citations/);
  status = 500;
  await click(button("Retry subtasks"));
  await until(() => assert.match(text(), /Could not load subtasks/));
  assert.match(text(), /Parent task/);
  status = 0;
  await click(button("Retry subtasks"));
  await until(() => assert.match(text(), /Check citations/));
  status = 403;
  await act(async () => hubs[0].handlers.get("TaskChanged")(taskId));
  await until(() => assert.match(text(), /Access removed/));
  assert.doesNotMatch(text(), /Check citations/);
});

test("an authorized assignee selects multiple files with image previews before submitting, sees progress, and views revision files without post-submission upload forms", async () => {
  const oldRevision = { id: 200, revisionNumber: 1, content: "Initial references", deliveryFileCount: 1, submittedByUserId: 4,
    submittedByUserName: "Editor", createdAt: "2026-11-18T10:00:00Z",
    review: { decision: "ChangesRequested", feedback: "Attach updated screenshot and notes", reviewerUserName: "Owner", createdAt: "2026-11-18T12:00:00Z" } };
  const children = [item({ status: "InProgress", version: 3, currentSubmissionId: null, assigneeUserId: 4, capabilities: { canSubmit: true } })];
  const history = [oldRevision];
  const files = { [id]: { version: 3, uploadsEnabled: true, uploadSubmissionId: null, maxFiles: 4, maxFileSizeBytes: 20 * 1024 * 1024, maxTotalBytes: 40 * 1024 * 1024, files: [
    { id: 7, subTaskSubmissionId: 200, fileName: "old-revision.txt", sizeBytes: 10, canDelete: false },
  ] } };
  let finishDelivery;
  const requests = mockApi({ children, revisions: { [id]: history }, files, mutate: async ({ body, onUploadProgress }) => {
    onUploadProgress?.({ loaded: 5, total: 10 });
    await new Promise(resolve => { finishDelivery = resolve; });
    const uploadedFiles = body.getAll("files");
    assert.deepEqual(uploadedFiles.map(file => file.name), ["diagram.png", "current-revision.txt"]);
    const newRevision = { id: 201, revisionNumber: 2, content: body.get("content") ?? "", deliveryFileCount: 2,
      submittedByUserId: 4, submittedByUserName: "Editor", createdAt: "2026-11-19T10:00:00Z", review: null };
    history.unshift(newRevision);
    const savedAttachments = [
      { id: 8, subTaskSubmissionId: 201, fileName: "diagram.png", contentType: "image/png", sizeBytes: 16, canDelete: false },
      { id: 9, subTaskSubmissionId: 201, fileName: "current-revision.txt", contentType: "text/plain", sizeBytes: 10, canDelete: false },
    ];
    children[0] = { ...children[0], status: "InReview", version: 4, currentSubmissionId: 201, capabilities: {} };
    files[id] = { ...files[id], version: 4, files: [...files[id].files, ...savedAttachments] };
    return children[0];
  } });

  await workspace({ isOwner: false, canManageResponsibility: false }, route + "?subtask=" + id, 4);
  await until(() => assert.ok(field("Subtask work summary")));

  const input = detail().querySelector('input[type="file"]');
  assert.ok(input?.multiple, "Subtask submission composer supports selecting multiple files before submission");
  const styles = document.createElement("style");
  styles.textContent = ["task-collaboration", "task-workflow", "subtasks"].map(name =>
    readFileSync(new URL(`../src/styles/${name}.css`, import.meta.url), "utf8")).join("\n");
  detail().append(styles);
  const attachmentLabel = input.labels[0];
  const attachmentStyle = dom.window.getComputedStyle(attachmentLabel);
  assert.equal(attachmentLabel.textContent, "Attach files");
  assert.equal(attachmentStyle.display, "inline-flex");
  assert.equal(attachmentStyle.alignItems, "center");
  assert.equal(dom.window.getComputedStyle(field("Subtask work summary").labels[0]).display, "grid");
  Object.defineProperty(input, "files", { configurable: true, value: [
    new File(["discard"], "remove-me.txt"),
    new File(["png-bytes"], "diagram.png", { type: "image/png" }),
    new File(["Evidence"], "current-revision.txt"),
  ] });
  await act(async () => input.dispatchEvent(new dom.window.Event("change", { bubbles: true })));

  const selectedList = detail().querySelector('[aria-label="Selected attachments"]');
  assert.ok(selectedList, "Displays selected files list before submitting");
  assert.match(selectedList.textContent, /remove-me\.txt.*diagram\.png.*current-revision\.txt/);
  assert.ok(selectedList.querySelector("img.tc-selected-preview"), "Renders image preview for selected image file");

  const removeButton = detail().querySelector('[aria-label="Remove remove-me.txt"]');
  removeButton.focus();
  await click(removeButton);
  assert.doesNotMatch(selectedList.textContent, /remove-me\.txt/);
  assert.equal(document.activeElement?.getAttribute("aria-label"), "Remove diagram.png");

  await fill(field("Subtask work summary"), "Updated references with attachments");
  await click(button("Submit for review"));
  await until(() => assert.equal(detail().querySelector('.tc-upload-progress progress')?.value, 50));
  assert.match(detail().textContent, /Uploading attachments… 50%/);

  await act(async () => finishDelivery());
  const delivery = () => detail()?.querySelector('[aria-label="Latest subtask submission"]');
  await until(() => assert.match(delivery()?.textContent ?? "", /Awaiting review · Revision 2/));
  assert.match(delivery().textContent, /diagram\.png.*current-revision\.txt/);
  assert.doesNotMatch(delivery().textContent, /old-revision\.txt/);
  assert.ok(!button("Upload delivery file"), "Post-submission upload button is removed");
  assert.doesNotMatch(detail().textContent, /Choose subtask delivery file|Upload delivery file/);
  assert.ok(!delivery().querySelector('input[type="file"]'), "No file picker in post-submission InReview section");

  // Submission history displays each revision's own attached files directly alongside that revision
  const historyEntries = [...detail().querySelectorAll(".wf-history-entry")];
  assert.equal(historyEntries.length, 2);
  assert.match(historyEntries[0].textContent, /Revision 2.*diagram\.png.*current-revision\.txt/);
  assert.doesNotMatch(historyEntries[0].textContent, /old-revision\.txt/);
  assert.match(historyEntries[1].textContent, /Revision 1.*old-revision\.txt/);
  assert.doesNotMatch(historyEntries[1].textContent, /current-revision\.txt/);

  assert.equal(writes(requests).length, 1);
  assert.equal(writes(requests)[0].url, resource + "/submissions/delivery");

  history[0] = { ...history[0], review: { decision: "ChangesRequested", feedback: "Add a source",
    reviewerUserName: "Owner", createdAt: history[0].createdAt } };
  children[0] = { ...children[0], status: "InProgress", version: 5, currentSubmissionId: null };
  files[id] = { ...files[id], version: 5 };
  await act(async () => hubs[0].handlers.get("TaskChanged")(taskId));
  await until(() => assert.match(delivery().textContent, /Changes requested · Revision 2.*Add a source/));
  history[0] = { ...history[0], review: { ...history[0].review, decision: "Approved", feedback: "Verified" } };
  children[0] = { ...children[0], status: "Completed", version: 6 };
  files[id] = { ...files[id], version: 6 };
  await act(async () => hubs[0].handlers.get("TaskChanged")(taskId));
  await until(() => assert.match(delivery().textContent, /Approved revision 2.*Verified/));
});

test("subtask submission supports file-only deliveries, preserves draft on scanner error, and reuses clientRequestId on network retry", async () => {
  const children = [item({ status: "InProgress", version: 3, assigneeUserId: 4, capabilities: { canSubmit: true } })];
  const history = [];
  const files = { [id]: { version: 3, uploadsEnabled: true, uploadSubmissionId: null, maxFiles: 3, maxFileSizeBytes: 20 * 1024 * 1024, maxTotalBytes: 40 * 1024 * 1024, files: [] } };
  let attempt = 0;
  const requests = mockApi({ children, revisions: { [id]: history }, files, mutate: ({ body }) => {
    attempt++;
    if (attempt === 1) {
      throw { isAxiosError: true, response: { status: 503, data: { code: "file_scan_unavailable", message: "File scanning is unavailable. Try again later." } } };
    }
    if (attempt === 2) {
      throw { isAxiosError: true, response: { status: 500, data: {} } };
    }
    const revision = { id: 301, revisionNumber: 1, content: "", deliveryFileCount: 1,
      submittedByUserId: 4, submittedByUserName: "Editor", createdAt: "2026-11-22T10:00:00Z", review: null };
    history.unshift(revision);
    files[id] = { ...files[id], version: 4, files: [
      { id: 19, subTaskSubmissionId: 301, fileName: body.getAll("files")[0].name, contentType: "text/plain", sizeBytes: 8, canDelete: false },
    ] };
    children[0] = { ...children[0], status: "InReview", version: 4, currentSubmissionId: 301, capabilities: {} };
    return children[0];
  } });

  await workspace({ isOwner: false, canManageResponsibility: false }, route + "?subtask=" + id, 4);
  await until(() => assert.ok(field("Subtask work summary")));
  assert.equal(button("Submit for review").disabled, true, "Cannot submit when both message and files are empty");

  const input = detail().querySelector('input[type="file"]');
  Object.defineProperty(input, "files", { configurable: true, value: [new File(["fileonly"], "only-file.txt")] });
  await act(async () => input.dispatchEvent(new dom.window.Event("change", { bubbles: true })));
  assert.equal(button("Submit for review").disabled, false, "File-only submission is enabled without message text");

  // 1. Scanner 503 error surfaces message and preserves selected file without marking InReview.
  await click(button("Submit for review"));
  await until(() => assert.match(detail().textContent, /File scanning is unavailable/));
  assert.ok(detail().querySelector('[aria-label="Remove only-file.txt"]'), "Selected file is preserved after scanner error");

  // 2. Network/500 failure preserves selected file and retains clientRequestId for idempotent retry.
  await click(button("Submit for review"));
  await until(() => assert.match(detail().textContent, /Delivery could not be confirmed/));
  assert.ok(detail().querySelector('[aria-label="Remove only-file.txt"]'));

  // 3. Retrying reuses the exact same clientRequestId from attempt 2 and completes the file-only delivery.
  await click(button("Submit for review"));
  await until(() => assert.match(detail().textContent, /Awaiting review · Revision 1/));
  assert.match(detail().textContent, /only-file\.txt/);

  const deliveries = writes(requests);
  assert.equal(deliveries.length, 3);
  assert.equal(deliveries[1].body.get("clientRequestId"), deliveries[2].body.get("clientRequestId"));
  assert.equal(deliveries[2].body.get("content"), null);
});

test("request changes with a SignalR echo and duplicate TaskChanged events avoid duplicate detail fetches while rapid switching aborts stale detail loads", async () => {
  const current = { id: 125, revisionNumber: 1, submittedByUserName: "Editor", createdAt: "2026-11-19T10:00:00Z",
    content: "Ready for review", review: null };
  const children = [
    item({ status: "InReview", currentSubmissionId: current.id, capabilities: { canReview: true } }),
    item({ id: 28, title: "Sibling subtask", status: "Pending", version: 1, capabilities: { canStart: true } }),
  ];
  const history = [current];
  const requests = mockApi({ children, revisions: { [id]: history, 28: [] }, mutate: ({ body }) => {
    history[0] = { ...current, review: { decision: body.decision, feedback: body.feedback,
      reviewerUserName: "Owner", createdAt: current.createdAt } };
    children[0] = { ...children[0], version: children[0].version + 1, currentSubmissionId: null,
      status: "InProgress", capabilities: {} };
    hubs[0]?.handlers.get("TaskChanged")?.(taskId);
  } });
  await workspace({}, route + "?subtask=" + id);
  await until(() => assert.equal(button("Approve subtask")?.disabled, false));
  const initialDetailReads = reads(requests, resource).length;
  const initialFileReads = reads(requests, resource + "/submission-files").length;
  assert.equal(initialDetailReads, 1);
  assert.equal(initialFileReads, 1);

  await fill(field("Subtask review feedback"), "Cite chapter 4 explicitly");
  await click(button("Request changes", detail()));
  await until(() => assert.match(detail().textContent, /Changes requested\./));
  await act(async () => { await new Promise(resolve => setTimeout(resolve, 110)); });

  assert.equal(reads(requests, resource).length, initialDetailReads + 1, "local reload + SignalR echo fetches updated detail once");
  assert.equal(reads(requests, resource + "/submission-files").length, initialFileReads + 1, "submission-files is fetched once without abort race");
  assert.ok(reads(requests, resource + "/submission-files").every(request => !request.signal?.aborted));

  // Duplicate SignalR TaskChanged or sibling subtask update does not re-fetch the unchanged selected subtask details
  children[1] = { ...children[1], version: 2, title: "Updated sibling subtask" };
  await act(async () => {
    hubs[0].handlers.get("TaskChanged")(taskId);
    hubs[0].handlers.get("TaskChanged")(taskId);
  });
  await until(() => assert.ok(button("Updated sibling subtask")));
  assert.equal(reads(requests, resource).length, initialDetailReads + 1);
  assert.equal(reads(requests, resource + "/submission-files").length, initialFileReads + 1);

  // Rapid switching between subtasks aborts the first in-flight detail batch and renders only the latest selection
  let releaseSlowDetail;
  const slowDetailGate = new Promise(resolve => { releaseSlowDetail = resolve; });
  const baseAdapter = client.defaults.adapter;
  client.defaults.adapter = async config => {
    const response = baseAdapter(config);
    if (config.method === "get" && config.url.startsWith(`${collection}/28`)) {
      await slowDetailGate;
    }
    return response;
  };
  await click(button("Updated sibling subtask"));
  const siblingRequests = reads(requests, `${collection}/28/submission-files`);
  assert.equal(siblingRequests.length, 1);
  await click(button("Check citations"));
  assert.equal(siblingRequests[0].signal?.aborted, true, "Switching away aborts in-flight detail requests for the previous subtask");
  releaseSlowDetail();
  await until(() => assert.equal(detail()?.querySelector("h3").textContent, "Check citations"));
});

test("owner self-submission and self-review clearly distinguish self-reviewed revisions from peer reviews", async () => {
  const selfSubmission = {
    id: 210,
    revisionNumber: 1,
    submittedByUserId: 1,
    submittedByUserName: "Owner",
    createdAt: "2026-11-19T10:00:00Z",
    content: "Owner draft",
    review: null,
  };
  const children = [
    item({
      assigneeUserId: 1,
      assigneeUserName: "Owner",
      status: "InReview",
      currentSubmissionId: selfSubmission.id,
      capabilities: { canReview: true },
    }),
  ];
  const history = [selfSubmission];
  mockApi({
    children,
    revisions: { [id]: history },
    mutate: ({ body }) => {
      history[0] = {
        ...selfSubmission,
        review: {
          id: 99,
          reviewerUserId: 1,
          reviewerUserName: "Owner",
          isSelfReview: true,
          decision: body.decision,
          feedback: body.feedback,
          createdAt: "2026-11-19T11:00:00Z",
        },
      };
      children[0] = {
        ...children[0],
        version: children[0].version + 1,
        currentSubmissionId: null,
        status: "Completed",
        capabilities: { canReopen: true },
      };
    },
  });
  await workspace({}, route + "?subtask=" + id);
  await until(() => assert.match(detail().textContent, /You are reviewing your own submission\./));

  await click(button("Approve subtask"));
  await until(() => assert.match(dialog().textContent, /Self-approve this subtask submission\?/));
  await click(button("Confirm approval", dialog()));
  await until(() => assert.match(detail().textContent, /Self-approved/));
  assert.match(detail().textContent, /Self-reviewed/);
});
