import assert from "node:assert/strict";
import { after, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";

let server, signals, filtered, arrangeSignals, appendQuotes, excerpt, sameMessages, extendRange, longestGap;
before(async()=>{
  server=await createServer({
    root:fileURLToPath(new URL("..",import.meta.url)),
    configFile:false,appType:"custom",server:{middlewareMode:true,ws:false,watch:null},
  });
  ({signals,filtered,arrangeSignals,appendQuotes,excerpt,sameMessages,extendRange,longestGap}=await server.ssrLoadModule("/src/components/discussionSignal.ts"));
});
after(async()=>server?.close());

const message=(id,name="Alex",content="Ready")=>({
  id,senderUserId:id%3,senderUserName:name,content,
  createdAt:new Date(1760000000000+id*60000).toISOString(),
});
const files=[
  {kind:"Message",taskMessageId:3,fileName:"review notes.pdf"},
  {kind:"Submission",taskMessageId:3,fileName:"restricted.pdf"},
  {kind:"Message",taskMessageId:8,fileName:"unrelated.txt"},
];

test("search combines locale-aware names, body, files and filters without confusing a URL with a question",()=>{
  const {steps,people}=signals([
    message(1,"Işıl","İnceleme tamam mı?"),
    message(2,"Ömer","https://example.test/?project=42"),
    message(3,"Işıl",""),
    message(4,"Işıl","Hazır"),
  ],files,"tr");
  const results=(query,mode="all",sender=null)=>filtered(steps,"tr",query,sender,mode,new Set([3,4])).map(s=>s.message.id);
  assert.deepEqual(results("ışıl inceleme"),[1]);
  assert.deepEqual(results("omer"),[2]);
  assert.deepEqual(results("","questions"),[1]);
  assert.deepEqual(results("NOTES ışıl","assets"),[3]);
  assert.deepEqual(results("restricted"),[]);
  assert.deepEqual(results("unrelated"),[]);
  assert.deepEqual(results("","collection"),[3,4]);
  assert.deepEqual(results("","collection",0),[3]);
  assert.equal(people.size,3);
  assert.equal(people.get(1).count,2);
  assert.equal(steps[0].hue,steps[3].hue);
});

test("the moving window reaches every message and keeps each sender on its own lane",()=>{
  const {steps}=signals(Array.from({length:100},(_,i)=>message(i)),[],"en");
  for(const span of [6,8,10,14]) {
    for(let index=0;index<100;index++){
      const {points,start}=arrangeSignals(steps,index,span);
      assert.equal(points[index-start].message.id,index);
      assert.equal(points.length,span);
      assert.equal(arrangeSignals(steps,start,span,start).start,start);
      assert.equal(arrangeSignals(steps,start+span-1,span,start).start,start);
      const rows=new Map();
      points.forEach(point=>{
        assert.ok(point.x>0 && point.x<1 && point.y>0 && point.y<1);
        const person=point.message.senderUserId;
        assert.equal(rows.get(person)??point.row,point.row);
        rows.set(person,point.row);
      });
    }
  }
  assert.deepEqual(arrangeSignals([],-1,14).points,[]);
});

test("quote insertion preserves the existing draft and uses only visible files and whole Unicode code points",()=>{
  const {steps}=signals([message(1,"Ömer","👍".repeat(230)), message(3,"Alex","")],files,"en");
  const original="Already typed.\n";
  const draft=appendQuotes(original,steps,"en");
  assert.ok(draft.startsWith(original));
  assert.ok(draft.indexOf("Ömer")<draft.indexOf("Alex"));
  assert.match(draft,/review notes\.pdf/);
  assert.doesNotMatch(draft,/restricted|unrelated/);
  assert.ok(excerpt(steps[0],"en").endsWith("👍".repeat(220)+"…"));
  assert.equal(appendQuotes(original,[],"en"),original);
});

test("Shift selection reverses across pages and keeps separately collected messages",()=>{
  const {steps}=signals(Array.from({length:100},(_,i)=>message(i)),[],"en");
  const base=new Set([3,55,80]);
  let range=extendRange(steps,base,50,99);
  assert.equal(range.picked.size,51);
  range=extendRange(steps,range.picked,99,51,range);
  assert.deepEqual(range.picked,new Set([3,55,80,50,51]));
  range=extendRange(steps,range.picked,51,49,range);
  assert.deepEqual(range.picked,new Set([3,55,80,50,49]));
  assert.deepEqual(base,new Set([3,55,80]));
  const selected=new Set([0]);
  assert.deepEqual(extendRange(steps,selected,49,48,range).picked,new Set([0,49,48]));
});

test("a displaced message frame invalidates pointer and keyboard ranges",()=>{
  const {steps}=signals([1,3,5,7,9,11].map(i=>message(i)),[],"en");
  const range=extendRange(steps,new Set(),1,3);
  assert.deepEqual(range.picked,new Set([3,5,7]));
  assert.equal(sameMessages(range.frame,steps.map(s=>({...s}))),true);
  assert.equal(sameMessages(range.frame,steps.slice(1)),false);
  const update=signals([1,3,6,7,9,11].map(i=>message(i)),[],"en").steps;
  assert.equal(sameMessages(range.frame,update),false);
  const next=extendRange(update,range.picked,3,4,range);
  assert.deepEqual(next.picked,new Set([3,5,7,9]));
  assert.equal(next.anchor,3);
});

test("the longest pause compares consecutive timestamps and respects UTC offsets",()=>{
  assert.equal(longestGap([]),null);
  assert.equal(longestGap([message(1),message(60)]),null);
  assert.deepEqual(longestGap([message(1),message(61),message(180),message(230)]),{index:2,minutes:119});
  const items=[{createdAt:"2026-11-01T01:20:00-04:00"},{createdAt:"2026-11-01T01:23:30-05:00"}];
  assert.deepEqual(longestGap(items),{index:1,minutes:63});
});
