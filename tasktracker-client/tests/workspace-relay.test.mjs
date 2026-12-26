import assert from "node:assert/strict";
import { after, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";

let vite, relay;
before(async () => {
  vite = await createServer({
    root: fileURLToPath(new URL("..", import.meta.url)),
    configFile: false,
    appType: "custom",
    server: { middlewareMode: true, ws: false, watch: null },
  });
  relay = await vite.ssrLoadModule("/src/features/nexus-3d/engine/relay.ts");
});
after(async () => vite?.close());

const work = (id, props = {}) => Object.freeze({
  id, ownerId: 1, ownerUserName: "Alex", assigneeUserId: 2, assigneeUserName: "Max",
  activity: true, canView: true, status: "Pending", priority: "Medium", ...props,
});
const today = Date.parse("2026-03-29T00:00Z") / 86400000;
const ids = edges => edges.map(e => e.task.id);

test("Only visible, active, open tasks contribute names or counts", () => {
  const tasks = [
    work(1, { canView: false }), work(2, { activity: false }),
    work(3, { status: "Completed" }), work(4, { status: "Cancelled" }),
    work(5, { assigneeUserId: null }),
  ];
  const { edges, centers } = relay.network(tasks, [{ userId: 3, userName: "Sally" }]);
  assert.deepEqual(ids(edges), [5]);
  assert.deepEqual(centers, [{ id: 1, name: "Alex", count: 1 }, { id: 3, name: "Sally", count: 0 }]);
});

test("Assignments flow out, reviews flow back, solo work stays local", () => {
  const { edges, people } = relay.network([
    work(1, { status: "InProgress" }), work(2, { status: "InReview" }),
    work(3, { assigneeUserId: 1 }), work(4, { assigneeUserId: null }),
    work(5, { assigneeUserId: 3, dueDate: "2026-03-28" }),
  ], []);
  assert.equal(people.get(1).count, 5);
  assert.equal(people.get(2).count, 2);
  assert.deepEqual(ids(relay.filterTransfers(edges, 1, "in")), [2]);
  assert.deepEqual(ids(relay.filterTransfers(edges, 1, "out")), [5, 1]);
  assert.deepEqual(ids(relay.filterTransfers(edges, 1, "review")), [2]);
  assert.deepEqual(ids(relay.filterTransfers(edges, 1, "local")), [3, 4]);
  assert.deepEqual(ids(relay.filterTransfers(edges, 2, "in")), [1]);
  const peers = relay.peers(edges, people, 1, today);
  assert.deepEqual(peers.map(p => [p.person.id, p.incoming, p.outgoing, p.review, p.late]),
    [[3, 0, 1, 0, 1], [2, 1, 1, 1, 0]]);
});

test("Due windows include the chosen calendar day and skip undated work", () => {
  const { edges } = relay.network([
    work(1, { dueDate: "2026-03-29T00:00:00" }), work(2, { dueDate: "2026-03-28" }),
    work(3, { dueDate: "2026-03-29", priority: "Critical" }), work(4, { dueDate: "2026-04-04" }),
    work(5, { dueDate: "2026-04-05" }), work(6, { dueDate: null }), work(7, { dueDate: "invalid" }),
  ], []);
  assert.deepEqual(ids(edges), [2, 3, 1, 4, 5, 6, 7]);
  const view = n => relay.byDay(edges, today, n);
  assert.deepEqual(view("all").days, [1, 2, 0, 0, 0, 0, 0, 1]);
  assert.equal(view("all").undated, 2);
  assert.deepEqual(ids(view(-1).visible), [2]);
  assert.deepEqual(ids(view(0).visible), [2, 3, 1]);
  assert.deepEqual(ids(view(6).visible), [2, 3, 1, 4]);
  assert.deepEqual(ids(view("undated").visible), [6, 7]);
});

test("Every contact gets one reachable orbital position on dense teams", () => {
  const max = relay.trackLimit;
  for (let n = 1; n <= 2 * max + 1; n++) {
    const rows = Array.from({ length: n }, (_, id) => ({ id }));
    const seen = [];
    for (let page = 0; page < Math.ceil(n / max); page++) {
      const set = relay.constellation(rows, page);
      const placed = [{ x: .5, y: .45 }];
      for (const point of set) {
        seen.push(point.id);
        assert.ok(point.x >= .15 && point.x <= .85 && point.y > .10 && point.y < .75);
        assert.ok(placed.every(p => Math.abs(p.x - point.x) >= .28 || Math.abs(p.y - point.y) > .24));
        placed.push(point);
      }
    }
    assert.deepEqual(seen, rows.map(r => r.id));
  }
});
