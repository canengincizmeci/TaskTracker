import CharacterCount from "./CharacterCount";
import { validText } from "../validation/text";
import { invitationPermissionLabel, invitationStatusLabel } from "../utils/invitationDisplay";
import { formatDate } from "../i18n/format";
import { useLocale, useTranslation } from "../i18n/localeContext";
import { useUiText, type UiKey } from "../i18n/uiText";
import type { ReactNode } from "react";
import { Link } from "react-router-dom";
import { invitationStatus as invitationState } from "../hooks/useInvitationDeadline";
import type { Participant, OutgoingInvitation } from "../api/taskCollaborationService";
import type { Task } from "../types/task";
import type { TaskPermission } from "../types/taskPermission";
import type { WorkspaceMember } from "../types/workspace";

export type People = { members: WorkspaceMember[]; participants: Participant[]; invitations: OutgoingInvitation[] };
const levels = ["View", "Edit"] as const;
type GrantLevel = typeof levels[number];
export type InvitationDraft = { username: string; permission: GrantLevel; message: string };
const descriptions: Record<GrantLevel, UiKey> = {
  View: "peopleAccess.viewHint",
  Edit: "peopleAccess.editHint",
};

function accessKey(permission?: TaskPermission | null): UiKey {
  return permission === "Manage" ? "peopleAccess.legacyManage" : invitationPermissionLabel(permission);
}

export function Avatar({ name }: { name: string }) {
  return <span className="tw-person-avatar" aria-hidden="true">{Array.from(name.trim())[0]?.toUpperCase() || "·"}</span>;
}

function Identity({ name, detail }: { name: string; detail: string }) {
  return <><Avatar name={name} /><span className="tw-person-text"><strong>{name}</strong><small>{detail}</small></span></>;
}

function PersonGroup({ title, children }: { title: string; children: ReactNode }) {
  return <section className="tw-person-group"><h3>{title}</h3>{children}</section>;
}

function InvitationRow({ item, cancel }: { item: OutgoingInvitation; cancel?: () => void }) {
  const ui = useUiText();
  const t = useTranslation("peopleAccess");
  const { language } = useLocale();
  const time = item.respondedAt ?? item.createdAt;
  return <div className="tw-invitation-row">
    <div className="tw-person-row"><Identity name={item.invitedUserName}
      detail={t("invitation", { permission: ui(accessKey(item.permission)), status: ui(invitationStatusLabel(invitationState(item))) })} />
      {cancel && <button className="tw-person-link" onClick={cancel} type="button">{ui("collaboration.cancelInvite")}</button>}
    </div>
    <small className="tw-invitation-time"><time dateTime={time}>{formatDate(time, { dateStyle: "medium", timeStyle: "short" }, language)}</time></small>
    {item.message && <p><strong>{ui("inbox.invitation")}</strong> {item.message}</p>}
    {item.responseMessage && <p><strong>{ui("collaboration.reply")}</strong> {item.responseMessage}</p>}
  </div>;
}

export function AssigneePicker({ task, people, query, onQuery, assign, unassign, upgrade, invite, guidedUserId }:
  { task: Task; people: People; query: string; onQuery: (query: string) => void;
    assign: (id: number, name: string) => void; unassign: () => void;
    upgrade: (participant: Participant) => void; invite?: () => void; guidedUserId: number | null }) {
  const ui = useUiText();
  const t = useTranslation("peopleAccess");
  const search = query.trim().toLocaleLowerCase();
  const matches = (name: string) => name.toLocaleLowerCase().includes(search);
  const workspace = task.workspaceId != null;
  const available = workspace ? people.members : [
    { userId: task.ownerId, userName: task.ownerUserName },
    ...people.participants.filter(p => p.permission === "Edit" || p.permission === "Manage"),
  ];
  const eligible = available.filter(p => p.userId === task.assigneeUserId || matches(p.userName))
    .sort((first, second) => Number(second.userId === task.assigneeUserId) - Number(first.userId === task.assigneeUserId));
  const viewOnly = people.participants.filter(p => p.permission === "View" && matches(p.userName));
  const pending = people.invitations.filter(i => invitationState(i) === "Pending" && matches(i.invitedUserName));
  return <>
    <p className="tw-people-muted">{task.assigneeUserId == null ? t("ownerHandles", { name: task.ownerUserName })
      : t("currentAssignee", { name: task.assigneeUserName ?? task.ownerUserName })}</p>
    <label className="tw-people-search"><svg aria-hidden="true" viewBox="0 0 24 24"><circle cx="10.5" cy="10.5" r="6.5"/><path d="m16 16 4 4"/></svg>
      <input aria-label={ui("collaboration.searchPeople")} placeholder={ui("collaboration.searchHint")} type="search" value={query} onChange={e => onQuery(e.target.value)} /></label>
    {eligible.length > 0 && <PersonGroup title={workspace ? ui("peopleAccess.activeMembers") : ui("peopleAccess.eligible")}>
      {eligible.map(p => <button key={p.userId} type="button" className="tw-person-row tw-person-choice" data-assignee-id={p.userId}
        disabled={p.userId === task.assigneeUserId} onClick={() => assign(p.userId, p.userName)}>
        <Identity name={p.userName} detail={p.userId === task.ownerId ? ui("peopleAccess.owner") : workspace ? ui("peopleAccess.member") : ui("peopleAccess.collaborator")} />
        {p.userId === task.assigneeUserId ? <span className="tw-person-badge">{ui("collaboration.assigned")}</span>
          : p.userId === guidedUserId && <span className="tw-person-badge">{ui("collaboration.assignNow")}</span>}
      </button>)}
    </PersonGroup>}
    {viewOnly.length > 0 && <PersonGroup title={ui("collaboration.needsEdit")}>
      {viewOnly.map(p => <div key={p.userId} className="tw-person-row">
        <Identity name={p.userName} detail={ui("peopleAccess.viewAccess")} />
        <button className="tw-person-link" type="button" aria-label={t("grantEdit", { name: p.userName })} onClick={() => upgrade(p)}>{ui("collaboration.grantEdit")}</button>
      </div>)}
    </PersonGroup>}
    {pending.length > 0 && <PersonGroup title={ui("collaboration.waiting")}>
      {pending.map(i => <div key={i.id} className="tw-person-row"><Identity name={i.invitedUserName}
        detail={t("assignAfterAcceptance", { permission: ui(accessKey(i.permission)) })} /></div>)}
    </PersonGroup>}
    {!eligible.length && !viewOnly.length && !pending.length && <p className="tw-people-muted">{ui("collaboration.noMatch")}</p>}
    {(invite || task.assigneeUserId != null) && <div className="tw-people-footer">
      {invite && <button type="button" className="tw-person-link" onClick={invite}>{ui("collaboration.inviteNew")}</button>}
      {task.assigneeUserId != null && <button type="button" className="tw-person-link tw-person-link--muted" onClick={unassign}>{ui("collaboration.clearAssignee")}</button>}
    </div>}
  </>;
}

export function ShareRoster({ task, people, invite, manage, cancel }: {
  task: Task; people: People; invite?: () => void; manage?: (person: Participant) => void;
  cancel: (invitation: OutgoingInvitation) => void;
}) {
  const ui = useUiText();
  const t = useTranslation("peopleAccess");
  const workspace = task.workspaceId != null;
  const pending = people.invitations.filter(i => invitationState(i) === "Pending");
  const history = people.invitations.filter(i => invitationState(i) !== "Pending");
  const roles = (userId: number, detail: string) => [detail, userId === task.assigneeUserId && ui("peopleAccess.assignee"),
    userId === task.ownerId && task.assigneeUserId == null && ui("peopleAccess.handlesWork")].filter(Boolean).join(" · ");
  return <>
    <div className="tw-people-intro">
      <p>{workspace ? ui("peopleAccess.workspaceAccess") :
        ui("peopleAccess.taskAccess")}</p>
      {invite && <button className="tw-person-primary" type="button" onClick={invite}>{ui("collaboration.inviteSomeone")}</button>}
    </div>
    <PersonGroup title={ui("collaboration.peopleAccess")}>
      {(!workspace || people.members.some(member => member.userId === task.ownerId)) &&
        <div className="tw-person-row"><Identity name={task.ownerUserName} detail={roles(task.ownerId, ui("peopleAccess.owner"))} /></div>}
      {workspace ? people.members.filter(m => m.userId !== task.ownerId).map(m =>
        <div className="tw-person-row" key={m.userId}><Identity name={m.userName} detail={roles(m.userId, ui(`peopleAccess.workspaceRole${m.role}`))} /></div>
      ) : people.participants.map(p =>
        <div className="tw-person-row" key={p.userId}><Identity name={p.userName}
          detail={roles(p.userId, p.permission ? t("level", { permission: ui(accessKey(p.permission)) }) : ui("peopleAccess.unavailable"))} />
          {manage && <button type="button" className="tw-person-link"
            aria-label={t("manage", { name: p.userName })} onClick={() => manage(p)}>{ui("collaboration.manage")}</button>}
        </div>)}
    </PersonGroup>
    {workspace && <div className="tw-people-footer"><Link className="tw-person-link" to={`/workspaces/${task.workspaceId}`}>{ui("collaboration.workspaceMembers")}</Link></div>}
    {pending.length > 0 && <PersonGroup title={ui("inbox.pendingInvites")}>{pending.map(i =>
      <InvitationRow key={i.id} item={i} cancel={i.canCancel ? () => cancel(i) : undefined} />)}</PersonGroup>}
    {history.length > 0 && <details className="tw-invite-history"><summary>{ui("inbox.inviteHistory")} <span>{history.length}</span></summary>
      {history.map(i => <InvitationRow key={i.id} item={i} />)}</details>}
  </>;
}

export function InviteForm({ draft, setDraft, send }: { draft: InvitationDraft;
  setDraft: (draft: InvitationDraft) => void; send: () => void }) {
  const ui = useUiText();
  const valid = validText(draft.username, "username") && validText(draft.message, "invitationNote");
  return <form className="tw-people-form" onSubmit={e => { e.preventDefault(); if (valid) send(); }}>
    <p className="tw-people-muted">{ui("collaboration.accessStarts")}</p>
    <label>{ui("collaboration.username")}<CharacterCount field="username" value={draft.username}>
      <input type="text" value={draft.username} required autoComplete="off"
        placeholder={ui("collaboration.enterUsername")} onChange={e => setDraft({ ...draft, username: e.target.value })} />
    </CharacterCount></label>
    <fieldset className="tw-person-levels"><legend>{ui("collaboration.access")}</legend><div>{levels.map(level =>
      <label key={level}><input type="radio" name="invite-level" checked={level === draft.permission}
        onChange={() => setDraft({ ...draft, permission: level })} /><span>{ui(`permission.${level}`)}</span></label>)}</div>
      <p>{ui(descriptions[draft.permission])}</p></fieldset>
    <label>{ui("common.message")} <small>{ui("common.optional")}</small><CharacterCount field="invitationNote" value={draft.message}>
      <textarea rows={3} value={draft.message} placeholder={ui("collaboration.helpHint")} onChange={e => setDraft({ ...draft, message: e.target.value })} />
    </CharacterCount></label>
    <button type="submit" className="tw-person-primary" disabled={!valid}>{ui("inbox.send")}</button>
  </form>;
}

export function EditAccess({ task, person, change, remove }: { task: Task; person: Participant;
  change: (level: TaskPermission) => void; remove: () => void }) {
  const ui = useUiText();
  const reviewing = task.status === "InReview";
  return <><div className="tw-person-row"><Identity name={person.userName} detail={person.isAssignee ? ui("peopleAccess.assignee") : ui("peopleAccess.collaborator")} /></div>
    {person.permission === "Manage" && <p className="tw-people-muted">{ui("collaboration.legacy")}</p>}
    <PersonGroup title={ui("collaboration.access")}>{levels.map(level => <button key={level} className="tw-person-row tw-person-choice"
      type="button" disabled={person.permission === level || (reviewing && person.isAssignee && level === "View")}
      onClick={() => change(level)}><span className="tw-person-text"><strong>{ui(`permission.${level}`)}</strong><small>{ui(descriptions[level])}</small></span>
      {person.permission === level && <span className="tw-person-badge">{ui("collaboration.current")}</span>}</button>)}</PersonGroup>
    {reviewing ? <p className="tw-people-muted">{ui("collaboration.removeAfterReview")}</p> :
      <div className="tw-people-footer"><button type="button" className="tw-person-link tw-person-link--danger" onClick={remove}>{ui("collaboration.remove")}</button></div>}
  </>;
}
