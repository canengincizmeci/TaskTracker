import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { after, afterEach, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { act, createElement as h } from "react";
import { createRoot } from "react-dom/client";
import { JSDOM } from "jsdom";
import { MemoryRouter } from "react-router-dom";
import { createServer } from "vite";

const globals = new Map();
let vite, client, dom, AuthContext, LocaleProvider, AppShell, root;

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
  setGlobal("KeyboardEvent", dom.window.KeyboardEvent);
  setGlobal("PointerEvent", dom.window.MouseEvent);

  vite = await createServer({
    root: fileURLToPath(new URL("..", import.meta.url)),
    configFile: false,
    appType: "custom",
    server: { middlewareMode: true, ws: false },
  });

  ({ default: client } = await vite.ssrLoadModule("/src/api/axiosClient.ts"));
  ({ AuthContext } = await vite.ssrLoadModule("/src/context/authContextValue.ts"));
  ({ LocaleProvider } = await vite.ssrLoadModule("/src/i18n/LocaleProvider.tsx"));
  ({ default: AppShell } = await vite.ssrLoadModule("/src/components/AppShell.tsx"));
});

afterEach(async () => {
  if (root) {
    await act(async () => {
      root.unmount();
    });
    root = undefined;
  }
  dom.window.localStorage.clear();
  dom.window.document.body.innerHTML = "<div id='root'></div>";
});

after(async () => {
  await vite?.close();
  restoreGlobals();
});

test("design foundation tokens and shared component primitives are defined for light and dark themes", () => {
  const foundations = readFileSync(new URL("../src/styles/foundations.css", import.meta.url), "utf8");
  const components = readFileSync(new URL("../src/styles/components.css", import.meta.url), "utf8");

  for (const token of [
    "--color-page:",
    "--color-surface:",
    "--color-primary:",
    "--color-primary-text:",
    "--text-sm:",
    "--leading-normal:",
    "--z-drawer:",
    "--shell-sidebar-width:",
    "--shell-sidebar-collapsed-width:",
  ]) {
    assert.ok(foundations.includes(token), `Missing token in foundations.css: ${token}`);
  }

  for (const selector of [
    ".tt-btn",
    ".tt-btn--primary",
    ".tt-input",
    ".tt-dialog",
    ".tt-menu",
    ".tt-tabs",
    ".tt-status",
    ".tt-skeleton",
    ".tt-empty-state",
  ]) {
    assert.ok(components.includes(selector), `Missing primitive in components.css: ${selector}`);
  }
});

test("AppShell renders collapsible sidebar, live workspace quick-nav, and account menu with Privacy link", async () => {
  const originalGet = client.get;
  client.get = async (url) => {
    if (url === "/workspaces") {
      return { data: [{ id: 7, name: "Product Design", role: "Owner", memberCount: 3 }] };
    }
    if (url === "/notifications/unread-count") {
      return { data: 2 };
    }
    return { data: [] };
  };

  try {
    const container = dom.window.document.getElementById("root");
    root = createRoot(container);

    await act(async () => {
      root.render(
        h(
          MemoryRouter,
          { initialEntries: ["/dashboard"] },
          h(
            AuthContext.Provider,
            {
              value: {
                token: "test-token",
                user: { name: "Can", email: "can@example.com", role: "User" },
                isAuthenticated: true,
                loginToContext: () => {},
                logout: () => {},
              },
            },
            h(LocaleProvider, null, h(AppShell, null, h("div", null, "Main Content")))
          )
        )
      );
    });

    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 20));
    });

    // Workspace quick-nav rendered from API
    const wsLink = container.querySelector('a[href="/workspaces/7"]');
    assert.ok(wsLink, "Sidebar should render workspace quick-nav link");
    assert.ok(wsLink.textContent.includes("Product Design"));

    // Sidebar collapse toggle persists state
    const collapseBtn = container.querySelector(".app-shell__collapse-btn");
    assert.ok(collapseBtn, "Collapse button should be present");
    await act(async () => {
      collapseBtn.click();
    });
    assert.ok(container.querySelector(".app-shell--collapsed"), "Shell should enter collapsed state");
    assert.equal(dom.window.localStorage.getItem("tasktracker-sidebar-collapsed"), "true");

    // Account popover includes Privacy link
    const accountBtn = container.querySelector(".app-shell__account-button");
    await act(async () => {
      accountBtn.click();
    });
    const privacyLink = container.querySelector('#shell-account-navigation a[href="/settings/privacy"]');
    assert.ok(privacyLink, "Account popover should include Privacy Settings link");
  } finally {
    client.get = originalGet;
  }
});
