import assert from "node:assert/strict";
import {after,before,test} from "node:test";
import {fileURLToPath} from "node:url";
import {createServer} from "vite";

let server,sweep;
before(async()=>{
  server=await createServer({root:fileURLToPath(new URL("..",import.meta.url)),configFile:false,appType:"custom",
    server:{middlewareMode:true,ws:false,watch:null},optimizeDeps:{noDiscovery:true,include:[]}});
  sweep=await server.ssrLoadModule("/src/features/nexus-3d/engine/inbox.ts");
});
after(async()=>{await server?.close();});

const note=(id,href,extra={})=>({
  id,type:1,redirectUrl:href,templateTaskTitle:"Shared name",title:"Title",message:"Body",isRead:false,
  createdAt:new Date(Date.UTC(2026,10,13,id)).toISOString(),...extra,
});
const task="/tasks/task-detail/17";
test("only recognized destinations form threads, with explicit opt-in for parent grouping",()=>{
  const items=[note(8,task),note(7,task+"?subtask=32&submission=71"),note(6,task+"?subtask=32&submission=70"),
    note(5,task+"?subtask=31"),note(4,"/tasks/invitations/17"),note(3,"/tasks/shared-tasks"),
    note(2,"/tasks/shared-tasks"),note(1,task+"?subtask=31&subtask=32"),note(0,null)];
  const result=family=>sweep.clusters(items,{...sweep.allSignals,family},"en").map(g=>g.items.map(i=>i.id));
  assert.deepEqual(result(false),[[8],[7,6],[5],[4],[3],[2],[1],[0]]);
  assert.deepEqual(result(true),[[8,7,6,5],[4],[3],[2],[1],[0]]);
});

test("unread passes resist new arrivals, disappearances and duplicate decisions without mutating read status",()=>{
  const items=[note(4,task),note(3,task),note(2,task,{isRead:true}),note(1,null)];
  const copy=structuredClone(items);
  const seed=sweep.beginPass(sweep.clusters(items,sweep.allSignals,"en"));
  assert.deepEqual(seed.seed,[[4,3],[1]]);
  const moved=sweep.decide(seed,"pass/4",true);
  const live=[note(5,task),...items.slice(1)];
  const state=sweep.projectPass(moved,live);
  assert.equal(state.open.length,1);
  assert.deepEqual(state.deferred[0].items.map(i=>i.id),[3]);
  const checked=sweep.decide(sweep.decide(moved,"pass/4",false),"pass/4",false);
  assert.deepEqual(checked.later,[]);
  assert.equal(sweep.projectPass(checked,live).checked,1);
  assert.equal(sweep.projectPass(checked,[]).groups.length,0);
  assert.deepEqual(items,copy);
});

test("aging and volume sort threads independently while preserving update order and exact localized results",()=>{
  const items=[note(7,null,{isRead:true}),note(6,task),note(5,null,{templateTaskTitle:"İzleme",templateKey:"task_review_pending_v1",templateRevision:3}),
    note(4,task),note(3,null),note(2,task,{isRead:true})];
  const group=patch=>sweep.clusters(items,{...sweep.allSignals,...patch},"tr").map(g=>g.items.map(i=>i.id));
  assert.deepEqual(group({sort:"most",unread:true}),[[6,4],[5],[3]]);
  assert.deepEqual(group({sort:"oldest"}),[[3],[6,4,2],[5],[7]]);
  assert.deepEqual(group({query:"izleme",kind:"review"}),[[5]]);
  assert.deepEqual(group({query:"inceleme",kind:"review"}),[[5]]);
  assert.deepEqual(group({query:"izleme",kind:"access"}),[]);
});

test("a crystal's height increases with unread count and dense pages leave room for each target",()=>{
  const groups=Array.from({length:9},(_,i)=>({unread:i,items:[note(i,null)]}));
  const points=sweep.positionBeacons(groups,675);
  points.forEach(({x,y,size},i)=>{
    assert.ok(x>0&&x<1&&y>.2&&y<.7&&size>10);
    if(i)assert.ok(points[i-1].y>y&&x-points[i-1].x>44/675);
  });
});
