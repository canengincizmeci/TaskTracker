import assert from "node:assert/strict";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import { act, createElement as h, useState } from "react";
import { JSDOM } from "jsdom";
import { createServer } from "vite";

test("Horizon keyboard range crosses weeks and queues the same submission that Enter opens without WebGL",async()=>{
  const vite=await createServer({
    root:fileURLToPath(new URL("..",import.meta.url)),configFile:false,appType:"custom",
    server:{middlewareMode:true,ws:false,watch:null},
  });
  const dom=new JSDOM('<!doctype html><div id="app"></div>',{url:"http://localhost/dashboard"});
  const {window}=dom;
  const {document}=window;
  const environment={window,document,HTMLElement:window.HTMLElement,IS_REACT_ACT_ENVIRONMENT:true,
    requestAnimationFrame:fn=>setTimeout(fn,0)};
  const globals=new Map();
  let app;
  try{
    for(const [key,value] of Object.entries(environment)){
      globals.set(key,Object.getOwnPropertyDescriptor(globalThis,key));
      Object.defineProperty(globalThis,key,{value,configurable:true});
    }
    window.HTMLElement.prototype.scrollIntoView=()=>{};
    const {createRoot}=await import("react-dom/client");
    const {MemoryRouter,useLocation}=await import("react-router-dom");
    const {FocusContext}=await vite.ssrLoadModule("/src/components/focusSession.ts");
    const {default:Horizon}=await vite.ssrLoadModule("/src/features/nexus-3d/Horizon.tsx");
    const {localCalendarDate}=await vite.ssrLoadModule("/src/utils/localCalendarDate.ts");
    const {dayIndex,dayString}=await vite.ssrLoadModule("/src/features/nexus-3d/engine/horizon.ts");
    const nextWeek=dayIndex(localCalendarDate())+7;
    const tasks=[0,1].map(i=>({
      taskId:14,subTaskId:8,latestSubmissionId:214+i,priority:"Medium",status:"InReview",
      assigneeUserId:71+i,assigneeUserName:["Can","Alex"][i],title:"Review",
      dueDate:dayString(nextWeek+i),nextAction:"Review",
    }));
    const additions=[];
    function Work(){
      const [selectedId,select]=useState();
      const location=useLocation();
      return h(FocusContext.Provider,{value:{plan:[],togglePlan:block=>additions.push(block)}},
        h(Horizon,{tasks,selectedId,select,fallback:true,paused:true}),
        h("output",null,location.pathname+location.search));
    }
    const press=async(key,shiftKey=false)=>{
      await act(async()=>document.activeElement.dispatchEvent(
        new window.KeyboardEvent("keydown",{key,shiftKey,bubbles:true,cancelable:true})));
      await new Promise(resolve=>setTimeout(resolve,5));
    };
    app=createRoot(document.querySelector("#app"));
    await act(async()=>app.render(h(MemoryRouter,null,h(Work))));
    document.querySelectorAll("[data-day]")[6].focus();
    await press("ArrowRight",true);
    assert.equal(document.activeElement.dataset.day,String(nextWeek));
    await press("ArrowRight",true);
    assert.equal(document.querySelectorAll('.hz-samples [aria-pressed="true"]').length,2);
    await press("ArrowDown");
    assert.equal(document.activeElement.dataset.node,"14:8:71");
    await press("End");
    assert.equal(document.activeElement.dataset.node,"14:8:72");
    await press(" ");
    assert.deepEqual(additions,[{path:"/tasks/task-detail/14?subtask=8&submission=215",title:"Review · Alex"}]);
    await press("Enter");
    assert.equal(document.querySelector("output").textContent,additions[0].path);
  }finally{
    await act(async()=>app?.unmount());
    await vite.close();
    window.close();
    for(const [key,descriptor] of globals){
      if(descriptor)Object.defineProperty(globalThis,key,descriptor);
      else delete globalThis[key];
    }
  }
});
