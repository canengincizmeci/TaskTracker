import { useTranslation } from "../i18n/localeContext";
import { useId } from "react";

export default function MlConsentCheckbox({ checked, disabled, onChange, collaborative = false }: {
  checked: boolean;
  disabled: boolean;
  onChange: (checked: boolean) => void;
  collaborative?: boolean;
}) {
  const t = useTranslation("privacy");
  const description = useId();

  return <div className="task-ml-consent">
    <label>
      <input type="checkbox" name={collaborative ? "collaborativeMlConsent" : "mlConsentGranted"} checked={checked} disabled={disabled}
        aria-describedby={description} onChange={event => onChange(event.currentTarget.checked)} />
      <span>{t(collaborative ? "collaborativeChoice" : "ownerChoice")}</span>
    </label>
    <p id={description}>{t(collaborative ? "collaborativeScope" : "ownerScope")}</p>
  </div>;
}
