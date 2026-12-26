import assert from "node:assert/strict";
import { after, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";

let vite, build;
before(async () => {
  vite = await createServer({
    root: fileURLToPath(new URL("..", import.meta.url)), configFile: false, appType: "custom",
    optimizeDeps: { noDiscovery:true }, server: {middlewareMode:true, ws:false, watch:null},
  });
  ({buildFocusCalendar:build} = await vite.ssrLoadModule("/src/utils/focusCalendar.ts"));
});
after(async () => vite?.close());

const nonce = "0123456789abcdef".repeat(2);
const start = Date.parse("2027-01-01T02:55:00+03:00");
const end = start + 25 * 60_000;
const block = {title:"Private title", start, end};
const calendar = (entries, include=false, language="en") => build(entries,include,language,start,nonce);

test("calendar exports independent private events in UTC without disclosing task titles or links", () => {
  const data = calendar([block, {...block,start:end,end:end+60_000}], false, "tr");
  assert.match(data,/DTSTART:20261231T235500Z\r\nDTEND:20270101T002000Z/);
  assert.match(data,/DTSTART:20270101T002000Z\r\nDTEND:20270101T002100Z/);
  assert.equal(new Set(data.match(/^UID:.+/gm)).size, 2);
  assert.equal(data.match(/^CLASS:PRIVATE$/gm).length, 2);
  assert.equal(data.match(/^SUMMARY:Odak süresi$/gm).length, 2);
  assert.doesNotMatch(data,/Private title|DESCRIPTION:|URL:|ORGANIZER:|ATTENDEE:/);
  assert.ok(data.endsWith("END:VCALENDAR\r\n"));
  assert.match(calendar([block]),/SUMMARY:Focus block/);
});

test("opted-in titles fold on Unicode boundaries and cannot inject event fields", () => {
  const phrase = "Izgara, ışık; 🌠".repeat(40);
  const data = calendar([{...block,title:phrase+"\\\r\nATTENDEE:abc\u0000\u202e"}], true);
  for (const line of data.split("\r\n")) assert.ok(Buffer.byteLength(line) <= 75);
  const expected = "Izgara\\, ışık\\; 🌠".repeat(40)+"\\\\ ATTENDEE:abc";
  assert.equal(data.replaceAll("\r\n ","").match(/^SUMMARY:(.+)$/m)[1],expected);
  assert.doesNotMatch(data,/^ATTENDEE:|\p{Bidi_Control}|\p{Cs}/mu);
});

test("calendar rejects incomplete or reversed intervals before creating a file", () => {
  assert.throws(()=>calendar([]),RangeError);
  for (const value of [start, start-1, NaN, Infinity, 9e15]) {
    assert.throws(()=>calendar([{...block,end:value}]),RangeError);
  }
});
