import assert from "node:assert/strict";
import { after, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";

let vite, lensResults, defaultLens, reviewTarget, localDay;
before(async () => {
  vite = await createServer({
    root: fileURLToPath(new URL("..", import.meta.url)), configFile:false, appType:"custom",
    optimizeDeps:{noDiscovery:true, include:[]}, server:{middlewareMode:true, ws:false, watch:null},
  });
  ({lensResults, defaultLens, reviewTarget, localDay} = await vite.ssrLoadModule("/src/utils/subtaskLens.ts"));
});
after(async () => {await vite?.close();});

const shared = {
  id:1, title:"Code review", status:"InReview", priority:"High", dueDate:"2026-12-13",
  capabilities:{canReview:true}, participants:[
    {userId:4, userName:"Işık", status:"Completed", latestSubmissionId:41},
    {userId:5, userName:"Maya", status:"InReview", latestSubmissionId:42},
    {userId:6, userName:"Zeynep", status:"InReview", latestSubmissionId:43},
  ],
};
const legacy = {
  id:2, title:"Proofread", status:"InProgress", priority:"Critical", dueDate:null, capabilities:{canSubmit:true},
  assigneeUserId:4, assigneeUserName:"Işık",
};
const pending = {id:3, title:"Testing", status:"Pending", priority:"Low", dueDate:"2026-12-12", capabilities:null};
const items = [shared, legacy, pending];
const lens = (params,locked=false,who=4) => lensResults(items,{...defaultLens,...params},locked,"tr","2026-12-13",who);
const ids = result => result.matches.map(row=>row.id);

test("assignee grouping respects assignment-level progress and leaves original statuses untouched", () => {
  const result = lens({person:4});
  assert.equal(result.person.open,1);
  assert.equal(result.person.total,2);
  assert.equal(result.person.counts.Completed,1);
  assert.equal(result.matches[0].status,"Completed");
  assert.equal(shared.status,"InReview");
  assert.deepEqual(ids(lens({person:0})),[3]);
  assert.deepEqual(ids(lens({person:4,stage:"open"})),[2]);
  assert.deepEqual(ids(lens({query:"IŞIK"})),[1,2]);
  assert.deepEqual(ids(lens({person:89})),[]);
});

test("my actions respect capabilities and parent locks, and pending reviews target the selected participant", () => {
  assert.deepEqual(ids(lens({actionable:true})),[1,2]);
  assert.deepEqual(ids(lens({actionable:true},true)),[]);
  assert.deepEqual(ids(lens({person:4,actionable:true},false,9)),[]);
  assert.equal(reviewTarget(shared,5,false),42);
  assert.equal(reviewTarget(shared,6,false),43);
  assert.equal(reviewTarget(shared,4,false),undefined);
  assert.equal(reviewTarget(shared,6,true),undefined);
  assert.equal(reviewTarget({...shared,capabilities:null},6,false),undefined);
});

test("deadline filtering uses local days, keeps undated work last and leaves the original order intact", () => {
  assert.equal(localDay(new Date(2026,11,13,0,1)),"2026-12-13");
  assert.deepEqual(ids(lens({stage:"due", order:"deadline"})),[3,1]);
  assert.deepEqual(ids(lens({order:"deadline"})),[3,1,2]);
  assert.deepEqual(ids(lens({order:"priority"})),[2,1,3]);
  assert.deepEqual(ids(lens({})),[1,2,3]);
});
