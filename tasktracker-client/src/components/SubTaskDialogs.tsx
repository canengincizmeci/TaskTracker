import { useUiText } from "../i18n/uiText";
import CharacterCount from "./CharacterCount";
import { normalizeText, validText } from "../validation/text";
import { useEffect, useState, type RefObject } from "react";
import { getParticipants } from "../api/taskCollaborationService";
import { getWorkspaceMembers } from "../api/workspaceService";
import type { Task } from "../types/task";
import { subTaskPriorities, type SubTask, type SubTaskFields } from "../types/subTask";
import { localCalendarDate } from "../utils/localCalendarDate";
import SubTaskAssigneePicker, { type AssigneeCandidate } from "./SubTaskAssigneePicker";
import { TaskDialog } from "./TaskEditDialog";

export type SubTaskDialogState = {
  busy: boolean;
  blocked: boolean;
  error: string;
  onClose: () => void;
  opener: RefObject<HTMLElement | null>;
  fallback: RefObject<HTMLElement | null>;
};

function Actions({ state, label, allowed = true, danger = false }: {
  state: SubTaskDialogState; label: string; allowed?: boolean; danger?: boolean;
}) {
  const ui = useUiText();
  return <>
    {state.error && <p role="alert" className="tw-notice tw-notice--error">{state.error}</p>}
    <div className="tw-dialog-actions">
      <button type="button" className="tw-control" disabled={state.busy} onClick={state.onClose}>{ui("common.back")}</button>
      <button type="submit" className={`tw-control tw-control--${danger ? "danger" : "primary"}`}
        disabled={state.busy || state.blocked || !allowed}>{state.busy ? ui("common.saving") : label}</button>
    </div>
  </>;
}

export function SubTaskFieldsDialog({ item, state, onSave, assignment, seed }: {
  seed?: SubTaskFields;
  item?: SubTask; state: SubTaskDialogState; onSave: (fields: SubTaskFields, assigneeUserId?: number | number[]) => void;
  assignment?: { task: Task; revision: string };
}) {
  const ui = useUiText();
  const [fields, setFields] = useState<SubTaskFields>(() => ({
    title: item?.title ?? seed?.title ?? "", description: item?.description ?? seed?.description ?? "",
    priority: item?.priority ?? seed?.priority ?? "Medium", dueDate: item?.dueDate ?? seed?.dueDate ?? null,
  }));
  const set = <K extends keyof SubTaskFields>(key: K, value: SubTaskFields[K]) =>
    setFields(current => ({ ...current, [key]: value }));
  const today = localCalendarDate();
  const [selected, setSelected] = useState<AssigneeCandidate[]>([]);
  const { candidates, retry } = useEligibleAssignees(assignment?.task, assignment?.revision ?? "");
  const validChoice = selected.every(person => candidates?.some(candidate => candidate.userId === person.userId));
  const oldDate = fields.dueDate === item?.dueDate && fields.dueDate != null && fields.dueDate < today;
  const valid = Boolean(validChoice && validText(fields.title, "subTaskTitle") && validText(fields.description, "subTaskDescription") &&
    (!fields.dueDate || oldDate || fields.dueDate >= today));
  return <TaskDialog title={item ? ui("subtasks.edit") : ui("subtasks.create")} {...state}>
    <form className="tw-edit-form" onSubmit={event => {
      event.preventDefault();
      if (!state.busy && !state.blocked && valid)
        onSave({ ...fields, title: normalizeText(fields.title), description: normalizeText(fields.description) },
          selected.length > 1 ? selected.map(person => person.userId) : selected[0]?.userId);
    }}>
      <fieldset disabled={state.busy}>
        <label>{ui("common.title")}<CharacterCount field="subTaskTitle" value={fields.title}>
          <input required autoFocus value={fields.title} onChange={event => set("title", event.target.value)} />
        </CharacterCount></label>
        <label>{ui("common.description")}<CharacterCount field="subTaskDescription" value={fields.description}>
          <textarea required rows={4} value={fields.description} onChange={event => set("description", event.target.value)} />
        </CharacterCount></label>
        <div className="tw-edit-pair">
          <label>{ui("common.priority")}<select value={fields.priority} onChange={event => {
            const value = subTaskPriorities.find(priority => priority === event.target.value);
            if (value) set("priority", value);
          }}>{subTaskPriorities.map(value => <option key={value} value={value}>{ui(`priority.${value}`)}</option>)}</select></label>
          <label>{ui("common.date")}<input type="date" min={oldDate ? undefined : today} value={fields.dueDate ?? ""}
            onChange={event => set("dueDate", event.target.value || null)} /></label>
        </div>
        {assignment && <SubTaskAssigneePicker candidates={candidates} selected={selected} onChange={setSelected}
          ownerId={assignment.task.ownerId} workspace={assignment.task.workspaceId != null} retry={retry} />}
      </fieldset>
      <Actions state={state} label={item ? ui("subtasks.saveChanges") : ui("subtasks.create")} allowed={valid} />
    </form>
  </TaskDialog>;
}

function useEligibleAssignees(task: Task | undefined, revision: string) {
  const [attempt, retry] = useState(0);
  const [roster, setRoster] = useState<{ key: string; candidates: AssigneeCandidate[] | null }>();
  const id = task?.id;
  const workspaceId = task?.workspaceId;
  const ownerId = task?.ownerId;
  const ownerUserName = task?.ownerUserName;
  const key = `${revision}:${attempt}`;
  useEffect(() => {
    if (id == null || ownerId == null || ownerUserName == null) return;
    let active = true;
    const query = workspaceId != null ? getWorkspaceMembers(workspaceId) : getParticipants(id).then(participants => [
      { userId: ownerId, userName: ownerUserName },
      ...participants.filter(person => person.userId !== ownerId && (person.permission === "Edit" || person.permission === "Manage")),
    ]);
    query.then(candidates => { if (active) setRoster({ key, candidates }); })
      .catch(() => { if (active) setRoster({ key, candidates: null }); });
    return () => { active = false; };
  }, [id, key, ownerId, ownerUserName, workspaceId]);
  const candidates = roster?.key === key ? roster.candidates : undefined;
  return { candidates, retry: () => retry(value => value + 1) };
}

export function SubTaskParticipantsDialog({ task, item, state, revision, onSave }: {
  task: Task; item: SubTask; state: SubTaskDialogState; revision: string;
  onSave: (ids: number[], reason: string) => void;
}) {
  const ui = useUiText();
  const legacy = item.participants == null;
  const [initial] = useState<AssigneeCandidate[]>(() => item.participants ??
    (item.assigneeUserId == null ? [] : [{ userId: item.assigneeUserId, userName: item.assigneeUserName ?? "Current assignee" }]));
  const [selected, setSelected] = useState(initial);
  const [reason, setReason] = useState("");
  const personalTaskVersion = task.workspaceId == null ? task.version : "";
  const { candidates, retry } = useEligibleAssignees(task, `${revision}:${personalTaskVersion}`);
  const ids = selected.map(person => person.userId);
  const removing = initial.some(person => !ids.includes(person.userId));
  const changed = removing || selected.length !== initial.length;
  const valid = Boolean(candidates && changed &&
    ids.every(id => candidates.some(person => person.userId === id)) && (!removing || validText(reason, "removalReason", true)));
  const title = legacy ? (initial.length ? "Change subtask assignee" : "Assign subtask") : "Manage subtask assignees";
  const label = legacy ? (ids.length ? "Save assignment" : "Unassign subtask") : "Save assignments";
  return <TaskDialog title={title} {...state}>
    <form className="tw-edit-form" onSubmit={event => {
      event.preventDefault();
      if (valid && !state.busy && !state.blocked) onSave(ids, removing ? normalizeText(reason) : "");
    }}>
      <fieldset disabled={state.busy}>
        <SubTaskAssigneePicker candidates={candidates} selected={selected} onChange={setSelected}
          ownerId={task.ownerId} workspace={task.workspaceId != null} retry={retry} limit={legacy ? 1 : 20} />
        {removing && <label>{ui("subtasks.removalReason")}<CharacterCount field="removalReason" value={reason}>
          <textarea required rows={3} value={reason} onChange={event => setReason(event.target.value)} />
        </CharacterCount></label>}
      </fieldset>
      {legacy && item.status === "InProgress" && <p className="st-muted">{ui("subtasks.assignmentReset")}</p>}
      <Actions state={state} label={label} allowed={valid} />
    </form>
  </TaskDialog>;
}

export function SubTaskConfirmation({ state, title, explanation, label, danger, onConfirm }: {
  state: SubTaskDialogState; title: string; explanation: string; label: string; danger?: boolean; onConfirm: () => void;
}) {
  return <TaskDialog title={title} {...state}>
    <form onSubmit={event => {
      event.preventDefault();
      if (!state.busy && !state.blocked) onConfirm();
    }}>
      <p>{explanation}</p>
      <Actions state={state} label={label} danger={danger} />
    </form>
  </TaskDialog>;
}
