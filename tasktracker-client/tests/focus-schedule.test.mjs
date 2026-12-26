import assert from "node:assert/strict";
import { after, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";

let vite, schedule, arrange;
before(async () => {
  vite = await createServer({
    root: fileURLToPath(new URL("..", import.meta.url)), configFile: false,
    appType: "custom", server: {middlewareMode: true, ws: false, watch: null},
  });
  ({schedule,arrange} = await vite.ssrLoadModule("/src/components/schedule.ts"));
});
after(async () => vite?.close());

const work=(...minutes)=>minutes.map((m,i)=>({
  title:"Task "+i, path:"/task/"+i, minutes:m, seconds:m*60,
}));
const durations=frame=>frame.slots.map(n=>n.minutes);

test("fitting is a preview, preserves locks and allocates whole minutes without growing short blocks",()=>{
  const blocks=work(25,25,25,1);
  const pinned=new Set([blocks[0].path]);
  assert.deepEqual(durations(schedule(blocks,0,61,pinned,false)),[25,25,25,1]);
  assert.deepEqual(durations(schedule(blocks,0,61,pinned,true)),[25,18,17,1]);
  const tooShort=schedule(blocks,0,35,pinned,true);
  assert.equal(tooShort.minimum,36);
  assert.equal(tooShort.canFit,false);
  assert.deepEqual(durations(tooShort),[25,25,25,1]);
  assert.deepEqual(blocks,work(25,25,25,1));
});

test("ended blocks drop out, running and paused clocks always keep their remaining minutes",()=>{
  const blocks=work(25,25,25,45,25);
  blocks[0].deadline=90001;
  blocks[1].seconds=0;
  blocks[2].seconds=599;
  const model=schedule(blocks,30000,52,new Set(),true);
  assert.deepEqual(durations(model),[2,10,25,15]);
  assert.deepEqual(model.slots.map(s=>s.index),[0,2,3,4]);
  assert.deepEqual(model.slots.map(s=>s.started),[true,true,false,false]);
  assert.equal(schedule(blocks,90001,52,new Set(),true).slots.length,3);
  assert.deepEqual(schedule([blocks[1]],0,60,new Set(),true).slots,[]);
});

test("all feasible budgets are exact for dense plans, including adjacent single-minute tasks",()=>{
  const blocks=work(1,1,90,90,2,25,15,15,15,90,89,1);
  const {minimum,total}=schedule(blocks,0,5,new Set(),false);
  for(let budget=minimum;budget<=total;budget++){
    const {slots,duration}=schedule(blocks,0,budget,new Set(),true);
    assert.equal(duration,budget);
    slots.forEach((n,i)=>{
      assert.ok(n.minutes>=Math.min(5,n.original) && n.minutes<=n.original);
      assert.equal(n.from,slots[i-1]?.to??0);
    });
  }
});

test("the draggable boundary maps back to the correct minute even in free space",()=>{
  const {slots}=schedule(work(1,90,3,10,45),0,60,new Set(),false);
  for(let budget=5;budget<=180;budget++){
    for(const extent of [0,200]){
      const {nodes,cutoff,minuteAt}=arrange(slots,budget,extent);
      assert.equal(minuteAt(cutoff),budget);
      nodes.forEach(n=>{
        assert.equal(minuteAt(n.x),n.from);
        assert.equal(minuteAt(n.x+n.width),n.to);
      });
    }
  }
});
