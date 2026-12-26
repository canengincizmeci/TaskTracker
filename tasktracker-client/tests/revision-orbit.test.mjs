import assert from "node:assert/strict";
import {after, before, test} from "node:test";
import {fileURLToPath} from "node:url";
import {createServer} from "vite";

let vite, delta;
before(async () => {
  vite = await createServer({
    root: fileURLToPath(new URL("..", import.meta.url)), configFile: false, appType: "custom",
    server: {middlewareMode: true, ws: false, watch: null},
  });
  delta = await vite.ssrLoadModule("/src/components/revisionDelta.ts");
});
after(async () => vite?.close());

test("a comparison stays within one participant and assignment, even for matching names", () => {
  const items = [[1,10], [1,11], [2,10], [1,10], [2,10], [null,10], [null,10]]
    .map(([submittedByUserId,assignmentId], i) => ({
      id:i+100, revisionNumber:i+1, submittedByUserId, assignmentId, submittedByUserName:"Chris",
    })).reverse();
  assert.deepEqual(delta.revisionChains(items).map(group=>group.map(r=>r.id)), [[102,104],[100,103]]);
  assert.equal(items[0].id, 106);
});

test("word changes reconstruct exact input including whitespace, punctuation and Unicode", () => {
  for (const [a,b] of [["",""], ["A",""], ["","B"], ["draft 👍","draft 👌"],
    ["Çalışma 1.\r\nİkinci\t", "Çalışma 2!\nİkinci\t"], ["just this","just this"],
    ["same " + "left ".repeat(1500) + "end", "same " + "right ".repeat(1500) + "end"]]) {
    const parts=delta.compareText(a,b);
    assert.equal(parts.filter(p=>p.kind!=="add").map(p=>p.text).join(""),a);
    assert.equal(parts.filter(p=>p.kind!=="remove").map(p=>p.text).join(""),b);
  }
  assert.deepEqual(delta.compareText("three days", "five days"), [
    {kind:"remove",text:"three"}, {kind:"add",text:"five"}, {kind:"same",text:" days"},
  ]);
});

test("evidence filters by exact revision, distinguishing task and subtask IDs", () => {
  const files=[{kind:"Submission",taskSubmissionId:9}, {kind:"SubTaskSubmission",subTaskSubmissionId:9},
    {kind:"Submission",taskSubmissionId:10}, {kind:"Task",taskSubmissionId:9}];
  assert.deepEqual(delta.revisionFiles(files,9,false), [files[0]]);
  assert.deepEqual(delta.revisionFiles(files,9,true), [files[1]]);
});

test("duplicate file names pair exact metadata first and never imply content equality", () => {
  const file=(sizeBytes,fileName="brief.pdf")=>({fileName,sizeBytes,contentType:"application/pdf"});
  const a=[file(2), file(3), file(3), file(1,"removed")];
  const b=[file(3), file(4), file(7,"added")];
  assert.deepEqual(delta.compareFiles(a,b), [
    {kind:"change",left:a[0],right:b[1]}, {kind:"same",left:a[1],right:b[0]},
    {kind:"remove",left:a[2],right:undefined}, {kind:"remove",left:a[3],right:undefined},
    {kind:"add",right:b[2]},
  ]);
  assert.equal(b.length,3);
});

test("dense histories keep both selected revisions in a bounded, ordered view", () => {
  for (const [count,start,end] of [[2,0,1],[6,3,4],[1000,4,950],[500,0,499]]) {
    const visible=delta.revisionWindow(count,start,end,5);
    assert.equal(visible.length,Math.min(count,5));
    assert(visible.includes(start)&&visible.includes(end));
    assert.deepEqual([...new Set(visible)].sort((a,b)=>a-b),visible);
    assert(visible[0]>=0&&visible.at(-1)<count);
  }
});

test("the inspection band merges replacements, counts Unicode, and skips seen stops", () => {
  const parts=delta.compareText("Ship 🔵 by Friday!", "Ship 🟠 by Sunday");
  assert.deepEqual(delta.editStops(parts), [{removed:1,added:1},{removed:7,added:6}]);
  assert.deepEqual(delta.editStops(delta.compareText("a","a")),[]);
  assert.equal(delta.nextUnseen(0,-1,new Set()),-1);
  assert.equal(delta.nextUnseen(6,4,new Set([0,5])),1);
  assert.equal(delta.nextUnseen(2,1,new Set([0,1])),-1);
  assert.equal(delta.nextUnseen(2,0,new Set([1])),0);
});

test("a long repeated middle stays intact when the first and last paragraphs change", () => {
  const common="Work through the draft with the entire team.\n".repeat(115);
  const a="Old\n"+common+"Brief ends soon.\nLate";
  const b="New first paragraph\n"+common+"Brief ends tomorrow.\nEarly";
  const parts=delta.compareText(a,b);
  assert.equal(delta.editStops(parts).length,3);
  assert(parts.some(p=>p.kind==="same"&&p.text.includes(common)));
  assert.equal(parts.filter(p=>p.kind!=="add").map(p=>p.text).join(""),a);
  assert.equal(parts.filter(p=>p.kind!=="remove").map(p=>p.text).join(""),b);
});

test("the request selector matches chronological change requests to the next delivery within an assignment", () => {
  const a={id:3,assignmentId:8,submittedByUserId:1,createdAt:"2026-12-01T09:00:00Z",
    review:{decision:"ChangesRequested",createdAt:"2026-12-01T10:00:00Z"}};
  const b={...a,id:4,createdAt:"2026-12-01T13:25:00Z",review:null};
  assert.deepEqual(delta.requestPairs([a,b]),[{index:0,delay:205*60000}]);
  for(const patch of [{assignmentId:6},{submittedByUserId:5},{createdAt:"invalid"},{createdAt:"2026-12-01T09:30:00Z"}]){
    assert.deepEqual(delta.requestPairs([a,{...b,...patch}]),[]);
  }
  for(const review of [null,{...a.review,decision:"Approved"},{...a.review,createdAt:"2026-11-30T10:00:00Z"}]){
    assert.deepEqual(delta.requestPairs([{...a,review},b]),[]);
  }
  assert.deepEqual(delta.requestPairs([a]),[]);
});
