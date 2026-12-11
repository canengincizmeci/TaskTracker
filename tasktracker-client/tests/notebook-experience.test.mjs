import assert from "node:assert/strict";
import { after, afterEach, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { act, createElement as h } from "react";
import { createRoot } from "react-dom/client";
import { JSDOM } from "jsdom";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { createServer } from "vite";

const globals = new Map();
let vite, dom, AuthContext, LocaleProvider, TaskUniverseBoundary, NexusTaskUniverse, CreateTaskPage, root;

function setGlobal(name, value) {
  if (!globals.has(name)) {
    globals.set(name, Object.getOwnPropertyDescriptor(globalThis, name));
  }
  Object.defineProperty(globalThis, name, {
    value,
    configurable: true,
    writable: true,
    enumerable: true,
  });
}

function restoreGlobals() {
  for (const [name, descriptor] of globals.entries()) {
    if (descriptor) Object.defineProperty(globalThis, name, descriptor);
    else delete globalThis[name];
  }
}

before(async () => {
  dom = new JSDOM("<!doctype html><html><body><div id='root'></div></body></html>", {
    url: "http://localhost/dashboard",
  });
  setGlobal("window", dom.window);
  setGlobal("document", dom.window.document);
  setGlobal("HTMLElement", dom.window.HTMLElement);
  setGlobal("Node", dom.window.Node);
  setGlobal("Event", dom.window.Event);
  setGlobal("CustomEvent", dom.window.CustomEvent);

  vite = await createServer({
    root: fileURLToPath(new URL("..", import.meta.url)),
    configFile: false,
    appType: "custom",
    server: { middlewareMode: true, ws: false },
  });

  ({ AuthContext } = await vite.ssrLoadModule("/src/context/authContextValue.ts"));
  ({ LocaleProvider } = await vite.ssrLoadModule("/src/i18n/LocaleProvider.tsx"));
  ({ default: TaskUniverseBoundary } = await vite.ssrLoadModule("/src/features/task-universe/TaskUniverseBoundary.tsx"));
  ({ default: NexusTaskUniverse } = await vite.ssrLoadModule("/src/features/nexus-3d/NexusTaskUniverse.tsx"));
  ({ default: CreateTaskPage } = await vite.ssrLoadModule("/src/pages/CreateTaskPage.tsx"));
});

afterEach(async () => {
  if (root) {
    await act(async () => {
      root.unmount();
    });
    root = undefined;
  }
  dom.window.document.body.innerHTML = "<div id='root'></div>";
});

after(async () => {
  await vite?.close();
  restoreGlobals();
});

test("TaskUniverseBoundary falls back cleanly to accessible status clusters when WebGL is unavailable", async () => {
  const container = dom.window.document.getElementById("root");
  root = createRoot(container);

  const tasks = [
    {
      taskId: 101,
      subTaskId: null,
      parentTitle: null,
      version: 1,
      title: "Draft quarterly notebook",
      description: "Write initial structure",
      category: "Product",
      status: "InProgress",
      priority: "High",
      dueDate: null,
      ownerId: 1,
      ownerUserName: "ux_owner",
      assigneeUserId: 1,
      assigneeUserName: "ux_owner",
      isOwned: true,
      isAssigned: true,
      isShared: false,
      nextAction: "Submit",
      latestSubmissionId: null,
      reviewSubmittedAt: null,
      createdAt: "2026-12-11T10:00:00Z",
    },
    {
      taskId: 101,
      subTaskId: 12,
      parentTitle: "Draft quarterly notebook",
      version: 1,
      title: "Verify mobile tabs",
      description: "Check 375px layout",
      category: "QA",
      status: "Pending",
      priority: "Medium",
      dueDate: null,
      ownerId: 1,
      ownerUserName: "ux_owner",
      assigneeUserId: 2,
      assigneeUserName: "ux_collab",
      isOwned: true,
      isAssigned: false,
      isShared: true,
      nextAction: "View",
      latestSubmissionId: null,
      reviewSubmittedAt: null,
      createdAt: "2026-12-11T10:05:00Z",
    },
  ];

  await act(async () => {
    root.render(
      h(
        MemoryRouter,
        null,
        h(
          AuthContext.Provider,
          {
            value: {
              token: null,
              user: null,
              isAuthenticated: false,
              loginToContext: () => {},
              logout: () => {},
            },
          },
          h(LocaleProvider, null, h(TaskUniverseBoundary, { tasks }))
        )
      )
    );
  });

  const fallback = container.querySelector(".tu-fallback");
  assert.ok(fallback, "Should render accessible fallback when WebGL context is unavailable");
  assert.ok(container.querySelector('a[href="/tasks/task-detail/101"]'), "Should link to parent task notebook");
  assert.ok(container.querySelector('a[href="/tasks/task-detail/101?subtask=12"]'), "Should link to subtask notebook");
});

test("CreateTaskPage prefills task title from ?title= query parameter", async () => {
  const container = dom.window.document.getElementById("root");
  root = createRoot(container);

  await act(async () => {
    root.render(
      h(
        MemoryRouter,
        { initialEntries: ["/tasks/create-task?title=Review%20editorial%20draft"] },
        h(
          AuthContext.Provider,
          {
            value: {
              token: null,
              user: null,
              isAuthenticated: false,
              loginToContext: () => {},
              logout: () => {},
            },
          },
          h(
            LocaleProvider,
            null,
            h(
              Routes,
              null,
              h(Route, { path: "/tasks/create-task", element: h(CreateTaskPage) })
            )
          )
        )
      )
    );
  });

  const titleInput = container.querySelector('input[name="title"]');
  assert.ok(titleInput, "Title input should be rendered");
  assert.equal(titleInput.value, "Review editorial draft");
});

test("NexusTaskUniverse renders accessible fallback clusters when WebGL is unavailable", async () => {
  const container = dom.window.document.getElementById("root");
  root = createRoot(container);

  await act(async () => {
    root.render(
      h(
        MemoryRouter,
        null,
        h(
          AuthContext.Provider,
          {
            value: {
              token: null,
              user: null,
              isAuthenticated: false,
              loginToContext: () => {},
              logout: () => {},
            },
          },
          h(
            LocaleProvider,
            null,
            h(NexusTaskUniverse, {
              tasks: [
                {
                  taskId: 55,
                  subTaskId: null,
                  parentTitle: null,
                  version: 1,
                  title: "Nexus Spatial Route",
                  description: "Verify fallback",
                  category: "Engineering",
                  status: "InProgress",
                  priority: "High",
                  dueDate: null,
                  ownerId: 1,
                  ownerUserName: "ux_owner",
                  assigneeUserId: 1,
                  assigneeUserName: "ux_owner",
                  isOwned: true,
                  isAssigned: true,
                  isShared: false,
                  nextAction: "Submit",
                  latestSubmissionId: null,
                  reviewSubmittedAt: null,
                  createdAt: "2026-12-11T10:00:00Z",
                },
              ],
            })
          )
        )
      )
    );
  });

  assert.ok(container.querySelector(".tu-fallback"), "NexusTaskUniverse should render fallback when WebGL is unavailable");
  assert.ok(container.querySelector('a[href="/tasks/task-detail/55"]'), "Should link to task notebook");
});
