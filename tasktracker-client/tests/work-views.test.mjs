import assert from "node:assert/strict";
import { after, afterEach, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { JSDOM } from "jsdom";
import { createServer } from "vite";

let vite, views;
const dom = new JSDOM("", {url:"http://localhost"});
const storage = dom.window.localStorage;
const original = Object.getOwnPropertyDescriptor(globalThis,"localStorage");
const account = id => ({token:"fixture."+Buffer.from(JSON.stringify({sub:String(id)})).toString("base64url")+".test"});

before(async () => {
  Object.defineProperty(globalThis, "localStorage", {configurable:true, value:storage});
  vite = await createServer({
    root: fileURLToPath(new URL("..", import.meta.url)), configFile:false, appType:"custom", logLevel:"silent",
    server:{middlewareMode:true, ws:false}, optimizeDeps:{noDiscovery:true, include:[]},
  });
  views = await vite.ssrLoadModule("/src/components/workViewStore.ts");
});
afterEach(() => storage.clear());
after(async () => {
  if (original) Object.defineProperty(globalThis,"localStorage",original);
  else delete globalThis.localStorage;
  dom.window.close();
  await vite?.close();
});

test("view preferences persist by account and never persist a search or its name", () => {
  const user = account(3);
  const pinned = {name:"My reviews",filters:{...views.defaultFilters,scope:"owned",status:"InReview",sort:"reviewAge"}};
  const search = {name:"Secret",filters:{...views.defaultFilters,search:"confidential"}};
  assert(views.saveViews(user,[search,pinned],true));
  assert.deepEqual(views.loadViews(user).views,[search,pinned]);
  assert.deepEqual(views.loadViews(account(3)).views,[pinned]);
  assert.deepEqual(views.loadViews(account(2)).views,[]);
  assert.doesNotMatch(JSON.stringify(storage), /Secret|confidential|fixture/);
  assert(views.saveViews(user,[],true));
  assert.equal(storage.length,0);
  assert.deepEqual(views.loadViews(user).views,[]);
});

test("invalid local view preferences cannot supply search terms or unexpected parameters", () => {
  const user = account(9);
  const valid = {name:"Shared", filters:{...views.defaultFilters,scope:"shared"}};
  storage.setItem(views.viewKey(user),JSON.stringify([
    null, {name:"Malformed",filters:{}},
    {name:"Unknown",filters:{...valid.filters,priority:"Unknown"}},
    {name:"Hidden search",filters:{...valid.filters,search:"hidden"}},
    {...valid,filters:{...valid.filters,userId:10,page:2}},
  ]));
  assert.deepEqual(views.loadViews(user).views,[valid]);
  const anonymous = {token:"invalid"};
  assert.equal(views.loadViews(anonymous).persistent,false);
  views.saveViews(anonymous,[valid],false);
  assert.deepEqual(views.loadViews(anonymous).views,[valid]);
  assert.deepEqual(views.loadViews({...anonymous}).views,[]);
});

test("views reset missing criteria and exclude pagination and task fields", () => {
  const query = {scope:"all", due:"all", sort:"due", page:6, pageSize:20, title:"private"};
  assert.deepEqual(views.filtersFromQuery(query),views.defaultFilters);
  assert(!views.matches(views.filtersFromQuery({...query,status:"Pending"}),views.defaultFilters));
});

