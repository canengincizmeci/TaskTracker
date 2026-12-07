import { createContext, useContext } from "react";
import { messages, type Namespace, type TranslationKey } from "./catalog";
import type { Language } from "./language";

type Parameters = Readonly<Record<string, string | number>>;
export function translate<N extends Namespace>(language: Language, namespace: N, key: TranslationKey<N>, params?: Parameters) {
  const pair = messages[namespace][key] as readonly [string, string];
  return pair[language === "tr" ? 1 : 0].replace(/\{(\w+)\}/g, (match, name: string) => {
    const value = params?.[name];
    return typeof value === "number" ? new Intl.NumberFormat(language).format(value) : value ?? match;
  });
}

export const LocaleContext = createContext({
  language: "en" as Language,
  setGuestLanguage: (_language: Language) => { void _language; },
  saveLanguage: async (_language: Language) => { void _language; },
});

export function useLocale() { return useContext(LocaleContext); }

export function useTranslation<N extends Namespace>(namespace: N) {
  const { language } = useLocale();
  return (key: TranslationKey<N>, params?: Parameters) => translate(language, namespace, key, params);
}

