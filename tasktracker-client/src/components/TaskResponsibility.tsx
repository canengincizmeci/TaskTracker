import { translate, useTranslation } from "../i18n/localeContext";
import { documentLanguage } from "../i18n/language";
import { uiText, useUiText } from "../i18n/uiText";
import { useEffect, useRef, useState, type RefObject } from "react";
import { createPortal } from "react-dom";
import { useLocation, useSearchParams } from "react-router-dom";
import { isAxiosError } from "axios";
import { useInvitationDeadline } from "../hooks/useInvitationDeadline";
import { useModalFocus } from "../hooks/useModalFocus";
import { assignTask, taskAction } from "../api/taskService";
import { cancelInvitation, getOutgoingInvitations, getParticipants, removeParticipant, updateParticipantPermission,
  type Participant } from "../api/taskCollaborationService";
import { inviteToTask } from "../api/taskInvitationService";
import { getWorkspaceMembers } from "../api/workspaceService";
import { errorMessage } from "../api/errorMessage";
import { useAuth } from "../context/AuthContext";
import { useTaskConversation } from "../hooks/useTaskConversation";
import type { Task } from "../types/task";
import { AssigneePicker, Avatar, EditAccess, InviteForm, ShareRoster, type InvitationDraft, type People } from "./TaskPeopleViews";
import "../styles/task-people.css";

type Mode = "assignee" | "share" | "invite";
type Props = { task: Task; onChanged: () => Promise<number | undefined>; disabled?: boolean };
type Command = { run: () => Promise<unknown>; message: string; after?: () => void };
type Confirmation = { version: number; rosterRevision: number; label: string; explanation: string; command: Command };
const emptyDraft: InvitationDraft = { username: "", permission: "View", message: "" };

function PeopleDialog({ task, onChanged, disabled, mode, canInvite, canManageAccess, navigate, draft, setDraft, opener, fallback }: Props & {
  mode: Mode; canInvite: boolean; canManageAccess: boolean; navigate: (mode: Mode | null) => void;
  draft: InvitationDraft; setDraft: (draft: InvitationDraft) => void;
  opener: RefObject<HTMLElement | null>;
  fallback: RefObject<HTMLElement | null>;
}) {
  const ui = useUiText();
  const peopleText = useTranslation("peopleDialog");
  const dialog = useRef<HTMLDialogElement>(null);
  const lock = useRef(false);
  const done = useRef<HTMLButtonElement>(null);
  const focusDone = useRef(false);
  const mounted = useRef(false);
  const [busy, setBusy] = useState(false);
  const [query, setQuery] = useState("");
  const [editing, setEditing] = useState<number | null>(null);
  const [confirm, setConfirm] = useState<Confirmation | null>(null);
  const [notice, setNotice] = useState("");
  const [failure, setFailure] = useState("");
  const [guidedUserId, setGuidedUserId] = useState<number | null>(null);
  const [needsRefresh, setNeedsRefresh] = useState(false);
  const [epoch, setEpoch] = useState(0);
  const [snapshot, setSnapshot] = useState<{ key: string; data?: People; error?: string }>();
  const { rosterRevision, liveError } = useTaskConversation();
  const [inviteReturn, setInviteReturn] = useState<"share" | "assignee">("share");
  const key = [task.id, task.version, task.workspaceId, canManageAccess, epoch, rosterRevision].join("/");
  const people = snapshot?.data;
  const stale = mode !== "invite" && snapshot?.key !== key;
  useInvitationDeadline(people?.invitations ?? [], () => setEpoch(current => current + 1));
  const loadError = snapshot?.key === key ? snapshot.error : undefined;
  const participant = people?.participants.find(p => p.userId === editing);
  const confirmation = confirm?.version === task.version && confirm.rosterRevision === rosterRevision ? confirm : null;
  const editingAccess = mode === "share" && editing != null && canManageAccess;
  const focusState = confirmation ? "confirm" : editingAccess ? "edit" : mode;
  const ready = mode === "invite" || Boolean(people || loadError);
  const close = () => { if (!lock.current) navigate(null); };

  useModalFocus(dialog, opener, fallback);
  useEffect(() => {
    mounted.current = true;
    return () => { mounted.current = false; };
  }, []);

  useEffect(() => {
    if (!ready) return;
    const target = dialog.current?.querySelector<HTMLElement>(
      focusState === "assignee" ? 'input[type="search"]' : focusState === "invite" ? 'input[type="text"]' : "h2");
    target?.focus({ preventScroll: true });
  }, [focusState, ready]);

  useEffect(() => {
    if (stale || mode !== "assignee" || guidedUserId === null || confirmation) return;
    dialog.current?.querySelector<HTMLElement>(`button[data-assignee-id="${guidedUserId}"]:not(:disabled)`)?.focus({ preventScroll: true });
  }, [confirmation, guidedUserId, mode, stale]);
  useEffect(() => {
    if (!busy && focusDone.current) {
      focusDone.current = false;
      done.current?.focus({ preventScroll: true });
    }
  }, [busy]);

  useEffect(() => {
    if (mode === "invite") return;
    let active = true;
    const request = task.workspaceId != null
      ? getWorkspaceMembers(task.workspaceId).then(members => ({ members, participants: [], invitations: [] }))
      : Promise.all([getParticipants(task.id), canManageAccess ? getOutgoingInvitations(task.id) : Promise.resolve([])])
        .then(([participants, invitations]) => ({ participants, invitations, members: [] }));
    request.then(data => { if (active) setSnapshot({ key, data }); })
      .catch((reason: unknown) => { if (active) setSnapshot(previous => ({
        key, data: previous?.data, error: errorMessage(reason, uiText("feedback.peopleLoad")),
      })); });
    return () => { active = false; };
  }, [canManageAccess, key, mode, task.id, task.workspaceId]);

  const refresh = async () => {
    try {
      const version = await onChanged();
      if (version === undefined) {
        if (mounted.current) setNeedsRefresh(true);
        return false;
      }
      if (mounted.current) {
        if (version === task.version) setEpoch(current => current + 1);
        setNeedsRefresh(false);
      }
      return true;
    } catch {
      if (mounted.current) setNeedsRefresh(true);
      return false;
    }
  };
  const execute = async (command: Command) => {
    if (lock.current || disabled || needsRefresh || stale || (loadError && mode !== "invite")) return;
    lock.current = true; setBusy(true); setNotice(""); setFailure(""); setConfirm(null);
    try {
      await command.run();
      const synced = await refresh();
      if (!mounted.current) return;
      if (synced) { setNotice(command.message); command.after?.(); }
      else setNotice(command.message);
    } catch (reason: unknown) {
      if (!mounted.current) return;
      const status = isAxiosError(reason) ? reason.response?.status : undefined;
      const message = errorMessage(reason, uiText("feedback.peopleSaveFailed"));
      setFailure(status === 409 ? translate(documentLanguage(), "workflowFeedback", "peopleConflict", { detail: message }) : message);
      if (status === 400 || status === 403 || status === 409) await refresh();
    } finally { lock.current = false; if (mounted.current) setBusy(false); }
  };
  const ask = (label: string, explanation: string, command: Command) => {
    setNotice(""); setFailure(""); setConfirm({ label, explanation, command, version: task.version, rosterRevision });
  };
  const switchMode = (next: Mode) => {
    setConfirm(null); setEditing(null); setNotice(""); setFailure(""); navigate(next);
  };
  const willReset = task.status === "InProgress";
  const assign = (userId: number | null, name?: string) => {
    setGuidedUserId(null);
    const message = userId == null ? uiText("feedback.assigneeCleared") : name ? translate(documentLanguage(), "workflowFeedback", "assigned", { name }) : uiText("feedback.assigneeAssigned");
    const command: Command = {
      run: () => userId == null ? taskAction(task.id, "unassign", task.version) : assignTask(task.id, userId, task.version),
      message,
      after: () => { focusDone.current = true; },
    };
    if (willReset || userId == null) ask(ui(userId == null ? "peopleDialog.clear" : "peopleDialog.change"),
      userId == null ? peopleText(willReset ? "clearReset" : "clear")
        : peopleText("assignReset", { name: name ?? task.ownerUserName }), command);
    else void execute(command);
  };
  const upgrade = (p: Participant) => ask(ui("peopleDialog.grant"), translate(documentLanguage(), "workflowFeedback", "grantEdit", { name: p.userName }),
    { run: () => updateParticipantPermission(task.id, p.userId, "Edit", task.version),
      message: translate(documentLanguage(), "workflowFeedback", "editGranted", { name: p.userName }), after: () => setGuidedUserId(p.userId) });
  const invite = (from: "share" | "assignee") => {
    setInviteReturn(from);
    switchMode("invite");
  };
  const title = confirmation?.label ?? (editingAccess ? ui("peopleDialog.manageTitle") : mode === "assignee" ? ui("peopleDialog.chooseTitle") :
    mode === "invite" ? ui("peopleDialog.inviteTitle") : ui("peopleDialog.rosterTitle"));

  return createPortal(<dialog ref={dialog} aria-labelledby="tw-people-title" className="tw-people-dialog"
    onCancel={e => { e.preventDefault(); close(); }} onClick={e => {
      if (e.target === dialog.current) {
        const r = dialog.current.getBoundingClientRect();
        if (e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom) close();
      }
    }}>
    <header className="tw-dialog-head"><div><small title={task.title}>{task.title}</small>
      <h2 id="tw-people-title" tabIndex={-1}>{title}</h2></div>
      <button className="tw-dialog-close" type="button" aria-label={ui("collaboration.closePeople")} disabled={busy} onClick={close}>
        <svg aria-hidden="true" viewBox="0 0 24 24"><path d="m6 6 12 12M18 6 6 18"/></svg>
      </button></header>
    <div className="tw-people-body">
      {notice && <p role="status" className="tw-people-notice">{notice}</p>}
      {failure && <p role="alert" className="tw-people-error">{failure}</p>}
      {confirm && !confirmation && <p role="alert" className="tw-people-error">{ui("people.stale")}</p>}
      {liveError && mode !== "invite" && <p className="tw-people-muted">{liveError}{" "}
        <button type="button" className="tw-person-link" disabled={busy} onClick={() => void refresh()}>{ui("collaboration.refreshPeople")}</button></p>}
      {needsRefresh && <div className="tw-people-error" role="alert">{ui("people.refreshFailed")} <button className="tw-person-link"
        type="button" disabled={busy} onClick={() => void refresh()}>{ui("collaboration.refreshDetails")}</button></div>}
      {busy ? <p role="status" className="tw-people-muted">{ui("people.saving")}</p> :
        stale && people && <p role="status" className="tw-people-muted">{ui("collaboration.updating")}</p>}
      {loadError && mode !== "invite" && <div role="alert" className="tw-people-error">{loadError} <button type="button"
        className="tw-person-link" onClick={() => setEpoch(n => n + 1)}>{ui("common.tryAgain")}</button></div>}
      <fieldset className="tw-people-controls" aria-label={title} disabled={busy || disabled || needsRefresh || stale || (!!loadError && mode !== "invite")}>
      {confirmation ? <div className="tw-people-confirm"><p>{confirmation.explanation}</p>
        <div className="tw-confirm-actions"><button type="button" className="tw-person-link" onClick={() => setConfirm(null)}>{ui("common.back")}</button>
          <button type="button" className="tw-person-primary" onClick={() => void execute(confirmation.command)}>{confirmation.label}</button>
        </div></div> : mode === "invite" ? <>
        <button className="tw-person-link tw-person-back" type="button" onClick={() => switchMode(inviteReturn)}>
          {inviteReturn === "assignee" ? ui("peopleDialog.backAssignee") : ui("people.back")}</button>
        <InviteForm draft={draft} setDraft={next => { setDraft(next); setFailure(""); setNotice(""); }} send={() => {
          const name = draft.username.trim();
          void execute({ run: async () => { await inviteToTask(task.id, name, draft.permission, draft.message); setDraft(emptyDraft); },
            message: translate(documentLanguage(), "workflowFeedback", "inviteCreated", { name }), after: () => {
              if (inviteReturn === "assignee") setQuery(name);
              navigate(inviteReturn);
            } });
        }} /></> : !people ? !loadError && <p role="status" className="tw-people-muted">{ui("collaboration.loadingPeople")}</p>
        : mode === "assignee" ? <AssigneePicker task={task} people={people} query={query} onQuery={setQuery}
          assign={assign} unassign={() => assign(null)} upgrade={upgrade} guidedUserId={guidedUserId}
          invite={canInvite ? () => invite("assignee") : undefined} />
        : editingAccess && participant ? <>
          <button className="tw-person-link tw-person-back" type="button" onClick={() => { setEditing(null); setFailure(""); setNotice(""); }}>{ui("people.back")}</button>
          <EditAccess task={task} person={participant} change={level => {
            const command: Command = { run: () => updateParticipantPermission(task.id, participant.userId, level, task.version),
              message: translate(documentLanguage(), "workflowFeedback", "accessChanged", { name: participant.userName, permission: uiText(`permission.${level}`) }), after: () => setEditing(null) };
            if (participant.isAssignee && level === "View") ask(ui("peopleDialog.reduce"),
              peopleText(willReset ? "reduceReset" : "reduce", { name: participant.userName }), command);
            else void execute(command);
          }} remove={() => ask(ui("peopleDialog.remove"), peopleText(participant.isAssignee
            ? willReset ? "removeReset" : "removeAssignment" : "remove", { name: participant.userName }), {
            run: () => removeParticipant(task.id, participant.userId, task.version), message: uiText("feedback.collaboratorRemoved"), after: () => setEditing(null),
          })} /></> : <ShareRoster task={task} people={people} invite={canInvite ? () => invite("share") : undefined}
          manage={canManageAccess ? p => { setNotice(""); setFailure(""); setEditing(p.userId); } : undefined} cancel={i => ask(ui("peopleDialog.cancelInvite"),
            peopleText("cancelInvite", { name: i.invitedUserName }), {
              run: () => cancelInvitation(i.id, task.version), message: uiText("feedback.invitationCancelled"),
            })} />}
      </fieldset>
      {mode === "assignee" && <div className="tw-people-footer"><button ref={done} type="button" className="tw-person-link"
        disabled={busy} onClick={close}>{ui("common.done")}</button></div>}
    </div>
  </dialog>, document.body);
}

export default function TaskResponsibility({ task, onChanged, disabled = false }: Props) {
  const ui = useUiText();
  const peopleText = useTranslation("peopleDialog");
  const [params, setParams] = useSearchParams();
  const { hash } = useLocation();
  const { user } = useAuth();
  const trigger = useRef<HTMLElement>(null);
  const shareTrigger = useRef<HTMLButtonElement>(null);
  const opener = useRef<HTMLElement>(null);
  const [draft, setDraft] = useState<InvitationDraft>(emptyDraft);
  const requested = params.get("people");
  const canInspect = task.canViewParticipants === true;
  const manage = task.isOwner === true && task.workspaceId == null && (user?.role === "User" || user?.role === "Admin");
  const canInvite = manage && task.canShare === true && task.activity && !["Completed", "Cancelled"].includes(task.status);
  const canAssign = user?.role === "User" && task.canManageResponsibility === true && ["Pending", "InProgress"].includes(task.status);
  const mode = !canInspect ? null : requested === "assignee" && canAssign ? "assignee" :
    requested === "invite" && canInvite ? "invite" : ["invite", "share", "assignee"].includes(requested ?? "") ? "share" : null;
  const assigneeName = task.assigneeUserName ?? task.ownerUserName;
  const responsibility = task.assigneeUserId == null ? ui("peopleDialog.separateAssignment")
    : task.assigneeUserId === task.ownerId ? ui("peopleDialog.ownerAssigned") : null;
  const navigate = (next: Mode | null) => {
    setParams(previous => {
      const updated = new URLSearchParams(previous);
      if (next) updated.set("people", next); else updated.delete("people");
      return updated;
    }, { replace: true, preventScrollReset: true });
  };
  useEffect(() => { if (hash === "#task-responsibility") trigger.current?.focus(); }, [hash]);
  const property = <><span className="tw-assignee-label">{ui("common.assignee")}</span><Avatar name={assigneeName} />
    <strong title={assigneeName}>{assigneeName}</strong>{responsibility && <small>{responsibility}</small>}
    {task.isOwner && task.status === "InReview" && <small>{ui("collaboration.locked")}</small>}</>;
  return <>
    {canAssign ? <button type="button" ref={node => { trigger.current = node; }} className="tw-assignee" id="task-responsibility"
      aria-haspopup="dialog" aria-expanded={mode === "assignee"} disabled={disabled}
      aria-label={responsibility ? peopleText("changeAssigneeWithRole", { name: assigneeName, role: responsibility })
        : peopleText("changeAssignee", { name: assigneeName })}
      onClick={event => { opener.current = event.currentTarget; navigate("assignee"); }}>{property}<svg aria-hidden="true" viewBox="0 0 24 24"><path d="m7 10 5 5 5-5"/></svg></button>
      : <span ref={node => { trigger.current = node; }} className="tw-assignee" id="task-responsibility" tabIndex={-1}>{property}</span>}
    {canInspect && <button ref={shareTrigger} type="button" className="tw-people-trigger" disabled={disabled} aria-haspopup="dialog"
      aria-expanded={mode === "share" || mode === "invite"} onClick={event => { opener.current = event.currentTarget; navigate("share"); }}>
      <svg aria-hidden="true" viewBox="0 0 24 24"><circle cx="9" cy="8" r="3"/><path d="M3 20v-2a6 6 0 0 1 12 0v2M18 8v6m-3-3h6"/></svg>
      {canInvite ? ui("peopleDialog.share") : ui("common.people")}</button>}
    {mode && <PeopleDialog key={task.id} task={task} mode={mode} canInvite={canInvite} canManageAccess={manage}
      draft={draft} setDraft={setDraft} navigate={navigate} onChanged={onChanged} disabled={disabled} opener={opener} fallback={shareTrigger} />}
  </>;
}
