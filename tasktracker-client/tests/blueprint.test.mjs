import assert from "node:assert/strict";
import { after, before, test } from "node:test";
import { createServer } from "vite";
import { fileURLToPath } from "node:url";

let vite, graph, crew;
before(async()=>{
  vite=await createServer({
    root:fileURLToPath(new URL("..",import.meta.url)),configFile:false,appType:"custom",
    server:{middlewareMode:true,ws:false,watch:null},optimizeDeps:{noDiscovery:true,include:[]}
  });
  graph=await vite.ssrLoadModule("/src/features/nexus-3d/engine/blueprint.ts");
  crew=await vite.ssrLoadModule("/src/features/nexus-3d/engine/capacity.ts");
});
after(async()=>{await vite?.close();});
const step=(id,days=1,after=[])=>({id,title:"Step "+id,days,after});
const start="2028-02-28";
const fork=[step(1),step(2,4,[1]),step(3,2,[1]),step(4,1,[2,3])];

test("Blueprint computes a critical path and isolates delays absorbed by a parallel branch",()=>{
  const base=graph.schedule(fork,start);
  assert.equal(base.total,6);
  assert.equal(base.finish,"2028-03-04");
  assert.deepEqual(base.slots.map(s=>s.start),[0,1,1,5]);
  assert.deepEqual(base.slots.map(s=>s.slack),[0,0,2,0]);
  assert.equal(base.slots[0].finish,start);
  assert.equal(graph.schedule(fork,start,[],{id:3,days:2}).total,6);
  assert.equal(graph.schedule(fork,start,[],{id:3,days:3}).total,7);
  assert.equal(graph.schedule(fork,start,[],{id:1,days:1}).total,7);
  assert.equal(graph.schedule(fork,"2026-03-07").finish,"2026-03-12");
});

test("Directed links reject cycles, support removing dependencies, and preserve other edges",()=>{
  assert.equal(graph.toggleLink(fork,4,1),null);
  assert.equal(graph.toggleLink(fork,130,1),null);
  assert.equal(graph.toggleLink(fork,1,1),null);
  const serial=graph.toggleLink(fork,2,3);
  assert.equal(graph.schedule(serial,start).total,8);
  assert.deepEqual(graph.toggleLink(serial,2,3),fork);
  const shorter=graph.withoutStep(fork,2);
  assert.deepEqual(shorter.at(-1).after,[3]);
  assert.deepEqual(fork.at(-1).after,[2,3]);
});

test("Plain text outlines round-trip IDs through removal, preserve prose, and read both locales",()=>{
  const rows=[step(90,1,[6]),{...step(6,2),title:"Tasarımı gözden geçir 🙂"}];
  for(const lang of ["en","tr"]){
    const text=graph.writeSketch("Notes\n• First line",rows,lang);
    const read=graph.readSketch(text.replaceAll("\n","\r\n"));
    assert.equal(read.prefix,"Notes\r\n• First line");
    assert.deepEqual(read.steps,[step(1,1,[2]),{...rows[1],id:2}].map((s,i)=>({...s,title:rows[i].title})));
    assert.equal(graph.schedule(read.steps,start).total,3);
  }
  const bare=graph.stepsFromLines("- [ ] Draft\n  * Translate\n\n3. Ship",true,11);
  assert.deepEqual(bare.map(s=>[s.title,s.after]),[["Draft",[]],["Translate",[11]],["Ship",[12]]]);
  assert.equal(graph.validSteps(graph.stepsFromLines("A\nA",false)),false);
  assert.equal(graph.validSteps([step(1,0)]),false);
  assert.equal(graph.validSteps([step(1,91)]),false);
});

test("Malformed, cyclical or oversized outlines are never treated as safe to overwrite",()=>{
  for(const end of ["1. First · 1d ← 2","1. First · 3d\nMore text","1. First · 1d ← 1","1. First · 0d","2. First · 1d"]){
    const source="Original\n\n◇ Blueprint\n"+end;
    assert.deepEqual(graph.readSketch(source),{prefix:source,steps:[],malformed:true});
  }
  assert.equal(graph.validSteps(Array.from({length:19},(_,i)=>step(i))),false);
});

test("Only unique exact title matches remove completed work, and only active participants consume capacity",()=>{
  const items=[{id:11,title:"Step 1",status:"Completed"},{id:13,title:"Step 2",status:"InProgress",participants:[{userId:6,status:"Completed"},{userId:7,status:"InReview"}]},
    {id:14,title:"Step 3",status:"Pending",participants:[{userId:6,status:"InProgress"},{userId:7,status:"Pending"}]}];
  const base=graph.schedule(fork,start,items);
  assert.equal(base.total,5);
  assert.equal(base.slots[0].end,0);
  assert.equal(crew.overlaps(base.slots).length,0);
  const duplicate=graph.schedule(fork,start,[...items,{...items[0],id:12}]);
  assert.equal(duplicate.slots[0].actual,undefined);
  assert.equal(duplicate.slots[0].ambiguous,true);
  assert.equal(duplicate.total,6);
  const other=graph.schedule(fork,start,[{...items[0],title:"step 1"}]);
  assert.equal(other.total,6);
});

test("Staggering a shared crew removes overlaps while preserving prerequisites, dates and assignment records",()=>{
  for(let n=3;n<=18;n++){
    const steps=Array.from({length:n},(_,i)=>step(i+1,(i%3)+1,i>4&&i%3===0?[i-2]:[]));
    const items=steps.map((s,i)=>({id:i,title:s.title,status:"InProgress",dueDate:i%2?null:"2028-03-01",
      participants:[{userId:(i%3)+1,status:"Pending"},{userId:(i%4)+4,status:"InProgress"}]}));
    const prev=structuredClone({steps,items});
    const slots=graph.schedule(steps,start,items).slots;
    const leveled=crew.levelAssignments(steps,slots);
    assert.ok(graph.validSteps(leveled));
    assert.ok(steps.every((s,i)=>s.after.every(id=>leveled[i].after.includes(id))));
    assert.deepEqual(crew.overlaps(graph.schedule(leveled,start,items).slots),[]);
    assert.deepEqual({steps,items},prev);
  }
});

test("Dense parallel and chained graphs keep separate accessible targets in narrow viewports",()=>{
  for(const chain of [true,false])for(const count of [1,4,9,18]){
    const steps=Array.from({length:count},(_,i)=>step(i+1,1,i&&chain?[i]:[]));
    const {points,w,h}=graph.blueprintLayout(graph.schedule(steps,start).slots,280,280);
    assert.equal(points.length,count);
    points.forEach((p,i)=>{
      assert.ok(p.x>=39 && p.x<w-39 && p.y>=39 && p.y<h-39);
      for(const q of points.slice(i+1))assert.ok(Math.abs(p.x-q.x)>150||Math.abs(p.y-q.y)>128);
    });
  }
});
