import { useState } from "react";
import LanguageSelect from "./LanguageSelect";
import { useLocale, useTranslation } from "../i18n/localeContext";
import type { Language } from "../i18n/language";

export default function LanguagePreferences() {
  const { language, saveLanguage } = useLocale();
  const t = useTranslation("common");
  const [busy, setBusy] = useState(false);
  const [result, setResult] = useState<"saved" | "saveFailed">();

  async function save(next: Language) {
    if (busy || language === next) return;
    setBusy(true);
    setResult(undefined);
    try {
      await saveLanguage(next);
      setResult("saved");
    } catch {
      setResult("saveFailed");
    } finally {
      setBusy(false);
    }
  }

  return <section className="account-section" aria-labelledby="language-preferences" aria-busy={busy}>
    <h2 id="language-preferences">{t("preferences")}</h2>
    <LanguageSelect language={language} onChange={save} disabled={busy} />
    <div role="status">{result === "saved" ? t("saved") : null}</div>
    <div role="alert">{result === "saveFailed" ? t("saveFailed") : null}</div>
  </section>;
}

