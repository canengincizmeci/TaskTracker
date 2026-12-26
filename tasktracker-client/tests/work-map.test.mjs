import assert from "node:assert/strict";
import { after, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";

let vite, layoutWorkMap, zoomLayout, stages, priorities, toUniverseNodes, horizon, trace, routes;

before(async () => {
  vite = await createServer({
    root: fileURLToPath(new URL("..", import.meta.url)),
    configFile: false,
    appType: "custom",
    server: {middlewareMode: true, ws: false},
  });
  ({layoutWorkMap, zoomLayout, stages, priorities} = await vite.ssrLoadModule("/src/features/nexus-3d/engine/workMap.ts"));
  ({toUniverseNodes} = await vite.ssrLoadModule("/src/features/task-universe/types.ts"));
  horizon = await vite.ssrLoadModule("/src/features/nexus-3d/engine/horizon.ts");
  trace = await vite.ssrLoadModule("/src/features/nexus-3d/engine/tracePlan.ts");
  routes = await vite.ssrLoadModule("/src/features/nexus-3d/engine/routes.ts");
});
after(async () => { await vite?.close(); });

const task = (taskId, props = {}) => ({
  taskId, subTaskId: null, title: "Task " + taskId, priority: "High", status: "Pending",
  ownerUserName: "Owner", assigneeUserId: null, assigneeUserName: null, ...props,
});

test("the seven-day landscape spans DST and leap days and rejects invalid draft dates",()=>{
  const {dayIndex,dayString,validDraftDay}=horizon;
  assert.equal(dayString(dayIndex("2026-03-07")+6),"2026-03-13");
  assert.equal(dayString(dayIndex("2028-02-28")+1),"2028-02-29");
  for(const value of ["2027-02-29","2026-03-06","2026-13-01","9999-12-31",null]) {
    assert.equal(validDraftDay(value,"2026-03-07"),null);
  }
  assert.equal(validDraftDay("2026-12-29","2026-03-07"),"2026-12-29");
});

test("Horizon counts open work and suggests only actions outside the existing plan",()=>{
  const today=horizon.dayIndex("2026-11-01");
  const action=(i,days,extra={})=>task(i,{dueDate:days==null?null:horizon.dayString(today+days),nextAction:"Start",...extra});
  const rows=horizon.orderDeadlines([
    action(1,null),action(2,-2,{status:"Cancelled"}),action(3,-1),action(4,0),
    action(5,2,{priority:"Critical"}),action(6,6),action(7,0,{status:"Completed"}),
    action(8,-1,{nextAction:"View"}),action(9,0,{priority:"Critical"}),
  ],today);
  assert.deepEqual(rows.map(r=>r.task.taskId),[3,9,4,5,6,1,8]);
  assert.deepEqual(horizon.horizonDays(rows,today).map(d=>d.count),[2,0,1,0,0,0,1]);
  const visible=filter=>rows.filter(r=>horizon.inWindow(r,today,filter)).map(r=>r.task.taskId);
  assert.deepEqual(visible({start:today,end:today+2}),[9,4,5]);
  assert.deepEqual(visible("late"),[3,8]);
  assert.deepEqual(visible("unscheduled"),[1]);
  assert.deepEqual(horizon.nextActions(rows,[{path:"/tasks/task-detail/9"}],3).map(t=>t.title),["Task 3","Task 4","Task 5"]);
  assert.equal(horizon.nextActions(rows,[],12).length,6);
  assert.equal(horizon.nextActions(rows,[],0).length,0);
});

test("route comparisons preserve eligible distinct reviews, personal anchors and block limits",()=>{
  const row=(id,category,nextAction="Start",extra={})=>({day:id,task:task(id,{category,nextAction,...extra})});
  const rows=[row(1,"A"),row(2,"B"),row(3,"B","Review",{subTaskId:15,latestSubmissionId:21}),
    row(3,"B","Review",{subTaskId:15,latestSubmissionId:22}),row(4,"C","Revise"),
    row(5,"B","View"),row(6,"C","Start",{status:"Completed"}),row(7,"A"),row(1,"A")];
  const pool=routes.candidates(rows,[{path:"/tasks/task-detail/7"}]);
  assert.equal(pool.length,5);
  assert.notEqual(pool[2].path,pool[3].path);
  const indices=path=>path.map(s=>pool.indexOf(s));
  const choices=routes.compareRoutes(pool,3,[],[]);
  assert.deepEqual(choices.map(indices),[[0,1,2],[2,3,1],[2,3,4]]);
  for(const route of routes.compareRoutes(pool,2,[pool[1].path,pool[1].path,"missing"],[pool[2].path])){
    assert.equal(route.length,2);
    assert.equal(route[0],pool[1]);
    assert.ok(!route.includes(pool[2]));
  }
  assert.deepEqual(routes.compareRoutes(pool,0,[],[]),[[],[],[]]);
  assert.equal(routes.transfers(choices,pool[2].path).length,2);
  assert.equal(routes.transfers(choices,pool[0].path).length,0);
  assert.equal(routes.transfers(choices,pool[0].path,[{x:.5,y:.2},{x:.5,y:.6}]).length,2);
});

test("a fast stroke visits satellites in travel order and never draws across an off-page plan block",()=>{
  const nodes=toUniverseNodes([task(1),task(2),task(3)]);
  const map=layoutWorkMap(nodes,"workflow",920,280,false);
  const pins=map.satellites.map((s,i)=>({...s,x:i*45,y:20}));
  assert.deepEqual(trace.crossed(pins,{x:110,y:19},{x:4,y:19}).map(s=>s.node.taskId),[3,2,1]);
  assert.equal(trace.crossed(pins,{x:110,y:36},{x:4,y:36}).length,0);
  const route=trace.traceMap(map,[1,2,99,3].map(i=>({path:"/tasks/task-detail/"+i})));
  assert.deepEqual(route.routes.map(r=>r.related),[["1:task","2:task"]]);
  assert.equal(route.routes[0].step,0);
});

test("every satellite on a dense page has an independent 24px target within the chart", () => {
  for (const width of [286,318,360,468,620,630,720,876,1040,1160,1440]) {
    for (const total of [1,5,6,8,9,12,16,18,20]) {
      for (const status of stages) {
        const nodes = toUniverseNodes(Array.from({length:20}, (_,i) => task(i, {
          status: i < total ? status : stages[(stages.indexOf(status)+1)%5],
          priority: i < total ? "Low" : priorities[i%4],
        })));
        for (const mode of ["workflow","priority"]) {
          const map = layoutWorkMap(nodes,mode,width,width<630 ? 338 : 222,true);
          assert.equal(map.satellites.length,20);
          assert.equal(new Set(map.satellites.map(s => s.node.id)).size,20);
          map.satellites.forEach(({x,y},index) => {
            assert(x >= 12 && y >= 12 && x <= width-12 && y <= map.height-12);
            for (const other of map.satellites.slice(0,index)) {
              assert(Math.hypot(other.x-x,other.y-y) >= 24, [width,mode,status,total,index].join("/"));
            }
          });
        }
      }
    }
  }
});

test("connection routes use parent identity, including distinct submissions to the same subtask", () => {
  const rows = [task(1),task(2),...([3,4].map(assigneeUserId => task(1,{
    subTaskId:9, assigneeUserId, status:"InReview", nextAction:"Review", latestSubmissionId:10+assigneeUserId,
  })))];
  const nodes = toUniverseNodes(rows);
  const map = layoutWorkMap(nodes,"workflow",980,238,false);
  assert.deepEqual(map.routes.filter(r=>r.related).map(r=>r.related), [
    [nodes[0].id,nodes[2].id],[nodes[0].id,nodes[3].id],
  ]);
  const family = layoutWorkMap(nodes,"links",980,238,false,1);
  assert.equal(family.family.parent,nodes[0]);
  assert.equal(new Set(family.satellites.map(s=>s.node.id)).size,2);
  assert.deepEqual(family.satellites.map(s=>s.node.detailPath),[
    "/tasks/task-detail/1?subtask=9&submission=13",
    "/tasks/task-detail/1?subtask=9&submission=14",
  ]);
  const withoutParent = layoutWorkMap(nodes.slice(1),"links",360,355,false,1);
  assert.equal(withoutParent.family.parent,undefined);
  assert.equal(withoutParent.satellites.length,2);
  assert.equal(withoutParent.routes.length,2);
});

test("browsing an expanded orbit can reach all 20 items in full and compact layouts", () => {
  const nodes = toUniverseNodes(Array.from({length:20},(_,i) => task(i)));
  for (const width of [320,720,1440]) {
    const visible = [];
    for (let first=0; first<nodes.length;) {
      const map = zoomLayout(nodes,"priority","High",width,438,first);
      for (const card of map.satellites) {
        assert(card.x>=map.cardWidth/2 && card.x<=width-map.cardWidth/2 && card.y>=31 && card.y<=map.height-31);
        visible.push(card.node.id);
      }
      first += map.zoom.limit;
    }
    assert.deepEqual(visible,nodes.map(n => n.id));
  }
});
