import { translate } from "../i18n/localeContext";
import { documentLanguage } from "../i18n/language";
import type { TranslationKey } from "../i18n/catalog";
import { isAxiosError } from "axios";

const localizedCodes = new Map<string, TranslationKey<"errors">>([
  ["unsupported_language", "unsupportedLanguage"],
  ["invalid_credentials", "invalidCredentials"],
  ["email_not_verified", "unverifiedEmail"],
  ["file_scan_unavailable", "fileScanUnavailable"],
  ["subtask_upload_unavailable", "subtaskUploadUnavailable"],
  ["discussion_upload_unavailable", "discussionUploadUnavailable"],
]);

export function errorMessage(error: unknown, fallback: string): string {
  if (!isAxiosError(error)) return fallback;
  const response = error.response;
  if (String(response?.headers?.["content-type"] ?? "").toLowerCase().includes("text/html")) return fallback;
  const data: unknown = response?.data;
  if (typeof data === "string" && data.trim()) return data;
  if (data && typeof data === "object") {
    const details = data as Record<string, unknown>;
    const code = details.code ?? details.Code;
    const key = typeof code === "string" ? localizedCodes.get(code) : undefined;
    if (key) return translate(documentLanguage(), "errors", key);

    // Both the existing PascalCase envelope and new camelCase consumers can supply field errors.
    const errors = details.Errors ?? details.errors;
    if (Array.isArray(errors)) {
      for (const item of errors) {
        if (!item || typeof item !== "object") continue;
        const message = item.ErrorMessage ?? item.errorMessage;
        if (typeof message === "string" && message.trim()) return message.trim();
      }
    }
    for (const property of ["message", "Message", "title"] as const) {
      const message = details[property];
      if (typeof message === "string" && message.trim()) return message.trim();
    }
  }
  return fallback;
}
