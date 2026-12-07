import { useCallback } from "react";
import { useLocale } from "./localeContext";
import { documentLanguage, type Language } from "./language";
import { uiMessages } from "./uiMessages";

export type UiKey = keyof typeof uiMessages;

export function uiText(key: UiKey, language: Language = documentLanguage()): string {
  return uiMessages[key][language === "tr" ? 1 : 0];
}

export function useUiText() {
  const { language } = useLocale();
  return useCallback((key: UiKey) => uiText(key, language), [language]);
}

