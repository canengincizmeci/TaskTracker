import assert from "node:assert/strict";
import { after, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";

let vite;
let translate;
let notificationText;
let errorMessage;

before(async () => {
  vite = await createServer({ root: fileURLToPath(new URL("..", import.meta.url)), configFile: false, appType: "custom",
    server: { middlewareMode: true, ws: false } });
  ({ translate } = await vite.ssrLoadModule("/src/i18n/localeContext.ts"));
  ({ notificationText } = await vite.ssrLoadModule("/src/i18n/notificationText.ts"));
  ({ errorMessage } = await vite.ssrLoadModule("/src/api/errorMessage.ts"));
});

after(async () => { await vite?.close(); });

test("the same structured notification renders independently of its stored fallback language", () => {
  const notification = { title: "Saved title", message: "Stored text", templateKey: "task_approved_v1",
    templateTaskTitle: "İş", templateRevision: 2 };
  assert.deepEqual(notificationText(notification, "en"), {
    title: "Submission approved", message: "Revision 2 of 'İş' was approved.",
  });
  assert.deepEqual(notificationText(notification, "tr"), {
    title: "Teslim onaylandı", message: "'İş' görevinin 2. sürümü onaylandı.",
  });
});

test("legacy, unknown, and incomplete notification templates keep their original text", () => {
  const fallback = { title: "Historical title", message: "Historical text" };
  for (const templateKey of [null, "unknown_v1", "task_approved_v1"]) {
    assert.deepEqual(notificationText({ ...fallback, templateKey, templateTaskTitle: "İş" }, "tr"), fallback);
  }
});

test("workflow counts and actor-supplied arguments use the full locale-specific sentence", () => {
  assert.equal(translate("tr", "subtasks", "approved", { approved: 1, total: 2 }), "2 katılımcıdan 1 kişi onaylandı");
  assert.equal(translate("tr", "workflowFeedback", "assigned", { name: "Çağrı" }), "Görev Çağrı adlı kişiye atandı.");
});

test("API feedback preserves details, supports both validation casings and rejects HTML errors", () => {
  const failure = data => ({ isAxiosError: true, response: { data } });
  assert.equal(errorMessage(failure({ Code: "validation_failed", Errors: [{ ErrorMessage: "Field detail" }] }), "fallback"), "Field detail");
  assert.equal(errorMessage(failure({ code: "validation_failed", errors: [{ errorMessage: "Field detail" }] }), "fallback"), "Field detail");
  assert.match(errorMessage(failure({ code: "file_scan_unavailable", message: "other" }), "fallback"), /File scanning/);
  assert.equal(errorMessage(failure({ code: "conflict", message: "Specific conflict" }), "fallback"), "Specific conflict");
  assert.equal(errorMessage({ isAxiosError: true, response: { headers: { "content-type": "text/html; charset=utf-8" }, data: "<h1>Error</h1>" } },
    "fallback"), "fallback");
});
