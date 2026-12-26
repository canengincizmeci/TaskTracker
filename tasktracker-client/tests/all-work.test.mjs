import assert from "node:assert/strict";
import { before, after, test } from "node:test";
import { fileURLToPath } from "node:url";
import { act, createElement } from "react";
import { JSDOM } from "jsdom";
import { createServer } from "vite";

let vite, collectWork, useAllWork, auth, client;
before(async () => {
  vite = await createServer({
    root: fileURLToPath(new URL("..", import.meta.url)), configFile: false,
    appType: "custom", server: { middlewareMode: true, ws: false, watch: null },
  });
  ({ collectWork, useAllWork } = await vite.ssrLoadModule("/src/features/nexus-3d/engine/allWork.ts"));
  auth = await vite.ssrLoadModule("/src/utils/authStorage.ts");
  ({ default: client } = await vite.ssrLoadModule("/src/api/axiosClient.ts"));
});
after(async () => vite?.close());

const query = { scope:"owned", sort:"reviewAge", status:"InReview", search:"launch", due:"today", page:2, pageSize:20 };
const rows = n => Array.from({ length:n }, (_,i) => i < 2
  ? { taskId:1, subTaskId:3, assigneeUserId:i+40, latestSubmissionId:i+50, version:1 }
  : { taskId:i+1, subTaskId:null, version:1 });
function batch({page,pageSize}, data) {
  const offset = (page-1)*pageSize;
  return { page, pageSize, items:data.slice(offset,offset+pageSize), totalCount:data.length,
    totalPages:Math.min(Math.ceil(data.length/pageSize),1+Math.floor(10000/pageSize)) };
}

test("a short result reuses the displayed page and preserves every dashboard filter", async () => {
  const data = rows(28);
  const reads = [], progress = [];
  const result = await collectWork(query,batch(query,data),new AbortController().signal,
    n=>progress.push(n),async request=>{ reads.push(request); return batch(request,data); });
  assert.deepEqual(result,data);
  assert.deepEqual(reads,[{...query,page:1}]);
  assert.deepEqual(progress,[28]);
});

test("out-of-order batches keep server order, both assignee reviews, and at most two requests in flight", async () => {
  const data = rows(322);
  let active = 0, peak = 0;
  const progress = [], reads = [];
  const result = await collectWork(query,batch(query,data),new AbortController().signal,
    n=>progress.push(n),async request=>{
      reads.push(request);
      peak=Math.max(peak,++active);
      await new Promise(resolve=>setTimeout(resolve,request.page===1 ? 15 : 1));
      active--;
      return batch(request,data);
    });
  assert.deepEqual(result,data);
  assert.equal(peak,2);
  assert.deepEqual(reads,[1,2,3,4].map(page=>({...query,page,pageSize:100})));
  assert.deepEqual(progress,progress.slice().sort((a,b)=>a-b));
  assert.equal(progress.at(-1),data.length);
});

test("overlapping, incomplete, changed or inaccessible results cannot masquerade as a complete horizon", async () => {
  const data = rows(215);
  for (const change of [
    part=>{part.totalCount++;}, part=>{part.items.pop();}, part=>{part.items[0]=data[1];},
    part=>{part.items[20]={...data[20],version:2};}, part=>{part.page++;},
    part=>{part.items[0]=data[109];},
  ]) {
    await assert.rejects(collectWork(query,batch(query,data),new AbortController().signal,()=>{},async request=>{
      const part=batch(request,data);
      if(request.page===1)change(part);
      return part;
    }));
  }
  let reads = 0;
  const controller = new AbortController();
  await assert.rejects(collectWork(query,batch(query,data),controller.signal,()=>{},async request=>{
    reads++;
    controller.abort();
    return batch(request,data);
  }), {name:"AbortError"});
  assert.equal(reads,1);
  await assert.rejects(collectWork(query,batch(query,rows(10101)),new AbortController().signal,()=>{},async()=>{reads++;}));
  assert.equal(reads,1);
});

test("the hook isolates filters and sessions, gates large loads, retries and locates the original dashboard page", async () => {
  const dom=new JSDOM('<div id="root"></div>',{url:"http://localhost"});
  const {window}=dom;
  const globals={window,document:window.document,sessionStorage:window.sessionStorage,IS_REACT_ACT_ENVIRONMENT:true};
  const original=new Map();
  let root, state;
  try{
    for(const [name,value] of Object.entries(globals)){
      original.set(name,Object.getOwnPropertyDescriptor(globalThis,name));
      Object.defineProperty(globalThis,name,{value,configurable:true});
    }
    const {createRoot}=await import("react-dom/client");
    root=createRoot(window.document.querySelector("#root"));
    let refreshed=0;
    function App({enabled,query,page}){
      state=useAllWork(enabled,query,page,()=>{refreshed++;});
      return null;
    }
    const render=(enabled,query,page)=>act(async()=>root.render(createElement(App,{enabled,query,page})));
    const wait=()=>act(async()=>{await new Promise(resolve=>setTimeout(resolve,15));});
    let reads=0, pending, signal;
    const small=rows(30), large=rows(620);
    const first=batch(query,small);
    client.get=async (url,options)=>{
      reads++;
      assert.equal(url,"/work-dashboard/tasks");
      signal=options.signal;
      return new Promise(resolve=>{pending=()=>resolve({data:batch(options.params,small)});});
    };
    await render(false,query,first);
    await wait();
    assert.equal(reads,0);
    await render(true,query,first);
    await wait();
    assert.equal(state.status,"loading");
    assert.equal(state.pageFor("30:task"),2);
    const next={...query,search:"another"};
    const second=batch(next,large);
    await render(true,next,second);
    assert.equal(signal.aborted,true);
    await act(async()=>pending());
    assert.equal(state.status,"confirm");
    assert.equal(state.items,second.items);
    assert.equal(reads,1);
    client.get=async (_url,{params})=>({data:batch(params,large)});
    await act(async()=>state.retry());
    await wait();
    assert.equal(state.status,"ready");
    assert.equal(state.pageFor("1:3:40"),1);
    assert.equal(state.pageFor("1:3:41"),1);
    assert.equal(state.pageFor("620:task"),31);
    assert.equal(state.pageFor("999:task"),undefined);
    client.get=async ()=>{throw new Error("offline");};
    await render(true,query,first);
    await wait();
    assert.equal(state.status,"error");
    assert.equal(state.items,first.items);
    client.get=async (_url,{params})=>({data:batch(params,small)});
    await act(async()=>state.retry());
    await wait();
    assert.equal(state.status,"ready");
    await render(true,query,batch(query,rows(10101)));
    assert.equal(state.status,"limit");
    const changed=batch(query,rows(29));
    await render(true,query,changed);
    await wait();
    assert.equal(state.status,"error");
    await act(async()=>state.retry());
    assert.equal(refreshed,1);
    auth.clearAuthTokens();
    await render(true,query,changed);
    assert.equal(state.status,"idle");
    assert.equal(state.items.length,0);
  } finally {
    await act(async()=>root?.unmount());
    window.close();
    for(const [name,descriptor] of original){
      if(descriptor)Object.defineProperty(globalThis,name,descriptor);
      else delete globalThis[name];
    }
  }
});
