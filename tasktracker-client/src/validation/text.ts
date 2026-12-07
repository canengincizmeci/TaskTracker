import { validationContract } from "./contract.generated";

export type TextField = keyof typeof validationContract.fields;

// Matches .NET string.Trim() for Unicode whitespace. Interior whitespace is preserved.
// eslint-disable-next-line no-control-regex -- .NET whitespace includes ASCII tabs and line breaks.
const trimWhitespace = /^[\u0009-\u000d\u0020\u0085\u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000]+|[\u0009-\u000d\u0020\u0085\u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000]+$/gu;
// eslint-disable-next-line no-control-regex -- NUL cannot be stored in PostgreSQL text.
const unsupported = /[\u0000\ud800-\udfff]/u;

export function normalizeText(value: string): string {
  return value.replace(trimWhitespace, "");
}

export function textCapacityIssue(value: string, field: TextField) {
  if (unsupported.test(value)) return "unsupported";
  if (normalizeText(value).length > validationContract.fields[field].max) return "tooLong";
}

export function validText(value: string, field: TextField, required = false): boolean {
  const { min } = validationContract.fields[field];
  return normalizeText(value).length >= Math.max(min, Number(required)) && !textCapacityIssue(value, field);
}
