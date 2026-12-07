import { cloneElement, useId, type ReactElement } from "react";
import { useLocale, useTranslation } from "../i18n/localeContext";
import { validationContract } from "../validation/contract.generated";
import { normalizeText, textCapacityIssue, type TextField } from "../validation/text";

type FieldAccessibility = { "aria-describedby"?: string; "aria-invalid"?: boolean | "true" | "false" | "grammar" | "spelling" };

export default function CharacterCount({ field, value, children }: {
  field: TextField;
  value: string;
  children: ReactElement<FieldAccessibility>;
}) {
  const id = useId();
  const { language } = useLocale();
  const t = useTranslation("validation");
  const count = normalizeText(value).length;
  const { max } = validationContract.fields[field];
  const issue = textCapacityIssue(value, field);
  const format = new Intl.NumberFormat(language);
  const description = [children.props["aria-describedby"], id, issue ? `${id}-issue` : ""].filter(Boolean).join(" ");

  return <span className="validation-count-field">
    {cloneElement(children, { "aria-describedby": description, "aria-invalid": issue ? true : children.props["aria-invalid"] })}
    <small id={id} className="validation-count" aria-label={t("count", { count, max })}>
      {format.format(count)} / {format.format(max)}
    </small>
    <small id={`${id}-issue`} className="validation-count-issue" role="status" aria-live="polite" aria-atomic="true">
      {issue ? t(issue, { max }) : ""}
    </small>
  </span>;
}
