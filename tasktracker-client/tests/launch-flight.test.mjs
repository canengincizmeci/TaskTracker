import assert from "node:assert/strict";
import { after, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";

let vite, launch, flight, planner;
before(async()=>{
  vite = await createServer({
    root:fileURLToPath(new URL("..",import.meta.url)),configFile:false,appType:"custom",
    server:{middlewareMode:true,ws:false,watch:null},optimizeDeps:{noDiscovery:true,include:[]}
  });
  launch=await vite.ssrLoadModule("/src/features/nexus-3d/engine/launch.ts");
  planner=await vite.ssrLoadModule("/src/features/nexus-3d/engine/handoffs.ts");
  flight=await vite.ssrLoadModule("/src/features/nexus-3d/engine/flight.ts");
});
after(async()=>{await vite?.close();});

const person=(userId,status="InReview")=>({userId,userName:"Sam",status,assignmentId:userId+10,latestSubmissionId:userId+20});
const child=(id,participants=[],props={})=>({id,taskRequestId:5,title:"Child "+id,version:2,
  participants,status:"InReview",capabilities:{canReview:true},...props});

test("Launch check counts unresolved subtasks, including legacy work, once per child",()=>{
  const items=[child(1,[person(1),person(2),person(3,"Completed")]),
    child(2,[person(1)],{status:"Cancelled"}),child(3,[],{status:"Pending"}),child(4,[],{status:"Completed"}),
    child(5,[],{assigneeUserId:2,assigneeUserName:"Sam",currentSubmissionId:68})];
  const copy=structuredClone(items);
  const gates=launch.launchGates(items,false);
  assert.deepEqual(gates.map(g=>g.item.id),[1,3,5]);
  const before=launch.projectLaunch(gates,new Set());
  assert.deepEqual(before.people.map(p=>[p.id,p.clears]),[[1,0],[2,1],[0,1]]);
  const selected=launch.toggleDuties(new Set(),before.people[0].duties);
  const partial=launch.projectLaunch(gates,selected);
  assert.equal(partial.remaining,3);
  assert.equal(partial.people[1].clears,2);
  const both=launch.toggleDuties(selected,partial.people[1].duties);
  assert.equal(launch.projectLaunch(gates,both).remaining,1);
  assert.equal(launch.toggleDuties(both,partial.people[1].duties).size,1);
  assert.deepEqual(items,copy);
});

test("Launch check invalidates stale selection and preserves distinct authorized review destinations",()=>{
  const item=child(8,[person(1),person(2)]);
  const gates=launch.launchGates([item],false);
  const prev=launch.toggleDuties(new Set(),gates[0].duties);
  const chosen=launch.projectLaunch(gates,prev).picked;
  const queue=launch.launchTargets(chosen,[]);
  assert.deepEqual(queue.map(r=>r.path),[21,22].map(id=>"/tasks/task-detail/5?subtask=8&submission="+id));
  assert.deepEqual(launch.launchTargets(chosen,[queue[1]]),[queue[0]]);
  for(const [changed,locked] of [[item,true],[{...item,capabilities:null},false]]){
    const projection=launch.projectLaunch(launch.launchGates([changed],locked),prev);
    assert.deepEqual(launch.launchTargets(projection.picked,[]),[{title:"Child 8",path:"/tasks/task-detail/5?subtask=8"}]);
  }
  const next=launch.launchGates([{...item,participants:[{...person(1),assignmentId:49},{...person(2),latestSubmissionId:70}]}],false);
  assert.equal(launch.projectLaunch(next,prev).picked.length,0);
  const reloaded=launch.launchGates([{...item,version:3}],false);
  assert.equal(launch.projectLaunch(reloaded,prev).remaining,1);
});

const h=3600000;
const event=(id,activityType,submissionId,hr,actorUserId=1)=>({id,activityType,submissionId,actorUserId,
  createdAt:new Date(Date.UTC(2026,1,1)+hr*h).toISOString()});
const history=[event(1,"ChangesRequested",10,0),event(2,"SubmissionCreated",11,2,2),
  event(3,"TaskDetailsUpdated",null,6),event(4,"ChangesRequested",11,11),
  event(5,"SubmissionCreated",12,12,2),event(6,"SubmissionApproved",12,15),event(7,"SubmissionCreated",13,21,2)];
test("Review windows match submission ids, never adjacent rows or revision numbers",()=>{
  const spans=flight.reviewSpans(history);
  assert.deepEqual(spans.map(p=>[p.start.id,p.end.id,p.duration/h]),[[2,4,9],[5,6,3]]);
  assert.deepEqual(flight.reviewSpans([history[1],history[5]]),[]);
  assert.deepEqual(flight.reviewSpans([history[1],{...history[3],createdAt:"invalid"}]),[]);
  assert.deepEqual(flight.reviewSpans([history[1],{...history[3],createdAt:history[0].createdAt}]),[]);
  const simulation=flight.reviewWindow(spans,3);
  assert.equal(simulation.median,6*h);
  assert.equal(simulation.over.length,1);
  assert.equal(simulation.excess,6*h);
  assert.equal(flight.reviewWindow(spans,12).over.length,0);
  assert.equal(flight.flightTime(29*h+900000,"tr"),"1g 5sa 15dk");
});
test("A pinned interval is inclusive in both directions and expires when a live window advances",()=>{
  const span=flight.betweenEvents(history,6,2);
  assert.deepEqual(span,flight.betweenEvents(history,2,6));
  assert.equal(span.decisions,2);
  assert.equal(span.actors,2);
  assert.equal(span.changes,1);
  assert.equal(span.duration/h,13);
  assert.equal(flight.betweenEvents(history.slice(2),2,6),undefined);
  assert.equal(flight.betweenEvents(history,6,6).duration,0);
});
test("Recorder filters include activity targets and align review links with visible points",()=>{
  const list=[{...history[0],activityType:"UserAssigned",targetUserId:2},...history.slice(1)];
  assert.equal(flight.flightFilter(list,"people",2).length,1);
  assert.equal(flight.flightFilter(list,"reviews",2).length,3);
  const track=flight.flightTrack(flight.flightFilter(list,"reviews",null));
  assert.deepEqual(track.arcs.map(a=>[a.from,a.to]),[[0,1],[2,3]]);
  assert.equal(flight.flightTrack([history[2]]).points[0].x,.5);
  assert.deepEqual(flight.flightTrack([]).points,[]);
  const dense=flight.flightTrack(Array.from({length:100},(_,id)=>({...history[2],id})));
  assert.ok(dense.points.every(({x,y},i)=>x>0 && x<1 && y>.12 && y<.86 && (!i||x>dense.points[i-1].x)));
});

test("Handoff routes compare deadline order, assignment count and overlap without changing the source",()=>{
  const items=[[1,2,3],[1],[2],[3],[3,4],[3,4]].map((people,i)=>child(i+1,people.map(n=>person(n)),
    {priority:"High",dueDate:"2026-12-"+(10+i)}));
  const state=launch.projectLaunch(launch.launchGates(items,false),new Set());
  const mem=structuredClone(state);
  const {routes}=planner.handoffRoutes(state.active,3,new Set());
  assert.deepEqual(routes.due.items.map(g=>g.item.id),[1,2,3]);
  assert.equal(routes.short.steps,3);
  assert.equal(routes.team.people.size,2);
  assert.deepEqual(routes.team.items.map(g=>g.item.id),[4,5,6]);
  assert.deepEqual(mem,state);
  assert.equal(planner.handoffRoutes(state.active,3,new Set([3])).count,2);
  assert.equal(planner.handoffRoutes(state.active,3,new Set([1,2,3])).count,0);
  const oneDone=launch.projectLaunch(state.active,new Set([state.active[0].duties[0].key]));
  const remaining=planner.handoffRoutes(oneDone.active,1,new Set([1]));
  assert.equal(remaining.routes.due.items[0].item.id,1);
  assert.equal(remaining.routes.due.steps,2);
});
test("Large roster suggestions remain distinct, deterministic, and respect availability",()=>{
  const items=Array.from({length:120},(_,i)=>child(i+1,[person(i%8+1),person(20)],{priority:"High"}));
  const open=launch.projectLaunch(launch.launchGates(items,false),new Set()).active;
  for(const requested of [1,32,73,110,200]){
    const plan=planner.handoffRoutes(open,requested,new Set([1]));
    assert.equal(plan.eligible,105);
    assert.deepEqual(plan,planner.handoffRoutes(open,requested,new Set([1])));
    for(const route of Object.values(plan.routes)){
      assert.equal(new Set(route.items).size,Math.min(requested,105));
      assert.ok(!route.people.has(1));
      assert.equal(route.steps,plan.count*2);
    }
  }
});

test("Clock scale exposes gaps, keeps coincident timestamps keyboard reachable, and handles bad dates",()=>{
  const list=[history[0],{...history[1],createdAt:history[0].createdAt},history[2],history[6]];
  const plot=flight.flightTrack(list);
  assert.equal(plot.longest,3);
  assert.equal(plot.gap,15*h);
  assert.equal(plot.points[1].elapsedX,plot.points[0].elapsedX);
  assert.notEqual(plot.points[1].x,plot.points[0].x);
  for(const [i,point] of plot.points.entries()){
    assert.equal(flight.nearestEvent(plot.points,point.elapsedX,point.y,4,true),i);
    assert.equal(flight.nearestEvent(plot.points,point.x,point.y,4,false),i);
  }
  const bad=flight.flightTrack([...list,{...history[4],createdAt:"-"}]);
  assert.equal(bad.scalable,false);
  assert.ok(bad.points.every(p=>p.elapsedX===p.x));
});
