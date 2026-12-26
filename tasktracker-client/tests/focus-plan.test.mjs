import assert from "node:assert/strict";
import { after, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";

let vite, emptyPlan, editPlan, secondsLeft, planArcs;
before(async () => {
  vite = await createServer({
    root: fileURLToPath(new URL("..", import.meta.url)), configFile: false,
    appType: "custom", server: {middlewareMode: true, ws: false, watch: null},
  });
  ({emptyPlan,editPlan,secondsLeft} = await vite.ssrLoadModule("/src/components/focusPlan.ts"));
  ({planArcs} = await vite.ssrLoadModule("/src/components/focusArcs.ts"));
});
after(async () => vite?.close());

const item = (id, query="") => ({title:"Work "+id, path:"/tasks/task-detail/"+id+query});
const append = (...items) => ({type:"append",items});

test("restoring preserves elapsed work and resumes only on explicit request",()=>{
  const saved=[{...item(1),minutes:45,seconds:721,deadline:1000},{...item(2),minutes:5,seconds:150}];
  const paused=editPlan(emptyPlan(),{type:"restore",blocks:saved,resume:false},60000);
  assert.equal(secondsLeft(paused.blocks[0],100000),721);
  const live=editPlan(paused,{type:"restore",blocks:saved,resume:true},90000);
  assert.equal(secondsLeft(live.blocks[0],100000),711);
  assert.equal(live.blocks[1].deadline,undefined);
  const merged=editPlan(live,{type:"merge",blocks:[...saved,{...item(3),minutes:12,seconds:19}]},120000);
  assert.deepEqual(merged.blocks.map(block=>secondsLeft(block,130000)),[681,150,19]);
  assert.equal(editPlan(merged,{type:"restore",blocks:[],resume:true},135000),merged);
});

test("reordering and switching preserve each block's own clock, and advancing never autostarts", () => {
  let plan = editPlan(emptyPlan(), append(item(1),item(2)), 0);
  plan = editPlan(plan,{type:"toggle"}, 1000);
  plan = editPlan(plan,{type:"length",index:1,minutes:15}, 2000);
  assert.equal(secondsLeft(plan.blocks[0],41000),1460);
  plan = editPlan(plan,{type:"move",from:0,to:1},41000);
  assert.equal(plan.blocks[0].seconds,900);
  assert.equal(plan.blocks[0].deadline,undefined);
  assert.equal(plan.blocks[1].seconds,1460);
  plan = editPlan(plan,{type:"remove",index:0},60000);
  assert.equal(secondsLeft(plan.blocks[0],60000),1460);
  plan = editPlan(plan,{type:"toggle"},60000);
  plan = editPlan(plan,{type:"extend"},65000);
  assert.equal(secondsLeft(plan.blocks[0],70000),1750);
  assert.equal(secondsLeft(plan.blocks[0],4000000),0);
});

test("repeated reviews stay distinct and access loss clears only the affected work", () => {
  const a = item(3,"?subtask=1&submission=31"), b = item(3,"?subtask=1&submission=33");
  let plan = editPlan(emptyPlan(), append(a,b,b,item(3),item(4),item(3,"?subtask=2")),0);
  assert.equal(plan.blocks.length,5);
  plan = editPlan(plan,{type:"access",taskId:3,children:[{id:2}]},0);
  assert.deepEqual(plan.blocks.map(b=>b.path),[item(3).path,item(4).path,item(3,"?subtask=2").path]);
  plan = editPlan(plan,{type:"access",taskId:3},0);
  assert.deepEqual(plan.blocks.map(b=>b.path),[item(4).path]);
});

test("a full queue keeps existing work, reports capacity and gives each block a selectable arc", () => {
  const items = Array.from({length:13},(_,i)=>item(i));
  let plan = editPlan(emptyPlan(),append(...items),0);
  assert.equal(plan.full,true);
  assert.deepEqual(plan.blocks.map(b=>b.path),items.slice(0,12).map(b=>b.path));
  plan = editPlan(plan,{type:"length",index:0,minutes:1},0);
  const arcs = planArcs(plan.blocks);
  assert.ok(arcs.every(arc=>arc.span>=.025));
  assert.ok(Math.abs(arcs.at(-1).start+arcs.at(-1).span-1)<1e-6);
});
