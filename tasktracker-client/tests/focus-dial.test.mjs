import assert from "node:assert/strict";
import { after, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";

let vite, dial, plan;
before(async () => {
  vite = await createServer({
    root: fileURLToPath(new URL("..", import.meta.url)), configFile: false,
    appType: "custom", server: {middlewareMode: true, ws: false, watch: null},
  });
  dial = await vite.ssrLoadModule("/src/components/focusDial.ts");
  plan = await vite.ssrLoadModule("/src/components/focusPlan.ts");
});
after(async () => vite?.close());

test("the minute dial crosses the angular seam without wrapping the clock", () => {
  assert.deepEqual(dial.dialPosition(45), {x:300,y:131});
  assert.equal(dial.dialMinutes(-179,179,20,1),20.6);
  assert.equal(dial.dialMinutes(179,-179,20,1),19.4);
  assert.equal(dial.dialMinutes(-170,150,90,1),90);
  assert.equal(dial.dialMinutes(-150,-130,10,8),8);
});

test("shortening the active clock to the minimum keeps elapsed work and a running timer", () => {
  assert.equal(dial.minimumDuration(25,1500),1);
  assert.equal(dial.minimumDuration(25,0),1);
  assert.equal(dial.minimumDuration(90,1),90);
  const active = plan.editPlan(plan.emptyPlan(), {type:"toggle"}, 0);
  const now = 121000;
  const minutes = dial.minimumDuration(active.solo.minutes, plan.secondsLeft(active.solo,now));
  assert.equal(minutes,3);
  const shorter = plan.editPlan(active, {type:"length",index:0,minutes}, now);
  assert.equal(plan.secondsLeft(shorter.solo,now),59);
  assert.equal(plan.secondsLeft(shorter.solo,now+1000),58);
});
