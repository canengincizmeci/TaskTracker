import { uiText, useUiText } from "../i18n/uiText";
import { useId, useRef, useState, type FormEvent, type ReactNode, type RefObject } from "react";
import { isAxiosError } from "axios";
import { updateTask } from "../api/taskService";
import { errorMessage } from "../api/errorMessage";
import type { Task } from "../types/task";
import { localCalendarDate } from "../utils/localCalendarDate";
import CharacterCount from "./CharacterCount";
import { normalizeText, validText } from "../validation/text";
import { useModalFocus } from "../hooks/useModalFocus";

export function TaskDialog({ title, children, busy, onClose, opener, fallback }: {
  title: string; children: ReactNode; busy?: boolean; onClose: () => void; opener?: RefObject<HTMLElement | null>;
  fallback?: RefObject<HTMLElement | null>;
}) {
  const ui = useUiText();
  const ref = useRef<HTMLDialogElement>(null);
  const titleId = useId();
  useModalFocus(ref, opener, fallback);
  return <dialog className="tw-dialog" ref={ref} aria-labelledby={titleId}
    onCancel={event => { event.preventDefault(); if (!busy) onClose(); }}>
    <div className="tw-edit-dialog-head"><h2 id={titleId}>{title}</h2>
      <button type="button" className="tw-control tw-icon-button" aria-label={ui("common.closeDialog")} disabled={busy}
        onClick={onClose}><span aria-hidden="true">×</span></button></div>
    {children}
  </dialog>;
}

const fields = ["title", "description", "category", "priority", "dueDate"] as const;
const names = { title: "Title", description: "Description", category: "Category", priority: "Priority", dueDate: "Due date" };
function taskFields(task: Task) {
  return { title: task.title, description: task.description, category: task.category,
    priority: task.priority, dueDate: task.dueDate?.slice(0, 10) ?? "" };
}

export default function TaskEditDialog({ task, onClose, onSaved, refreshTask, opener, descriptionDraft }: {
  descriptionDraft?: string;
  task: Task; onClose: () => void; onSaved: () => Promise<void>; refreshTask: () => Promise<number | undefined>;
  opener: RefObject<HTMLElement | null>;
}) {
  const ui = useUiText();
  const [initial] = useState(() => taskFields(task));
  const [draft, setDraft] = useState(() => descriptionDraft === undefined ? initial : { ...initial, description: descriptionDraft });
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [needsRefresh, setNeedsRefresh] = useState(false);
  const sending = useRef(false);
  const latest = taskFields(task);
  // Preserve fields another editor touched when this draft leaves them alone.
  const changed = fields.filter(key => draft[key] !== initial[key]);
  const conflicts = changed.filter(key => latest[key] !== initial[key] && latest[key] !== draft[key]);

  const save = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!task.canEdit || sending.current || needsRefresh) return;
    const merged = { ...latest };
    for (const key of changed) merged[key] = normalizeText(draft[key]);
    if (!validText(merged.title, "taskTitle") || !validText(merged.description, "taskDescription")) {
      setError(uiText("feedback.taskEditFields")); return;
    }
    if (!validText(merged.category, "taskCategory")) {
      setError(uiText("feedback.categoryLength")); return;
    }
    if (merged.dueDate && merged.dueDate !== latest.dueDate && merged.dueDate < localCalendarDate()) {
      setError(uiText("feedback.dueDate")); return;
    }
    sending.current = true; setBusy(true); setError("");
    try {
      await updateTask({ ...merged, id: task.id, version: task.version, dueDate: merged.dueDate || null });
      await onSaved();
    } catch (reason) {
      if (isAxiosError(reason) && reason.response?.status === 409) {
        setError(uiText("feedback.taskEditStale"));
        try { await refreshTask(); } catch { setNeedsRefresh(true); }
      } else {
        setError(errorMessage(reason, uiText("feedback.taskSaveFailed")));
        void refreshTask().catch(() => undefined);
      }
    } finally { sending.current = false; setBusy(false); }
  };
  const change = (key: typeof fields[number], value: string) => {
    setDraft(previous => ({ ...previous, [key]: value })); setError("");
  };
  return <TaskDialog title={ui("tasks.edit")} busy={busy} onClose={onClose} opener={opener}>
    <form className="tw-edit-form" onSubmit={save}>
      <fieldset disabled={busy || !task.canEdit}>
        <label>{ui("common.title")}<CharacterCount field="taskTitle" value={draft.title}>
          <input required value={draft.title} onChange={e => change("title", e.target.value)} />
        </CharacterCount></label>
        <label>{ui("common.description")}<CharacterCount field="taskDescription" value={draft.description}>
          <textarea required rows={5} value={draft.description} onChange={e => change("description", e.target.value)} />
        </CharacterCount></label>
        <label>{ui("common.category")}<CharacterCount field="taskCategory" value={draft.category}>
          <input required value={draft.category} onChange={e => change("category", e.target.value)} />
        </CharacterCount></label>
        <div className="tw-edit-pair"><label>{ui("common.priority")}<select value={draft.priority} onChange={e => change("priority", e.target.value)}>
          {(["Low", "Medium", "High", "Critical"] as const).map(value => <option key={value} value={value}>{ui(`priority.${value}`)}</option>)}
        </select></label>
          <label>{ui("common.date")}<input type="date" value={draft.dueDate}
            min={draft.dueDate === latest.dueDate && latest.dueDate < localCalendarDate() ? undefined : localCalendarDate()}
            onChange={e => change("dueDate", e.target.value)} /></label></div>
      </fieldset>
      {conflicts.length > 0 && <div className="tw-notice" role="status">{ui("tasks.overwrite")}        <dl>{conflicts.map(key => <div key={key}><dt>{names[key]}</dt><dd>{latest[key] || "None"}</dd></div>)}</dl></div>}
      {!task.canEdit && <p className="tw-notice" role="status">{ui("tasks.readonlyDraft")}</p>}
      {error && <p className="tw-notice tw-notice--error" role="alert">{error}</p>}
      <div className="tw-dialog-actions"><button type="button" className="tw-control" disabled={busy} onClick={onClose}>{ui("common.cancel")}</button>
        {needsRefresh ? <button type="button" className="tw-control" onClick={() => void refreshTask().then(() => setNeedsRefresh(false)).catch(() => setError(uiText("feedback.refreshFailed")))}>{ui("tasks.reloadLatest")}</button> :
          <button type="submit" className="tw-control tw-control--primary" disabled={busy || !changed.length || !task.canEdit}>
            {busy ? ui("common.saving") : conflicts.length ? ui("tasks.saveMyChanges") : ui("subtasks.saveChanges")}</button>}</div>
    </form>
  </TaskDialog>;
}
