import assert from "node:assert/strict";
import { after, afterEach, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { act, createElement } from "react";
import { JSDOM } from "jsdom";
import { createServer } from "vite";

const dom=new JSDOM('<div id="app"></div>',{url:"http://localhost"});
const {window}=dom;
const {document,localStorage}=window;
const globals=new Map();
let vite,store,useFocusPlan,usePlanLibrary,createRoot,root,library,plan,PlanLibrary,client;
const item={path:"/tasks/task-detail/7?subtask=21&submission=90",title:"Sensitive review"};
const copy={id:"a".repeat(32),name:"Review time",savedAt:100,
  blocks:[{path:item.path,minutes:25,seconds:1400}]};

before(async()=>{
  for(const [key,value] of Object.entries({window,document,localStorage,HTMLElement:window.HTMLElement,IS_REACT_ACT_ENVIRONMENT:true,
    requestAnimationFrame:fn=>setTimeout(fn,0)})){
    globals.set(key,Object.getOwnPropertyDescriptor(globalThis,key));
    Object.defineProperty(globalThis,key,{value,configurable:true});
  }
  ({createRoot}=await import("react-dom/client"));
  vite=await createServer({root:fileURLToPath(new URL("..",import.meta.url)),configFile:false,appType:"custom",
    logLevel:"silent",server:{middlewareMode:true,ws:false,watch:null},optimizeDeps:{noDiscovery:true,include:[]}});
  store=await vite.ssrLoadModule("/src/components/planLibraryStore.ts");
  ({useFocusPlan}=await vite.ssrLoadModule("/src/components/focusPlan.ts"));
  ({usePlanLibrary}=await vite.ssrLoadModule("/src/components/usePlanLibrary.ts"));
  ({default:PlanLibrary}=await vite.ssrLoadModule("/src/components/PlanLibrary.tsx"));
  ({default:client}=await vite.ssrLoadModule("/src/api/axiosClient.ts"));
  window.HTMLElement.prototype.scrollIntoView=()=>{};
});

afterEach(async()=>{
  await act(async()=>root?.unmount());
  root=undefined;
  localStorage.clear();
});
after(async()=>{
  await vite?.close();
  dom.window.close();
  for(const [key,descriptor] of globals){
    if(descriptor)Object.defineProperty(globalThis,key,descriptor);
    else delete globalThis[key];
  }
});

function Shell({userId,session,render=false}) {
  plan=useFocusPlan(session);
  library=usePlanLibrary(userId,plan);
  return render ? createElement(PlanLibrary,{plan,library,now:Date.now(),onClose:()=>{}}):null;
}
async function open(userId,session="test-token") {
  root??=createRoot(document.querySelector("#app"));
  await act(async()=>root.render(createElement(Shell,{userId,session})));
}
const change=async action=>act(async()=>plan.dispatch(action));
const flush=async()=>act(async()=>window.dispatchEvent(new window.Event("pagehide")));

test("saved plans store only a label, identifiers and paused clocks under a validated account key",()=>{
  const key=store.planKey(43);
  for(const invalid of [0,undefined,NaN,-1,Infinity,0.5,"1"])assert.equal(store.planKey(invalid),undefined);
  const blocks=store.pausedBlocks([{...item,minutes:25,seconds:1500,deadline:1401000}],1000);
  assert.deepEqual(blocks,copy.blocks);
  const extra={...copy,token:"unsafe",blocks:[{...blocks[0],title:item.title,deadline:3900000}]};
  assert(!store.writePlan(key,undefined,extra).error);
  assert.deepEqual(JSON.parse(localStorage.getItem(key)),[copy]);
  assert.deepEqual(store.readPlans(store.planKey(44)),[]);
  assert.deepEqual(store.readPlans(key),[copy]);
});

test("invalid paths, malformed clocks and duplicate references are rejected before rendering or verification",()=>{
  const key=store.planKey(43);
  const bad=[{minutes:0},{seconds:-1},{seconds:1501},{minutes:90.5},{path:"/tasks/task-detail/7?subtask=23&submission=4#jump"},
    {path:"https://other.example/"},{path:"/tasks/task-detail/1?subtask=2&submission=9&other=1"}];
  localStorage.setItem(key,JSON.stringify([
    ...bad.map(overrides=>({...copy,blocks:[{...copy.blocks[0],...overrides}]})),
    {...copy,blocks:[...copy.blocks,...copy.blocks]},{...copy,blocks:[]},{...copy,name:"\n"},{...copy,id:"bad"},copy,
  ]));
  assert.deepEqual(store.readPlans(key),[copy]);
  localStorage.setItem(key,"no-json");
  assert.equal(store.writePlan(key,undefined,copy).error,"storage");
  assert.equal(localStorage.getItem(key),"no-json");
});

test("automatic saving is opt in and stops on account change, manual stop or reload",async()=>{
  await open(31);
  await change({type:"append",items:[item]});
  assert.equal(localStorage.length,0);
  await act(async()=>assert(library.save("Fixed",false)));
  await act(async()=>assert(library.save("Live",true)));
  const key=store.planKey(31);
  await change({type:"length",index:0,minutes:35});
  await flush();
  assert.equal(store.readPlans(key).find(x=>x.name==="Live").blocks[0].minutes,35);
  assert.equal(store.readPlans(key).find(x=>x.name==="Fixed").blocks[0].minutes,25);
  assert.equal(library.tracking,"Live");
  await act(async()=>library.follow());
  await change({type:"length",index:0,minutes:45});
  await flush();
  assert.equal(store.readPlans(key).find(x=>x.name==="Live").blocks[0].minutes,35);
  await act(async()=>assert(library.save("Third",true)));
  await open(42,"other-token");
  assert.equal(library.count,0);
  assert.equal(library.tracking,undefined);
  await open(31,"new-token");
  assert.equal(library.count,3);
  assert.equal(library.tracking,undefined);
  assert.equal(plan.blocks.length,0);
  assert.doesNotMatch(localStorage.getItem(key),/Sensitive|token|title|deadline/);
});

test("concurrent additions survive and stale checkpoints cannot resurrect a deleted plan",async()=>{
  await open(14);
  await change({type:"append",items:[item]});
  await act(async()=>assert(library.save("My timer",true)));
  const key=store.planKey(14);
  const first=library.entries[0];
  assert(!store.writePlan(key,undefined,copy).error);
  await change({type:"length",index:0,minutes:36});
  await flush();
  assert.equal(library.count,2);
  assert.equal(store.writePlan(key,first,undefined).error,"conflict");
  assert(!store.writePlan(key,library.entries.find(p=>p.id===first.id),undefined).error);
  await change({type:"length",index:0,minutes:37});
  await flush();
  assert.match(library.error,/another tab/i);
  assert.equal(library.tracking,undefined);
  assert.deepEqual(store.readPlans(key),[copy]);
});

test("a failed browser write stops tracking and leaves the timer and current session intact",async()=>{
  await open(14);
  await change({type:"append",items:[item]});
  await act(async()=>assert(library.save("My timer",true)));
  const original=window.Storage.prototype.setItem;
  try{
    window.Storage.prototype.setItem=()=>{throw new Error("Quota exceeded");};
    await change({type:"length",index:0,minutes:60});
    await flush();
    assert.match(library.error,/storage/i);
    assert.equal(library.tracking,undefined);
    assert.equal(plan.blocks[0].minutes,60);
    assert.equal(store.readPlans(store.planKey(14))[0].blocks[0].minutes,25);
  }finally{window.Storage.prototype.setItem=original;}
});

test("selective restoration uses saved order and preserves the original, even if tracking had been checked",async()=>{
  const key=store.planKey(25);
  const entry={...copy,blocks:[31,32,33].map(id=>({path:"/tasks/task-detail/"+id,minutes:25,seconds:1000+id}))};
  store.writePlan(key,undefined,entry);
  let reads=0;
  client.get=async url=>{
    reads++;
    const id=Number(url.split("/").at(-1));
    return {data:{id,title:"Task "+id}};
  };
  root=createRoot(document.querySelector("#app"));
  await act(async()=>root.render(createElement(Shell,{userId:25,session:"test-token",render:true})));
  const click=selector=>act(async()=>document.querySelector(selector).click());
  assert.equal(reads,0);
  await click(".pl-review");
  assert.equal(reads,3);
  await click(".pl-follow");
  await click(".pl-picker button");
  assert.equal(document.querySelector(".pl-restore").disabled,true);
  const rows=document.querySelectorAll(".pl-select");
  const press=async key=>act(async()=>document.activeElement.dispatchEvent(
    new window.KeyboardEvent("keydown",{key,bubbles:true,cancelable:true})));
  await act(async()=>rows[0].focus());
  await press("ArrowDown");
  assert.equal(document.activeElement,rows[1]);
  await press("End");
  assert.equal(document.activeElement,rows[2]);
  await click(".pl-route li:last-child button");
  await press("Home");
  assert.equal(document.activeElement,rows[0]);
  await click(".pl-route li:first-child button");
  assert.equal(document.querySelector(".pl-follow"),null);
  assert.equal(plan.blocks.length,0);
  assert.equal(reads,3);
  await click(".pl-restore");
  assert.equal(reads,6);
  assert.deepEqual(plan.blocks.map(b=>b.seconds),[1031,1033]);
  assert.deepEqual(plan.blocks.map(b=>b.title),["Task 31","Task 33"]);
  assert.equal(library.tracking,undefined);
  assert.deepEqual(store.readPlans(key),[entry]);
});
