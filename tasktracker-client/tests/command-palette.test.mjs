import assert from "node:assert/strict";
import { after, afterEach, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { act, createElement as h } from "react";
import { JSDOM } from "jsdom";
import { createServer } from "vite";

const dom = new JSDOM("<!doctype html><html><body><div id='root'></div></body></html>", {url: "http://localhost/dashboard"});
const {window} = dom;
let vite, root, client, analytics, createRoot, MemoryRouter, useLocation, AuthContext, CommandPalette;
const environment = {window, document:window.document, HTMLElement:window.HTMLElement, IS_REACT_ACT_ENVIRONMENT:true};
const globals = new Map();

before(async () => {
  for (const [key,value] of Object.entries(environment)) {
    globals.set(key, Object.getOwnPropertyDescriptor(globalThis, key));
    Object.defineProperty(globalThis, key, {value, configurable:true});
  }
  ({createRoot} = await import("react-dom/client"));
  ({MemoryRouter, useLocation} = await import("react-router-dom"));
  vite = await createServer({
    root: fileURLToPath(new URL("..", import.meta.url)),
    configFile:false, appType:"custom", logLevel:"silent",
    server:{middlewareMode:true, ws:false},
  });
  ({default:client} = await vite.ssrLoadModule("/src/api/axiosClient.ts"));
  analytics = await vite.ssrLoadModule("/src/analytics/productAnalytics.ts");
  ({AuthContext} = await vite.ssrLoadModule("/src/context/authContextValue.ts"));
  ({default:CommandPalette} = await vite.ssrLoadModule("/src/components/CommandPalette.tsx"));
});

afterEach(async () => {
  await act(async () => root?.unmount());
  analytics.resetProductAnalyticsForTests();
});

after(async () => {
  await vite?.close();
  dom.window.close();
  for (const [key,value] of globals) {
    if (value) Object.defineProperty(globalThis, key, value);
    else delete globalThis[key];
  }
});

function Route() {
  const {pathname,search} = useLocation();
  return h("output", null, pathname+search);
}

async function render(role,plan) {
  root = createRoot(document.querySelector("#root"));
  await act(async () => root.render(
    h(MemoryRouter, null, h(AuthContext.Provider, {value:{token:"test-token", user:{role}}},
      h(CommandPalette, {open:true, onClose:() => {}, isUserRole:role==="User", isAdminRole:role==="Admin", workspaces:[],plan}),
      h(Route)
    ))
  ));
  return document.querySelector("[role=combobox]");
}

const waitForDebounce = () => act(async () => { await new Promise(resolve => setTimeout(resolve, 340)); });

async function type(input, text) {
  await act(async () => {
    Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, "value").set.call(input,text);
    input.dispatchEvent(new window.Event("input", {bubbles:true}));
  });
}

async function press(input, key) {
  await act(async () => input.dispatchEvent(new window.KeyboardEvent("keydown", {bubbles:true, key})));
}

test("palette ignores stale results and opens the selected subtask review without sending the search text to analytics", async () => {
  const input = await render("User");
  const sent = [];
  let release;
  client.get = async (url, {params}) => {
    assert.equal(url,"/work-dashboard/tasks");
    if (params.search === "previous") return new Promise(resolve => {release = resolve;});
    return {data:{totalCount:1, items:[{
      taskId:8, subTaskId:17, title:"Customers", status:"InReview", nextAction:"Review", latestSubmissionId:42,
    }]}};
  };
  client.post = async (_url, body) => sent.push(...body.events);
  analytics.setProductAnalyticsConsent(true);
  await type(input,"previous");
  await waitForDebounce();
  await type(input,"Customers");
  await waitForDebounce();
  await act(async () => release({data:{totalCount:0,items:[]}}));
  assert.match(document.querySelector("[aria-selected=true]").textContent, /Customers/);
  await press(input, "ArrowDown");
  assert.equal(input.getAttribute("aria-activedescendant"),"jump-1");
  await press(input, "ArrowUp");
  await press(input, "Enter");
  assert.equal(document.querySelector("output").textContent,"/tasks/task-detail/8?subtask=17&submission=42");
  await analytics.flushProductAnalytics();
  assert.equal(sent.filter(event => event.eventType === "search_performed").length, 1);
  assert.doesNotMatch(JSON.stringify(sent),/Customers|previous/);
});

test("administrator navigation never requests the user dashboard feed", async () => {
  let requests = 0;
  client.get = async () => {requests++;};
  const input = await render("Admin");
  await type(input, "Customer");
  await waitForDebounce();
  assert.equal(requests, 0);
  assert.equal(document.querySelector(".jump-reviews"), null);
  assert.equal(document.querySelectorAll("[role=option]").length,0);
});

test("Shift+Enter queues the right review without navigating or sending another search", async () => {
  const actions=[];
  const input=await render("User",{blocks:[],dispatch:action=>actions.push(action)});
  let reads=0;
  client.get = async (_url, {params}) => {
    reads++;
    assert.equal(params.scope,"owned");
    assert.equal(params.sort,"reviewAge");
    assert.equal(params.status,"InReview");
    return {data:{totalCount:2, items:[4,7].map(assigneeUserId=>({
      taskId:10, subTaskId:1, title:"Press check", status:"InReview", nextAction:"Review",
      latestSubmissionId:100+assigneeUserId,assigneeUserId,assigneeUserName:"Person "+assigneeUserId,
    }))}};
  };
  await type(input,"Press check");
  // While results are pending, Shift+Enter must not activate the dashboard shortcut.
  await act(async()=>input.dispatchEvent(new window.KeyboardEvent("keydown",{key:"Enter",shiftKey:true,bubbles:true})));
  assert.equal(document.querySelector("output").textContent,"/");
  await press(input, "Tab");
  const reviews = document.querySelector(".jump-reviews");
  assert.equal(document.activeElement, reviews);
  await act(async()=>reviews.click());
  assert.equal(document.activeElement, input);
  await waitForDebounce();
  await press(input,"ArrowDown");
  await act(async()=>input.dispatchEvent(new window.KeyboardEvent("keydown",{key:"Enter",shiftKey:true,bubbles:true})));
  assert.deepEqual(actions,[{type:"toggleItem",item:{path:"/tasks/task-detail/10?subtask=1&submission=107",title:"Press check · Person 7"}}]);
  assert.equal(document.querySelector("output").textContent,"/");
  assert.equal(reads,1);
});
