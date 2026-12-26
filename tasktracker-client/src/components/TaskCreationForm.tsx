import { useUiText } from "../i18n/uiText";
import { useLayoutEffect, useRef, useState } from "react";
import type { ChangeEvent, FormEvent } from "react";
import type { TaskPriority } from "../types/CreateTaskRequest";
import type { TaskCreationFormValue } from "../types/taskCreationForm";
import { localCalendarDate } from "../utils/localCalendarDate";
import CharacterCount from "./CharacterCount";
import BlueprintButton from "./BlueprintButton";
import { normalizeText, textCapacityIssue, validText } from "../validation/text";
import { validationContract } from "../validation/contract.generated";
import { useTranslation } from "../i18n/localeContext";
import MlConsentCheckbox from "./MlConsentCheckbox";
import NexusTaskForge from "../features/nexus-3d/NexusTaskForge";
import { ArrowRight, ChartNoAxesColumnIncreasing, Tag, Text, Type } from "lucide-react";

export type TaskCreationAssignee = {
  id: number;
  label: string;
};

type TaskCreationFormProps = {
  idPrefix: string;
  value: TaskCreationFormValue;
  onChange: (value: TaskCreationFormValue) => void;
  onSubmit: (value: TaskCreationFormValue) => void | Promise<void>;
  onCancel: () => void;
  submitting: boolean;
  error?: string;
  onClearError?: () => void;
  assignees?: TaskCreationAssignee[];
  heading?: string;
  description?: string;
  embedded?: boolean;
};

const priorities: TaskPriority[] = ["Low", "Medium", "High", "Critical"];

export default function TaskCreationForm({
  idPrefix,
  value,
  onChange,
  onSubmit,
  onCancel,
  submitting,
  error = "",
  onClearError,
  assignees,
  heading,
  description,
  embedded = false,
}: TaskCreationFormProps) {
  const ui = useUiText();
  const validationText = useTranslation("validation");
  const [validationError, setValidationError] = useState<"title" | "description" | "category" | "dueDate">();
  const errorId = `${idPrefix}-validation-error`;
  const titleRef = useRef<HTMLInputElement>(null);
  const descriptionRef = useRef<HTMLTextAreaElement>(null);
  const categoryRef = useRef<HTMLInputElement>(null);
  const dueDateRef = useRef<HTMLInputElement>(null);

  useLayoutEffect(() => {
    if (!validationError) return;
    const fields = { title: titleRef, description: descriptionRef, category: categoryRef, dueDate: dueDateRef };
    fields[validationError].current?.focus();
  }, [validationError]);

  const invalidField = (field: NonNullable<typeof validationError>) => validationError === field
    ? { "aria-invalid": true, "aria-describedby": errorId }
    : {};

  const updateField = (event: ChangeEvent<HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement>) => {
    const { name, value: fieldValue } = event.target;
    onChange({
      ...value,
      [name]: name === "assigneeUserId"
        ? fieldValue ? Number(fieldValue) : null
        : name === "dueDate" ? fieldValue || null : fieldValue,
    });
    if (validationError) setValidationError(undefined);
    if (error) onClearError?.();
  };

  const handleSubmit = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const normalized: TaskCreationFormValue = {
      ...value,
      title: normalizeText(value.title),
      description: normalizeText(value.description),
      category: normalizeText(value.category),
    };

    if (!validText(normalized.title, "taskTitle")) {
      setValidationError("title");
      return;
    }
    if (!validText(normalized.description, "taskDescription")) {
      setValidationError("description");
      return;
    }
    if (!validText(normalized.category, "taskCategory")) {
      setValidationError("category");
      return;
    }
    if (normalized.dueDate && (normalized.dueDate.length !== 10 || normalized.dueDate < localCalendarDate() || normalized.dueDate > validationContract.lastTaskDueDate)) {
      setValidationError("dueDate");
      return;
    }

    setValidationError(undefined);
    void onSubmit(normalized);
  };

  const field = validationError === "title" ? "taskTitle" : validationError === "description" ? "taskDescription" : "taskCategory";
  const capacityError = validationError && validationError !== "dueDate" ? textCapacityIssue(value[validationError], field) : undefined;
  const displayedError = capacityError ? validationText(capacityError, { max: validationContract.fields[field].max })
    : validationError === "dueDate" && value.dueDate && (value.dueDate.length !== 10 || value.dueDate > validationContract.lastTaskDueDate) ? validationText("dateRange")
      : validationError ? ui(`taskValidation.${validationError}`) : error;

  return (
    <form className={`task-creation-form${embedded ? " task-creation-form--embedded" : ""}`}
      onSubmit={handleSubmit} aria-busy={submitting} noValidate>
      <div className="task-creation-form__fields">
      {heading && (
        <div className="task-creation-form__header">
          <h3>{heading}</h3>
          {description && <p>{description}</p>}
        </div>
      )}

      <div className="task-creation-form__field">
        <label htmlFor={`${idPrefix}-title`}><Type size={15} />{ui("common.title")} <span aria-hidden="true">*</span></label>
        <CharacterCount field="taskTitle" value={value.title}>
          <input ref={titleRef} id={`${idPrefix}-title`} name="title" autoFocus={embedded} {...invalidField("title")} value={value.title}
            onChange={updateField} disabled={submitting} required placeholder={ui("tasks.titlePrompt")} />
        </CharacterCount>
      </div>

      <div className="task-creation-form__field">
        <label htmlFor={`${idPrefix}-description`}><Text size={15} />{ui("common.description")} <span aria-hidden="true">*</span></label>
        <CharacterCount field="taskDescription" value={value.description}>
          <textarea ref={descriptionRef} id={`${idPrefix}-description`} name="description" {...invalidField("description")} value={value.description}
            onChange={updateField} disabled={submitting} rows={3} required placeholder={ui("tasks.detailsPrompt")} />
        </CharacterCount>
        <BlueprintButton title={value.title} description={value.description} dueDate={value.dueDate} busy={submitting}
          onApply={description => {
            onChange({ ...value, description });
            setValidationError(undefined);
            if (error) onClearError?.();
          }} />
      </div>

      <section className="task-creation-form__planning" aria-label={ui("tasks.plan")}>
        <div className="task-creation-form__planning-grid">
          <div className="task-creation-form__field">
            <label htmlFor={`${idPrefix}-category`}><Tag size={15} />{ui("common.category")} <span aria-hidden="true">*</span></label>
            <CharacterCount field="taskCategory" value={value.category}>
              <input ref={categoryRef} id={`${idPrefix}-category`} name="category" {...invalidField("category")} value={value.category}
                onChange={updateField} disabled={submitting} required placeholder={ui("tasks.categoryExample")} />
            </CharacterCount>
          </div>

          <div className="task-creation-form__field">
            <label htmlFor={`${idPrefix}-due-date`}>{ui("common.date")} <span className="task-creation-form__optional">{ui("common.optional")}</span></label>
            <input ref={dueDateRef} id={`${idPrefix}-due-date`} name="dueDate" {...invalidField("dueDate")} type="date"
              value={value.dueDate ?? ""} min={localCalendarDate()} max={validationContract.lastTaskDueDate} onChange={updateField} disabled={submitting} />
          </div>

          {assignees && (
            <div className="task-creation-form__field">
              <label htmlFor={`${idPrefix}-assignee`}>{ui("common.assignee")} <span className="task-creation-form__optional">{ui("common.optional")}</span></label>
              <select id={`${idPrefix}-assignee`} name="assigneeUserId"
                value={value.assigneeUserId ?? ""} onChange={updateField} disabled={submitting}>
                <option value="">{ui("tasks.optionUnassigned")}</option>
                {assignees.map((assignee) => (
                  <option key={assignee.id} value={assignee.id}>{assignee.label}</option>
                ))}
              </select>
            </div>
          )}

          <fieldset className="task-priority-dial" disabled={submitting}>
            <legend>{ui("common.priority")}</legend>
            <div>
              {priorities.map((priority) => (
                <label key={priority} data-priority={priority}>
                  <input name="priority" type="radio" value={priority} checked={value.priority === priority} onChange={updateField} />
                  <ChartNoAxesColumnIncreasing size={16} />{ui(`priority.${priority}`)}
                </label>
              ))}
            </div>
          </fieldset>
        </div>
      </section>
      </div>

      <NexusTaskForge draft={value} idPrefix={idPrefix} submitting={submitting}
        onPick={(dueDate) => {
          onChange({ ...value, dueDate });
          if (validationError) setValidationError(undefined);
          if (error) onClearError?.();
        }} />

      <div className="task-creation-form__footer">
      <MlConsentCheckbox checked={value.mlConsentGranted} disabled={submitting}
        onChange={mlConsentGranted => onChange({ ...value, mlConsentGranted })} />

      {displayedError && <p id={errorId} className="task-creation-form__error" role="alert">{displayedError}</p>}

      <div className="task-creation-form__actions">
        <button className="secondary-button" disabled={submitting} onClick={onCancel} type="button">{ui("common.cancel")}        </button>
        <button className="primary-button" disabled={submitting} type="submit">
          {submitting ? ui("feedback.creating") : ui("common.createTask")} <ArrowRight size={16} />
        </button>
      </div>
      </div>
    </form>
  );
}
