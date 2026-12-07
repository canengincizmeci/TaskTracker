import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import test from "node:test";

const clientRoot = path.resolve(import.meta.dirname, "..");

test("AdminDashboardPage logout invokes server session revocation via useAuth().logout", () => {
  const source = fs.readFileSync(path.join(clientRoot, "src/pages/AdminDashboardPage.tsx"), "utf8");
  assert.match(source, /useAuth\(\)/);
  assert.match(source, /await logout\(\)/);
  assert.doesNotMatch(source, /sessionStorage\.clear\(\)/);
});

test("TaskMlConsentDialog sends owner policyVersion when updating owner ML consent", () => {
  const dialogSource = fs.readFileSync(path.join(clientRoot, "src/components/TaskMlConsentDialog.tsx"), "utf8");
  const serviceSource = fs.readFileSync(path.join(clientRoot, "src/api/taskService.ts"), "utf8");
  assert.match(dialogSource, /task\.mlConsent\?\.currentPolicyVersion/);
  assert.match(dialogSource, /updateTaskMlConsent\(task\.id,\s*granted,\s*initial\.version,\s*granted \? initial\.policyVersion : undefined\)/);
  assert.match(serviceSource, /policyVersion \? \{ granted, version, policyVersion \} : \{ granted, version \}/);
});
