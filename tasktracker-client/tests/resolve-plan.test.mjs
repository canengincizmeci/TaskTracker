import assert from "node:assert/strict";
import { after, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";

let vite, client, auth, isPlanPath, resolvePlan;
before(async () => {
  vite = await createServer({
    root: fileURLToPath(new URL("..", import.meta.url)),
    configFile: false, appType: "custom", logLevel: "silent",
    server: {middlewareMode: true, ws: false, watch: null}, optimizeDeps: {noDiscovery: true, include: []},
  });
  ({default: client} = await vite.ssrLoadModule("/src/api/axiosClient.ts"));
  auth = await vite.ssrLoadModule("/src/utils/authStorage.ts");
  ({isPlanPath, resolvePlan} = await vite.ssrLoadModule("/src/components/resolvePlan.ts"));
});
after(async () => vite?.close());

const block = target => ({path: "/tasks/task-detail/" + target, minutes: 25, seconds: 345});
const denied = (status, data) => ({isAxiosError: true, response: {status, data}});
const review = {
  id: 6, taskRequestId: 1, title: "Artwork", capabilities: {canReview: true},
  status: "InReview", currentSubmissionId: null,
  participants: [
    {status: "InReview", latestSubmissionId: 100, userName: "Ece"},
    {status: "InReview", latestSubmissionId: 110, userName: "Alex"},
    {status: "Completed", latestSubmissionId: 102, userName: "Kim"},
  ],
};

test("only canonical task paths and bounded clocks are eligible for lookup", async () => {
  let reads = 0;
  client.get = async () => {reads++;};
  const invalid = [
    null, "https://external.test/", "//external.test/", "/tasks/task-detail/1?submission=5",
    ...["0","-1","2147483648","02","3/../4","3?subtask=0","3?subtask=9&submission=2147483648",
      "3?subtask=1&subtask=2","2#anchor","3%0a","3\n"].map(value => block(value).path),
  ];
  invalid.forEach(path => assert.equal(isPlanPath(path), false));
  assert.ok(isPlanPath(block("2147483647?subtask=1&submission=2").path));
  const bad = [...invalid.map(path => ({...block(1), path})), {...block(2), minutes: 91},
    {...block(3), seconds: 1501}, {...block(4), seconds: -1}];
  assert.deepEqual(await resolvePlan(bad), {blocks: [], unavailable: bad.length, failed: 0});
  assert.equal(reads, 0);
});

test("restoring gets fresh titles, strips extra fields and keeps each exact pending review in order", async () => {
  const paths = [];
  client.get = async url => {
    paths.push(url);
    return {data: url === "/TaskRequest/1/subtasks/6" ? review : {id: 4, title: "Renamed"}};
  };
  const a = block("1?subtask=6&submission=110"), b = block("1?subtask=6&submission=100");
  const parent = {...block(4), seconds: 0};
  const result = await resolvePlan([
    {...a, title: "Obsolete title", deadline: 1234}, parent, block("1?subtask=6&submission=102"),
    block("1?subtask=6&submission=99"), b, a,
  ]);
  assert.deepEqual(paths, ["/TaskRequest/1/subtasks/6", "/TaskRequest/get-task/4"]);
  assert.deepEqual(result, {blocks: [
    {...a, title: "Artwork · Alex"}, {...parent, title: "Renamed"}, {...b, title: "Artwork · Ece"},
  ], unavailable: 3, failed: 0});
});

test("one sibling projection handles legacy review links, removed children and lost review rights", async () => {
  const paths = [];
  client.get = async url => {
    paths.push(url);
    return {data: [
      {...review, participants: [], currentSubmissionId: 100, assigneeUserName: "Ece"},
      {...review, id: 7, capabilities: {canReview: false}},
      {...review, id: 8, currentSubmissionId: 110},
    ]};
  };
  const plain = block("1?subtask=7"), legacy = block("1?subtask=6&submission=100");
  assert.deepEqual(await resolvePlan([
    legacy, block("1?subtask=6&submission=110"), block("1?subtask=7&submission=100"),
    block("1?subtask=8&submission=100"), plain, block("1?subtask=9"),
  ]), {blocks: [{...legacy, title: "Artwork · Ece"}, {...plain, title: "Artwork"}], unavailable: 4, failed: 0});
  assert.deepEqual(paths, ["/TaskRequest/1/subtasks"]);
});

test("distinguishes lost access from temporary errors and never follows children of a revoked parent", async () => {
  let count = 0;
  client.get = async url => {
    count++;
    const id = Number(url.split("/").at(-1));
    if (id === 1) throw denied(400, "Veri bulunamadı");
    if (id === 2) throw denied(403);
    if (id === 3) throw denied(404);
    if (id === 4) return {data: {id, canView: false, title: "Denied"}};
    if (id === 5) return {data: {id, canViewParticipants: false, title: "Public"}};
    if (id === 6) throw denied(503);
    if (id === 7) throw new Error("Offline");
    return {data: {id: 1000, title: "Wrong task"}};
  };
  assert.deepEqual(await resolvePlan([
    block("1?subtask=9"), block(1), block(2), block(3), block(4), block(5), block("5?subtask=9"),
    block(6), block(7), block(8),
  ]), {blocks: [{...block(5), title: "Public"}], unavailable: 6, failed: 3});
  assert.equal(count, 8);
});

test("an abort or session switch discards in-flight data and stops scheduling lookups", async () => {
  const original = Object.getOwnPropertyDescriptor(globalThis, "sessionStorage");
  Object.defineProperty(globalThis, "sessionStorage", {configurable: true, value: {removeItem() {}}});
  try {
    for (const expire of [false, true]) {
      let requests = 0;
      const ctrl = new AbortController();
      client.get = async (url, {signal}) => {
        requests++;
        assert.equal(signal, ctrl.signal);
        await Promise.resolve();
        if (expire) auth.clearAuthTokens();
        else ctrl.abort();
        return {data: {id: Number(url.split("/").at(-1)), title: "Old session"}};
      };
      await assert.rejects(resolvePlan([1,2,3,4,5].map(block), ctrl.signal), {name: "AbortError"});
      assert.equal(requests, 3);
    }
  } finally {
    if (original) Object.defineProperty(globalThis, "sessionStorage", original);
    else delete globalThis.sessionStorage;
  }
});
