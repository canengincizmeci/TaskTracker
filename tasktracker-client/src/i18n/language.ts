export type Language = "en" | "tr";

export function normalizeLanguage(value: unknown): Language | undefined {
  if (typeof value !== "string") return;
  const primary = value.trim().toLowerCase().match(/^(en|tr)(?:-[a-z0-9]{2,8})*$/)?.[1];
  if (primary === "en" || primary === "tr") return primary;
}

const preferenceKey = "tasktracker.language";

export function initialLanguage(): Language {
  let explicit: Language | undefined;
  try {
    explicit = normalizeLanguage(globalThis.localStorage?.getItem(preferenceKey));
  } catch {
    // Storage may be disabled in a privacy-restricted session.
  }
  return explicit ?? Array.from(globalThis.navigator?.languages ?? [])
    .map(normalizeLanguage).find(language => language !== undefined) ?? "en";
}

export function rememberLanguage(language: Language) {
  try {
    globalThis.localStorage?.setItem(preferenceKey, language);
  } catch {
    // The active setting remains usable for this session.
  }
}

export function documentLanguage(): Language {
  return normalizeLanguage(globalThis.document?.documentElement.lang) ?? "en";
}

