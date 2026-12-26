import assert from "node:assert/strict";
import { after, afterEach, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { act, createElement as h } from "react";
import { createRoot } from "react-dom/client";
import { JSDOM } from "jsdom";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { createServer } from "vite";

const globals = new Map();
let vite, dom, AuthContext, LocaleProvider, TaskUniverseBoundary, NexusTaskUniverse, NexusTaskForge, SubTaskConstellation, SubTaskHistory, CreateTaskPage, root;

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
  ({ default: NexusTaskForge } = await vite.ssrLoadModule("/src/features/nexus-3d/NexusTaskForge.tsx"));
  ({ default: SubTaskConstellation } = await vite.ssrLoadModule("/src/features/nexus-3d/SubTaskConstellation.tsx"));
  ({ default: SubTaskHistory } = await vite.ssrLoadModule("/src/components/SubTaskHistory.tsx"));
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

test("NexusTaskForge renders live spatial blueprint readout when WebGL is unavailable", async () => {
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
            h(NexusTaskForge, {
              draft: {
                title: "Quantum Navigation Matrix",
                description: "Build spatial routes",
                category: "Architecture",
                priority: "Critical",
                dueDate: null,
                assigneeUserId: null,
                mlConsentGranted: true,
              },
              submitting: false,
            })
          )
        )
      )
    );
  });

  const stage = container.querySelector(".nx-forge-stage--fallback");
  assert.ok(stage, "NexusTaskForge should render accessible fallback when WebGL is unavailable");
  assert.match(container.textContent, /Quantum Navigation Matrix/);
  assert.match(container.textContent, /100%/);
});

test("NexusTaskUniverse selects task matching materializedTitle", async () => {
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
              materializedTitle: "Second Materialized Node",
              tasks: [
              {
                taskId: 10,
                subTaskId: null,
                parentTitle: null,
                version: 1,
                title: "First Existing Node",
                description: "First",
                category: "Ops",
                status: "Pending",
                priority: "Low",
                dueDate: null,
                ownerId: 1,
                ownerUserName: "ux_owner",
                assigneeUserId: 1,
                assigneeUserName: "ux_owner",
                isOwned: true,
                isAssigned: true,
                isShared: false,
                nextAction: "Start",
                latestSubmissionId: null,
                reviewSubmittedAt: null,
                createdAt: "2026-12-11T09:00:00Z",
              },
              {
                taskId: 11,
                subTaskId: null,
                parentTitle: null,
                version: 1,
                title: "Second Materialized Node",
                description: "Second",
                category: "Product",
                status: "Pending",
                priority: "High",
                dueDate: null,
                ownerId: 1,
                ownerUserName: "ux_owner",
                assigneeUserId: 1,
                assigneeUserName: "ux_owner",
                isOwned: true,
                isAssigned: true,
                isShared: false,
                nextAction: "Start",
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

  const activeButton = container.querySelector('.tu-node-card__select[aria-pressed="true"]');
  assert.ok(activeButton, "A task node should be selected");
  assert.match(activeButton.textContent, /Second Materialized Node/);
});

test("SubTaskHistory renders chronological timeline with latest revision expanded", async () => {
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
            h(SubTaskHistory, {
              submissions: [
                {
                  id: 2,
                  revisionNumber: 2,
                  submittedByUserId: 2,
                  submittedByUserName: "ux_collab",
                  content: "Updated layout metrics",
                  createdAt: "2026-12-11T12:00:00Z",
                  review: {
                    id: 12,
                    decision: "Approved",
                    feedback: "Looks solid",
                    reviewerUserId: 1,
                    reviewerUserName: "ux_owner",
                    createdAt: "2026-12-11T12:30:00Z",
                  },
                },
                {
                  id: 1,
                  revisionNumber: 1,
                  submittedByUserId: 2,
                  submittedByUserName: "ux_collab",
                  content: "Initial draft",
                  createdAt: "2026-12-11T10:00:00Z",
                  review: {
                    id: 11,
                    decision: "ChangesRequested",
                    feedback: "Check 320px",
                    reviewerUserId: 1,
                    reviewerUserName: "ux_owner",
                    createdAt: "2026-12-11T10:30:00Z",
                  },
                },
              ],
              activities: [],
              files: [],
              download: async () => {},
            })
          )
        )
      )
    );
  });

  const timelineItems = container.querySelectorAll(".st-timeline__item");
  assert.equal(timelineItems.length, 2, "Should render both revisions in chronological timeline");
  const entries = container.querySelectorAll(".st-timeline__entry");
  assert.equal(entries[0].hasAttribute("open"), true, "Latest revision should be expanded by default");
  assert.equal(entries[1].hasAttribute("open"), false, "Older revision should be collapsed by default");
  assert.ok(entries[0].querySelector(".st-timeline__badge"), "Latest revision should have a badge");
  assert.match(entries[0].textContent, /Latest|En son/);
});

test("SubTaskConstellation renders accessible fallback when WebGL is unavailable", async () => {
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
            h(SubTaskConstellation, {
              items: [
                {
                  id: 1,
                  taskRequestId: 1,
                  createdByUserId: 1,
                  assigneeUserId: 2,
                  assigneeUserName: "ux_collab",
                  version: 1,
                  status: "InProgress",
                  title: "Constellation Fallback Check",
                  description: "Check fallback",
                  priority: "Medium",
                  dueDate: null,
                  createdAt: "2026-12-11T10:00:00Z",
                  currentSubmissionId: null,
                  capabilities: null,
                },
              ],
              selectedId: null,
              panelId: "panel-1",
              materializedId: null,
              transitionEvent: null,
              onSelect: () => {},
              listRef: { current: null },
              busy: false,
              fallback: h("div", { className: "fallback-marker" }, "Compact list fallback"),
            })
          )
        )
      )
    );
  });

  assert.ok(container.querySelector(".fallback-marker"), "Should render fallback when WebGL is unavailable");
});
