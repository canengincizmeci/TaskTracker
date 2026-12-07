import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import ts from "typescript";

const catalogKeys = new Set();
const placeholderNames = (value) => new Set(Array.from(value.matchAll(/\{(\w+)\}/g), match => match[1]));
let count = 0;

function checkCatalog(node, path) {
  assert(ts.isObjectLiteralExpression(node), `${path} must be an object`);
  const keys = new Set();
  for (const property of node.properties) {
    assert(ts.isPropertyAssignment(property) && "text" in property.name, `Invalid catalog entry in ${path}`);
    const key = property.name.text;
    const fullKey = `${path}.${key}`;
    assert(!keys.has(key), `Duplicate key ${fullKey}`);
    keys.add(key);
    const value = property.initializer;
    if (ts.isObjectLiteralExpression(value)) {
      checkCatalog(value, fullKey);
      continue;
    }
    assert(ts.isArrayLiteralExpression(value) && value.elements.length === 2, `${fullKey} requires English and Turkish`);
    const [english, turkish] = value.elements;
    assert(ts.isStringLiteral(english) && english.text.trim(), `${fullKey} is missing English`);
    assert(ts.isStringLiteral(turkish) && turkish.text.trim(), `${fullKey} is missing Turkish`);
    assert.deepEqual(placeholderNames(english.text), placeholderNames(turkish.text), `Placeholder mismatch in ${fullKey}`);
    catalogKeys.add(fullKey);
    count++;
  }
  assert(keys.size, `Empty catalog ${path}`);
}

for (const [file, name] of [["catalog.ts", "messages"], ["uiMessages.ts", "uiMessages"]]) {
  const url = new URL(`../src/i18n/${file}`, import.meta.url);
  const source = ts.createSourceFile(file, readFileSync(url, "utf8"), ts.ScriptTarget.Latest, true);
  const definition = source.statements.filter(ts.isVariableStatement)
    .flatMap(statement => statement.declarationList.declarations)
    .find(declaration => ts.isIdentifier(declaration.name) && declaration.name.text === name);
  assert(definition?.initializer && ts.isAsExpression(definition.initializer), `Missing typed catalog in ${file}`);
  checkCatalog(definition.initializer.expression, name);
}

const pluralNamespaces = ["dashboard", "workspaceFeedback", "invitations", "workflowFeedback"];
for (const key of catalogKeys) {
  if (!pluralNamespaces.some(namespace => key.startsWith(`messages.${namespace}.`))) continue;
  if (key.endsWith("One")) assert(catalogKeys.has(key.slice(0, -3) + "Other"), `Missing plural counterpart for ${key}`);
  if (key.endsWith("Other")) assert(catalogKeys.has(key.slice(0, -5) + "One"), `Missing singular counterpart for ${key}`);
}

// Only the four notification producers use this versioned template naming convention.
for (const file of ["NotificationManager", "SubTaskManager", "TaskRequestManager", "TaskShareManager"]) {
  const source = readFileSync(new URL(`../../TaskTracker.Bussiness/Concrete/${file}.cs`, import.meta.url), "utf8");
  for (const [, key] of source.matchAll(/"((?:task|subtask)_[a-z_]+)_v1"/g)) {
    assert(catalogKeys.has(`messages.notifications.${key}_title`), `Missing notification title for ${key}`);
    assert(catalogKeys.has(`messages.notifications.${key}_body`), `Missing notification body for ${key}`);
  }
}

console.log(`Localization catalogs verified (${count} English, ${count} Turkish)`);

