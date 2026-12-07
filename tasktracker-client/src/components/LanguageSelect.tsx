import { useTranslation } from "../i18n/localeContext";
import { normalizeLanguage, type Language } from "../i18n/language";

export default function LanguageSelect({ language, onChange, disabled }: {
  language: Language;
  onChange: (language: Language) => void;
  disabled?: boolean;
}) {
  const t = useTranslation("common");
  return <label className="language-select">
    {t("language")}
    <select value={language} aria-disabled={disabled || undefined} onChange={event => {
      if (disabled) return;
      const next = normalizeLanguage(event.target.value);
      if (next) onChange(next);
    }}>
      <option value="en" lang="en">English</option>
      <option value="tr" lang="tr">Türkçe</option>
    </select>
  </label>;
}

