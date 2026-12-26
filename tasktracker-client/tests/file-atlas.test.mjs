import {after,before,test} from "node:test";
import assert from "node:assert/strict";
import {fileURLToPath} from "node:url";
import {createServer} from "vite";

let vite,atlas;
before(async()=>{
  vite=await createServer({root:fileURLToPath(new URL("..",import.meta.url)),configFile:false,appType:"custom",
    optimizeDeps:{noDiscovery:true,include:[]},server:{middlewareMode:true,ws:false,watch:null}});
  atlas=await vite.ssrLoadModule("/src/components/fileAtlasModel.ts");
});
after(async()=>{await vite?.close();});
const file=(id,kind,props={})=>({id,kind,taskRequestId:9,fileName:"map.pdf",contentType:"application/pdf",
  uploaderUserName:"Ayla",createdAt:new Date(Date.UTC(2026,10,1,id)).toISOString(),sizeBytes:1234+id,...props});

test("Atlas includes only the current task's three attachment sources and links strictly by origin and id",()=>{
  const files=[file(1,"Task",{taskMessageId:7}),file(2,"Message",{taskMessageId:7}),file(3,"Submission",{taskSubmissionId:7}),
    file(4,"SubTaskSubmission",{subTaskSubmissionId:7}),file(5,"Message",{taskRequestId:90,taskMessageId:7}),file(6,"Message",{taskMessageId:99})];
  const msg={id:7,content:"İster misin?"},revision={id:7,revisionNumber:2};
  const {entries}=atlas.catalog(files,9,[revision],[msg]);
  assert.deepEqual(entries.map(e=>e.file.id),[1,2,3,6]);
  assert.deepEqual(entries.map(e=>e.message),[undefined,msg,undefined,undefined]);
  assert.deepEqual(entries.map(e=>e.revision),[undefined,undefined,revision,undefined]);
  assert.deepEqual(atlas.searchAtlas(entries,"ister ayla","tr",null,"name",false,null).map(e=>e.file.id),[2]);
  assert.deepEqual(atlas.searchAtlas(entries,"v2","en",null,"name",false,null).map(e=>e.file.id),[3]);
});

test("A name trace keeps extension and case, orders by actual time, and overrides the previous filters only during inspection",()=>{
  const files=[file(2,"Message"),file(3,"Submission"),file(1,"Task"),file(4,"Task",{fileName:"Map.pdf"}),file(5,"Task",{fileName:"map.webp"})];
  const {entries,groups}=atlas.catalog(files,9,[],[]);
  assert.equal(groups,1);
  const find=trail=>atlas.searchAtlas(entries,"pdf","en","Message","recent",true,trail).map(e=>e.file.id);
  assert.deepEqual(find(null),[2]);assert.deepEqual(find("map.pdf"),[1,2,3]);assert.deepEqual(find(null),[2]);
  assert.deepEqual(files.map(f=>f.id),[2,3,1,4,5]);
});

test("Every crystal is individually reachable even with many pages and a narrow screen",()=>{
  const files=Array.from({length:132},(_,i)=>file(i,atlas.lanes[i%3]));
  const {entries}=atlas.catalog(files,9,[],[]);
  for(let i=0;i<entries.length;i++){
    const {nodes,page,pages,previous,next}=atlas.fileSky(entries,i);
    assert.ok(nodes.some(n=>n.position===i));
    assert.ok(nodes.length<=35);
    if(page)assert.equal(atlas.fileSky(entries,previous).page,page-1);
    if(page+1<pages)assert.equal(atlas.fileSky(entries,next).page,page+1);
    for(const point of nodes)for(const other of nodes){
      if(point.id===other.id)continue;
      assert.ok(Math.hypot(point.x-other.x,point.y-other.y)*256>=26);
    }
  }
});

test("Siblings share a resolved message or revision, unrelated same-name files only join a separate time-ordered trail",()=>{
  const files=[file(4,"Task"),file(3,"Submission",{taskSubmissionId:8}),file(2,"Submission",{taskSubmissionId:8,fileName:"notes.txt"}),
    file(1,"Message",{taskMessageId:8}),file(5,"Submission",{taskSubmissionId:99})];
  const {entries}=atlas.catalog(files,9,[{id:8,revisionNumber:7}],[{id:8}]);
  assert.deepEqual(atlas.companions(entries,entries[1]).map(e=>e.file.id),[2]);
  assert.deepEqual(atlas.companions(entries,entries[3]),[]);
  assert.deepEqual(atlas.companions(entries,entries[4]),[]);
  const {nodes}=atlas.fileSky(entries,1);
  assert.deepEqual(atlas.fileLinks(nodes,3,2).map(link=>[link.a.id,link.b.id]),[[1,3],[3,4],[4,5],[3,2]]);
});
