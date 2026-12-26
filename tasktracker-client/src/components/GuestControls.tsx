import { ChevronDown, Globe2 } from "lucide-react";
import { useLocale, useTranslation } from "../i18n/localeContext";
import ThemeToggle from "./ThemeToggle";

export default function GuestControls() {
  const { language, setGuestLanguage } = useLocale();
  const t = useTranslation("common");
  return (
    <div className="launch-options">
      <label>
        <Globe2 aria-hidden="true" size={17}/>
        <span aria-hidden="true">{language.toUpperCase()}</span>
        <ChevronDown aria-hidden="true" size={13}/>
        <select value={language} aria-label={t("language")}
          onChange={event => setGuestLanguage(event.target.value === "tr" ? "tr" : "en")}>
          <option value="en" lang="en">English</option>
          <option value="tr" lang="tr">Türkçe</option>
        </select>
      </label>
      <ThemeToggle compact />
    </div>
  );
}
