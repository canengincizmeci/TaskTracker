import CharacterCount from "../components/CharacterCount";
import { normalizeText, validText } from "../validation/text";
import { formatDate } from "../i18n/format";
import { useLocale, useTranslation } from "../i18n/localeContext";
import { uiText, useUiText } from "../i18n/uiText";
import { isAxiosError } from "axios";
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import type { FormEvent } from "react";
import { Link, useLocation, useParams } from "react-router-dom";
import { CheckCheck, Mail, RadioTower, Settings2, UserPlus, Users } from "lucide-react";
import {
  cancelWorkspaceInvitation,
  changeWorkspaceMemberRole,
  getWorkspace,
  getWorkspaceInvitations,
  inviteWorkspaceMember,
  removeWorkspaceMember,
  renameWorkspace,
} from "../api/workspaceService";
import { errorMessage } from "../api/errorMessage";
import LoadingSpinner from "../components/LoadingSpinner";
import WorkspaceTasksSection from "../components/WorkspaceTasksSection";
import type {
  WorkspaceDetail,
  WorkspaceInvitation,
  WorkspaceMember,
  WorkspaceRole,
} from "../types/workspace";
import "../styles/workspaces.css";


function responseStatus(error: unknown) {
  return isAxiosError(error) ? error.response?.status : undefined;
}

function canRemoveMember(actorRole: WorkspaceRole, memberRole: WorkspaceRole) {
  if (memberRole === "Owner") return false;
  return actorRole === "Owner" || (actorRole === "Admin" && memberRole === "Member");
}

function isPendingAndCurrent(invitation: WorkspaceInvitation) {
  return invitation.status === "Pending" &&
    (!invitation.expiresAt || new Date(invitation.expiresAt).getTime() > Date.now());
}

function invitationDisplayStatus(invitation: WorkspaceInvitation) {
  return invitation.status === "Pending" && invitation.expiresAt &&
    new Date(invitation.expiresAt).getTime() <= Date.now()
    ? "Expired"
    : invitation.status;
}

export default function WorkspaceDetailPage() {
  const ui = useUiText();
  const { language } = useLocale();
  const workspaceText = useTranslation("workspaceFeedback");
  const { workspaceId } = useParams();
  const { hash } = useLocation();
  const parsedWorkspaceId = Number(workspaceId);
  const validWorkspaceId = Number.isSafeInteger(parsedWorkspaceId) && parsedWorkspaceId > 0;
  const [workspace, setWorkspace] = useState<WorkspaceDetail | null>(null);
  const [loading, setLoading] = useState(validWorkspaceId);
  const [failure, setFailure] = useState(validWorkspaceId ? "" : "This workspace address is invalid.");
  const [failureWorkspaceId, setFailureWorkspaceId] = useState(parsedWorkspaceId);
  const workspaceRequestId = useRef(0);
  const [editingName, setEditingName] = useState(false);
  const [workspaceName, setWorkspaceName] = useState("");
  const [renameFailure, setRenameFailure] = useState("");
  const [renameNotice, setRenameNotice] = useState("");
  const renameInProgress = useRef(false);
  const [renaming, setRenaming] = useState(false);

  const [invitations, setInvitations] = useState<WorkspaceInvitation[]>([]);
  const [invitationsLoading, setInvitationsLoading] = useState(false);
  const [invitationFailure, setInvitationFailure] = useState("");
  const [invitationNotice, setInvitationNotice] = useState("");
  const [invitationsWorkspaceId, setInvitationsWorkspaceId] = useState<number | null>(null);
  const invitationsWorkspaceIdRef = useRef<number | null>(null);
  const invitationRequestId = useRef(0);
  const [username, setUsername] = useState("");
  const inviteInProgress = useRef(false);
  const [inviting, setInviting] = useState(false);

  const activeOperations = useRef(new Set<string>());
  const [busyOperations, setBusyOperations] = useState<Set<string>>(new Set());
  const [memberFailure, setMemberFailure] = useState("");
  const [memberNotice, setMemberNotice] = useState("");
  const routeVersion = useRef(0);
  const currentRouteWorkspaceId = useRef(parsedWorkspaceId);

  useLayoutEffect(() => {
    if (currentRouteWorkspaceId.current === parsedWorkspaceId) return;
    currentRouteWorkspaceId.current = parsedWorkspaceId;
    routeVersion.current++;
    workspaceRequestId.current++;
    invitationRequestId.current++;
  }, [parsedWorkspaceId]);

  const invalidateRequests = useCallback(() => {
    workspaceRequestId.current++;
    invitationRequestId.current++;
  }, []);

  const loadWorkspace = useCallback(async (initial = true) => {
    if (!validWorkspaceId) return false;

    const requestedWorkspaceId = parsedWorkspaceId;
    const route = routeVersion.current;
    const isCurrentRoute = () => currentRouteWorkspaceId.current === requestedWorkspaceId &&
      routeVersion.current === route;
    if (!isCurrentRoute()) return false;
    const currentRequest = ++workspaceRequestId.current;
    const isCurrent = () => isCurrentRoute() && currentRequest === workspaceRequestId.current;
    if (initial && isCurrent()) setLoading(true);
    setFailureWorkspaceId(requestedWorkspaceId);
    setFailure("");

    try {
      const data = await getWorkspace(requestedWorkspaceId);
      if (isCurrent()) setWorkspace(data);
      return isCurrent();
    } catch (reason: unknown) {
      if (isCurrent()) {
        const status = responseStatus(reason);
        setFailure(status === 403
          ? uiText("workspaceFeedback.noAccess")
          : status === 404
            ? uiText("workspaceFeedback.notFound")
            : errorMessage(reason, uiText("feedback.workspaceLoad")));
      }
      return false;
    } finally {
      if (initial && isCurrent()) setLoading(false);
    }
  }, [parsedWorkspaceId, validWorkspaceId]);

  const loadInvitations = useCallback(async (initial = true) => {
    if (!validWorkspaceId) return false;

    const requestedWorkspaceId = parsedWorkspaceId;
    const route = routeVersion.current;
    const isCurrentRoute = () => currentRouteWorkspaceId.current === requestedWorkspaceId &&
      routeVersion.current === route;
    if (!isCurrentRoute()) return false;
    const currentRequest = ++invitationRequestId.current;
    const isCurrent = () => isCurrentRoute() && currentRequest === invitationRequestId.current;
    if (initial && isCurrent()) setInvitationsLoading(true);
    const previousWorkspaceId = invitationsWorkspaceIdRef.current;
    invitationsWorkspaceIdRef.current = requestedWorkspaceId;
    setInvitationsWorkspaceId(requestedWorkspaceId);
    setInvitations((current) => previousWorkspaceId === requestedWorkspaceId ? current : []);
    setInvitationFailure("");

    try {
      const data = await getWorkspaceInvitations(requestedWorkspaceId);
      if (isCurrent()) setInvitations(data);
      return isCurrent();
    } catch (reason: unknown) {
      if (isCurrent()) {
        setInvitationFailure(errorMessage(reason, uiText("feedback.workspaceInviteLoad")));
      }
      return false;
    } finally {
      if (initial && isCurrent()) setInvitationsLoading(false);
    }
  }, [parsedWorkspaceId, validWorkspaceId]);

  useEffect(() => {
    const request = window.setTimeout(() => {
      setEditingName(false);
      setWorkspaceName("");
      setRenameFailure("");
      setRenameNotice("");
      renameInProgress.current = false;
      setRenaming(false);
      setInvitations([]);
      invitationsWorkspaceIdRef.current = null;
      setInvitationsWorkspaceId(null);
      setInvitationsLoading(false);
      setInvitationFailure("");
      setInvitationNotice("");
      setUsername("");
      inviteInProgress.current = false;
      setInviting(false);
      activeOperations.current.clear();
      setBusyOperations(new Set());
      setMemberFailure("");
      setMemberNotice("");
      void loadWorkspace();
    }, 0);

    return () => {
      window.clearTimeout(request);
      invalidateRequests();
    };
  }, [invalidateRequests, loadWorkspace]);

  const hasCurrentWorkspace = workspace?.id === parsedWorkspaceId;
  const canManageInvitations = workspace?.currentUserRole === "Owner" ||
    workspace?.currentUserRole === "Admin";
  const canManageWorkspace = canManageInvitations;
  const relay = /^#workspace-relay(?:-(\d+))?$/.exec(hash);
  const relayName = language==="tr" ? "İş akışı" : "Team relay";
  const section = relay ? "relay" : hash === "#workspace-settings" && workspace?.currentUserRole === "Owner" ? "settings"
    : hash === "#workspace-invitations" && canManageInvitations ? "invitations"
    : hash === "#workspace-people" ? "people" : "tasks";
  const currentFailure = failureWorkspaceId === parsedWorkspaceId ? failure : "";
  const invitationsBelongToCurrentWorkspace = invitationsWorkspaceId === parsedWorkspaceId;
  const currentInvitations = invitationsBelongToCurrentWorkspace ? invitations : [];
  const currentPendingInvitations = currentInvitations.filter(isPendingAndCurrent);
  const currentInvitationHistory = currentInvitations.filter((invitation) => !isPendingAndCurrent(invitation));
  const currentInvitationFailure = invitationsBelongToCurrentWorkspace ? invitationFailure : "";
  const currentInvitationsLoading = invitationsLoading || !invitationsBelongToCurrentWorkspace;

  useEffect(() => {
    if (!hasCurrentWorkspace || !canManageInvitations) return;

    const request = window.setTimeout(() => {
      void loadInvitations();
    }, 0);

    return () => window.clearTimeout(request);
  }, [canManageInvitations, hasCurrentWorkspace, loadInvitations]);

  const beginOperation = (key: string) => {
    if (activeOperations.current.has(key)) return false;
    activeOperations.current.add(key);
    setBusyOperations(new Set(activeOperations.current));
    return true;
  };

  const finishOperation = (key: string) => {
    activeOperations.current.delete(key);
    setBusyOperations(new Set(activeOperations.current));
  };

  const beginRename = () => {
    if (!workspace || workspace.currentUserRole !== "Owner") return;
    setWorkspaceName(workspace.name);
    setRenameFailure("");
    setRenameNotice("");
    setEditingName(true);
  };

  const cancelRename = () => {
    if (renaming) return;
    setWorkspaceName(workspace?.name ?? "");
    setRenameFailure("");
    setEditingName(false);
  };

  const handleRename = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!workspace || workspace.currentUserRole !== "Owner" || renameInProgress.current) return;
    const requestedWorkspaceId = parsedWorkspaceId;
    const route = routeVersion.current;
    const isCurrent = () => currentRouteWorkspaceId.current === requestedWorkspaceId &&
      routeVersion.current === route;

    const normalizedName = normalizeText(workspaceName);
    if (!normalizedName) {
      setRenameFailure(ui("feedback.workspaceNameRequired"));
      return;
    }
    if (!validText(normalizedName, "workspaceName")) {
      setRenameFailure(ui("feedback.workspaceNameLength"));
      return;
    }
    if (normalizedName === workspace.name) {
      setRenameFailure("");
      setEditingName(false);
      return;
    }

    renameInProgress.current = true;
    setRenaming(true);
    setRenameFailure("");
    setRenameNotice("");

    try {
      const message = await renameWorkspace(requestedWorkspaceId, normalizedName, workspace.version);
      if (!isCurrent()) return;
      setWorkspace((current) => current?.id === requestedWorkspaceId
        ? { ...current, name: normalizedName }
        : current);
      setEditingName(false);
      const refreshed = await loadWorkspace(false);
      if (!isCurrent()) return;
      if (refreshed) {
        setRenameNotice(message || ui("feedback.workspaceRenamed"));
      } else {
        setRenameFailure(ui("feedback.workspaceRenamedRefreshFailed"));
      }
    } catch (reason: unknown) {
      if (!isCurrent()) return;
      const status = responseStatus(reason);
      const message = errorMessage(reason, uiText("feedback.workspaceRenameFailed"));
      if (status === 409 || status === 403 || status === 404) {
        const refreshed = await loadWorkspace(false);
        if (!isCurrent()) return;
        if (status === 409) {
          setRenameFailure(`${message} ${refreshed
            ? ui("feedback.workspaceLoaded")
            : "Refresh and try again."}`);
        } else {
          setRenameFailure(message);
        }
        setEditingName(false);
      } else {
        setRenameFailure(message);
      }
    } finally {
      if (isCurrent()) {
        renameInProgress.current = false;
        setRenaming(false);
      }
    }
  };

  const handleInvite = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const normalizedUsername = normalizeText(username);
    if (!validText(normalizedUsername, "username") || inviteInProgress.current) return;
    const requestedWorkspaceId = parsedWorkspaceId;
    const route = routeVersion.current;
    const isCurrent = () => currentRouteWorkspaceId.current === requestedWorkspaceId &&
      routeVersion.current === route;

    inviteInProgress.current = true;
    setInviting(true);
    setInvitationFailure("");
    setInvitationNotice("");

    try {
      const invitation = await inviteWorkspaceMember(requestedWorkspaceId, normalizedUsername);
      if (!isCurrent()) return;
      invitationsWorkspaceIdRef.current = requestedWorkspaceId;
      setInvitationsWorkspaceId(requestedWorkspaceId);
      setInvitations((current) => [invitation, ...current]);
      setUsername("");
      setInvitationNotice(workspaceText("inviteCreated", { name: invitation.invitedUserName }));
    } catch (reason: unknown) {
      if (!isCurrent()) return;
      const message = errorMessage(reason, uiText("feedback.workspaceInviteSend"));
      if (responseStatus(reason) === 409) {
        const [workspaceRefreshed, invitationsRefreshed] = await Promise.all([
          loadWorkspace(false),
          loadInvitations(false),
        ]);
        if (!isCurrent()) return;
        setInvitationFailure(`${message} ${workspaceRefreshed && invitationsRefreshed
          ? ui("feedback.workspaceLoaded")
          : "Refresh and try again."}`);
      } else {
        setInvitationFailure(message);
      }
    } finally {
      if (isCurrent()) {
        inviteInProgress.current = false;
        setInviting(false);
      }
    }
  };

  const handleCancelInvitation = async (invitation: WorkspaceInvitation) => {
    if (!window.confirm(workspaceText("cancelInvite", { name: invitation.invitedUserName }))) return;
    const requestedWorkspaceId = parsedWorkspaceId;
    const route = routeVersion.current;
    const isCurrent = () => currentRouteWorkspaceId.current === requestedWorkspaceId &&
      routeVersion.current === route;
    const key = `invitation:${invitation.id}`;
    if (!beginOperation(key)) return;

    setInvitationFailure("");
    setInvitationNotice("");

    try {
      await cancelWorkspaceInvitation(requestedWorkspaceId, invitation.id, invitation.version);
      if (!isCurrent()) return;
      setInvitationNotice(workspaceText("inviteCancelled", { name: invitation.invitedUserName }));
      await loadInvitations(false);
    } catch (reason: unknown) {
      if (!isCurrent()) return;
      const message = errorMessage(reason, uiText("feedback.workspaceCancelInvite"));
      if (responseStatus(reason) === 409) {
        const refreshed = await loadInvitations(false);
        if (!isCurrent()) return;
        setInvitationFailure(`${message} ${ui(refreshed ? "feedback.workspaceInvitesLoaded" : "feedback.refreshAndRetry")}`);
      } else {
        setInvitationFailure(message);
      }
    } finally {
      if (isCurrent()) finishOperation(key);
    }
  };

  const handleRoleChange = async (member: WorkspaceMember) => {
    const nextRole = member.role === "Member" ? "Admin" : "Member";
    const action = nextRole === "Admin" ? "promote" : "demote";
    if (!window.confirm(workspaceText(action === "promote" ? "promote" : "demote", { name: member.userName }))) return;
    const requestedWorkspaceId = parsedWorkspaceId;
    const route = routeVersion.current;
    const isCurrent = () => currentRouteWorkspaceId.current === requestedWorkspaceId &&
      routeVersion.current === route;

    const key = `member:${member.userId}`;
    if (!beginOperation(key)) return;
    setMemberFailure("");
    setMemberNotice("");

    try {
      await changeWorkspaceMemberRole(requestedWorkspaceId, member.userId, nextRole, member.version);
      if (!isCurrent()) return;
      setMemberNotice(`${member.userName} is now ${nextRole}.`);
      await loadWorkspace(false);
    } catch (reason: unknown) {
      if (!isCurrent()) return;
      const message = errorMessage(reason, uiText("feedback.workspaceMemberRole"));
      const stale = responseStatus(reason) === 409;
      if (stale || responseStatus(reason) === 403) {
        const refreshed = await loadWorkspace(false);
        if (!isCurrent()) return;
        setMemberFailure(`${message}${stale
          ? ` ${refreshed ? ui("feedback.workspaceMembersLoaded") : "Refresh and try again."}`
          : ""}`);
      } else {
        setMemberFailure(message);
      }
    } finally {
      if (isCurrent()) finishOperation(key);
    }
  };

  const handleRemoveMember = async (member: WorkspaceMember) => {
    if (!window.confirm(workspaceText("removeMember", { name: member.userName }))) return;
    const requestedWorkspaceId = parsedWorkspaceId;
    const route = routeVersion.current;
    const isCurrent = () => currentRouteWorkspaceId.current === requestedWorkspaceId &&
      routeVersion.current === route;
    const key = `member:${member.userId}`;
    if (!beginOperation(key)) return;
    setMemberFailure("");
    setMemberNotice("");

    try {
      await removeWorkspaceMember(requestedWorkspaceId, member.userId, member.version);
      if (!isCurrent()) return;
      setMemberNotice(workspaceText("removed", { name: member.userName }));
      await loadWorkspace(false);
    } catch (reason: unknown) {
      if (!isCurrent()) return;
      const message = errorMessage(reason,
        ui("feedback.workspaceRemoveMember"));
      const stale = responseStatus(reason) === 409;
      if (stale || responseStatus(reason) === 403) {
        const refreshed = await loadWorkspace(false);
        if (!isCurrent()) return;
        setMemberFailure(`${message}${stale
          ? ` ${refreshed ? ui("feedback.workspaceMembersLoaded") : "Refresh and try again."}`
          : ""}`);
      } else {
        setMemberFailure(message);
      }
    } finally {
      if (isCurrent()) finishOperation(key);
    }
  };

  return (
    <main className="page workspace-page">
      <div className="workspace-shell">
        <Link className="workspace-back-link" to="/workspaces">{ui("workspaces.back")}</Link>

        {!validWorkspaceId ? (
          <div className="workspace-detail-state workspace-state--error" role="alert">
            <h2>{ui("workspaces.unavailable")}</h2>
            <p>{ui("workspaces.badAddress")}</p>
          </div>
        ) : loading || (!currentFailure && !hasCurrentWorkspace) ? (
          <div className="workspace-detail-state"><LoadingSpinner text={ui("workspace.loadingDetail")} /></div>
        ) : currentFailure || !workspace || !hasCurrentWorkspace ? (
          <div className="workspace-detail-state workspace-state--error" role="alert">
            <h2>{ui("workspaces.unavailable")}</h2>
            <p>{currentFailure || ui("workspaceFeedback.notFound")}</p>
            <button className="secondary-button" onClick={() => void loadWorkspace()} type="button">{ui("common.tryAgain")}            </button>
          </div>
        ) : (
          <>
            <header id="workspace-overview" className="workspace-detail-header">
              <div className="workspace-detail-heading">
                <div className="workspace-detail-title"><h1>{workspace.name}</h1></div>
                <div className="workspace-detail-meta" aria-label={ui("workspaces.details")}>
                  <span className={`workspace-role workspace-role--${workspace.currentUserRole.toLowerCase()}`}>
                    {ui(`workspaceFeedback.role${workspace.currentUserRole}`)}</span>
                  <span><Users size={14} /> {ui("common.people")} · {workspace.memberCount}</span>
                  <span>{ui("common.created")} {formatDate(workspace.createdAt, { dateStyle: "medium" }, language)}</span>
                </div>
              </div>
              {canManageInvitations && section !== "invitations" &&
                <Link className="secondary-button" to="#workspace-invitations"><UserPlus size={16} />{ui("workspaces.invite")}</Link>}
            </header>

            <nav className="workspace-local-nav" aria-label={ui("workspaces.tabs")}>
              <Link to="#workspace-tasks" aria-current={section === "tasks" ? "page" : undefined}>
                <CheckCheck size={16} />{ui("common.tasks")}</Link>
              <Link to="#workspace-people" aria-current={section === "people" ? "page" : undefined}>
                <Users size={16} />{ui("common.people")}</Link>
              <Link to="#workspace-relay" aria-current={section === "relay" ? "page" : undefined}>
                <RadioTower size={16}/>{relayName}</Link>
              {canManageInvitations && <Link to="#workspace-invitations" aria-current={section === "invitations" ? "page" : undefined}>
                <Mail size={16} />{ui("common.genericInvites")}{currentPendingInvitations.length > 0 && <b>{currentPendingInvitations.length}</b>}</Link>}
              {workspace.currentUserRole === "Owner" && <Link to="#workspace-settings" aria-current={section === "settings" ? "page" : undefined}>
                <Settings2 size={16} />{ui("common.settings")}</Link>}
            </nav>

            <WorkspaceTasksSection key={workspace.id} workspace={workspace} visible={section === "tasks"}
              relay={section==="relay"} person={relay?.[1] ? Number(relay[1]) : undefined}/>

            <section id="workspace-people" hidden={section !== "people"} className="workspace-product-section workspace-people-section"
              aria-labelledby="workspace-people-title">
              <div className="workspace-section-heading">
                <div>
                  <p className="eyebrow">{ui("common.collaboration")}</p>
                  <h2 id="workspace-people-title">{ui("common.people")}</h2>
                  <p>{canManageWorkspace ? ui("workspaceFeedback.rosterManage") :
                    ui("workspaceFeedback.rosterView")}</p>
                </div>
                <span>{workspace.memberCount} {ui("common.total")}</span>
              </div>
              {memberFailure && <p className="workspace-section-alert" role="alert">{memberFailure}</p>}
              {memberNotice && <p className="workspace-section-notice" role="status">{memberNotice}</p>}
              <div className="workspace-member-list">
                {workspace.members.map((member) => {
                  const memberBusy = busyOperations.has(`member:${member.userId}`);
                  const canChangeRole = workspace.currentUserRole === "Owner" && member.role !== "Owner";
                  const canRemove = canRemoveMember(workspace.currentUserRole, member.role);
                  return (
                    <article className="workspace-member" key={member.userId}>
                      <div className="workspace-member__avatar" aria-hidden="true">
                        {member.userName.trim().charAt(0).toUpperCase() || "?"}
                      </div>
                      <div className="workspace-member__identity">
                        <h3>{member.userName}</h3><p>{ui("common.joined")} {formatDate(member.joinedAt, { dateStyle: "medium" }, language)}</p>
                      </div>
                      <div className="workspace-member__controls">
                        <Link className="crew-link" to={"#workspace-relay-"+member.userId}
                          aria-label={relayName+" · "+member.userName}><RadioTower size={14}/>{relayName}</Link>
                        <span className={`workspace-role workspace-role--${member.role.toLowerCase()}`}>{ui(`workspaceFeedback.role${member.role}`)}</span>
                        {(canChangeRole || canRemove) && (
                          <div className="workspace-row-actions">
                            {canChangeRole && <button className="workspace-text-button" disabled={memberBusy}
                              onClick={() => void handleRoleChange(member)} type="button">
                              {member.role === "Member" ? ui("workspaceFeedback.makeAdmin") : ui("workspaceFeedback.makeMember")}
                            </button>}
                            {canRemove && <button className="workspace-text-button workspace-text-button--danger"
                              disabled={memberBusy} onClick={() => void handleRemoveMember(member)} type="button">
                              {memberBusy ? ui("workspaceFeedback.working") : ui("workspaceFeedback.removeMember")}
                            </button>}
                          </div>
                        )}
                      </div>
                    </article>
                  );
                })}
              </div>

            </section>
              {canManageInvitations && (
                <section id="workspace-invitations" className="workspace-people-invitations"
                  hidden={section !== "invitations"}
                  aria-labelledby="workspace-management-invitations-title">
                  <div className="workspace-management-section__heading">
                    <div><h3 id="workspace-management-invitations-title">{ui("workspaces.inviteMembers")}</h3>
                      <p>{ui("workspaces.inviteHint")}</p></div>
                    {!currentInvitationsLoading && !currentInvitationFailure &&
                      <span>{currentPendingInvitations.length} {ui("inbox.waitingCount")}</span>}
                  </div>
                  <form className="workspace-invite-form" onSubmit={handleInvite}>
                    <label htmlFor="workspace-invite-username">{ui("auth.username")}</label>
                    <div>
                      <CharacterCount field="username" value={username}><input id="workspace-invite-username" value={username}
                        onChange={(event) => {
                          setUsername(event.target.value);
                          if (currentInvitationFailure) setInvitationFailure("");
                        }} placeholder={ui("auth.username")} disabled={inviting} required /></CharacterCount>
                      <button className="primary-button" disabled={!validText(username, "username") || inviting} type="submit">
                        {inviting ? ui("auth.resending") : ui("workspaces.invite")}
                      </button>
                    </div>
                  </form>
                  {currentInvitationFailure && <p className="workspace-section-alert"
                    role="alert">{currentInvitationFailure}</p>}
                  {invitationNotice && <p className="workspace-section-notice" role="status">{invitationNotice}</p>}
                  {currentInvitationsLoading ? (
                    <div className="workspace-compact-state"><LoadingSpinner text={ui("inbox.loadingInvites")} /></div>
                  ) : currentInvitationFailure && currentInvitations.length === 0 ? (
                    <div className="workspace-compact-state"><button className="secondary-button"
                      onClick={() => void loadInvitations()} type="button">{ui("common.tryAgain")}</button></div>
                  ) : currentInvitations.length === 0 ? (
                    <div className="workspace-empty-row"><strong>{ui("inbox.emptyInvites")}</strong>
                      <span>{ui("workspaces.inviteEmpty")}</span></div>
                  ) : (
                    <div className="workspace-invitation-groups">
                      {[
                        { label: "Pending", items: currentPendingInvitations, history: false },
                        { label: "History", items: currentInvitationHistory, history: true },
                      ].filter((group) => group.items.length > 0).map((group) => (
                        <section className={`workspace-invitation-group${group.history ? " workspace-invitation-group--history" : ""}`}
                          aria-labelledby={`workspace-management-invitation-group-${group.label.toLowerCase()}`}
                          key={group.label}>
                          <h4 id={`workspace-management-invitation-group-${group.label.toLowerCase()}`}>{ui(group.history ? "inbox.inviteHistory" : "inbox.pendingInvites")}</h4>
                          <div className="workspace-invitation-list">
                            {group.items.map((invitation) => {
                              const cancelBusy = busyOperations.has(`invitation:${invitation.id}`);
                              const canCancel = isPendingAndCurrent(invitation);
                              const displayStatus = invitationDisplayStatus(invitation);
                              return (
                                <article className="workspace-invitation-row" key={invitation.id}>
                                  <div><div className="workspace-invitation-row__title">
                                    <h5>{invitation.invitedUserName}</h5>
                                    <span className={`workspace-invitation-status workspace-invitation-status--${displayStatus.toLowerCase()}`}>
                                      {ui(`invitation.${displayStatus}`)}</span>
                                  </div><p>{ui("workspaces.invited")} {formatDate(invitation.createdAt, { dateStyle: "medium" }, language)}</p>
                                    {invitation.expiresAt && <p>{ui("inbox.expires")} {formatDate(invitation.expiresAt, { dateStyle: "medium" }, language)}</p>}</div>
                                  {canCancel && <button className="secondary-button" disabled={cancelBusy}
                                    onClick={() => void handleCancelInvitation(invitation)} type="button">
                                    {cancelBusy ? ui("workspaceFeedback.cancelling") : ui("workspaceFeedback.cancelInvite")}
                                  </button>}
                                </article>
                              );
                            })}
                          </div>
                        </section>
                      ))}
                    </div>
                  )}
                </section>
              )}
            {workspace.currentUserRole === "Owner" && (
              <section id="workspace-settings" hidden={section !== "settings"} className="workspace-product-section workspace-settings-section"
                aria-labelledby="workspace-settings-title">
                <div className="workspace-section-heading">
                  <div><p className="eyebrow">{ui("workspaces.ownerControls")}</p>
                    <h2 id="workspace-settings-title">{ui("common.settings")}</h2>
                    <p>{ui("workspaces.manageDetails")}</p></div>
                </div>
                <div className="workspace-settings-row" aria-labelledby="workspace-name-title">
                  <div><h3 id="workspace-name-title">{ui("workspaces.name")}</h3>
                    <p>{ui("workspaces.nameHint")}</p></div>
                  {!editingName && <button className="secondary-button" onClick={beginRename}
                    type="button">{ui("workspaces.rename")}</button>}
                </div>
                {editingName && (
                  <form className="workspace-rename-form" onSubmit={handleRename}>
                    <label htmlFor="workspace-rename-name">{ui("workspaces.name")}</label>
                    <CharacterCount field="workspaceName" value={workspaceName}><input id="workspace-rename-name" autoFocus disabled={renaming}
                      onChange={(event) => {
                        setWorkspaceName(event.target.value);
                        if (renameFailure) setRenameFailure("");
                      }} value={workspaceName} /></CharacterCount>
                    <div className="workspace-rename-actions">
                      <button className="primary-button" disabled={renaming || !validText(workspaceName, "workspaceName")}
                        type="submit">{renaming ? ui("workspaceFeedback.saving") : ui("workspaceFeedback.saveName")}</button>
                      <button className="secondary-button" disabled={renaming} onClick={cancelRename}
                        type="button">{ui("common.cancel")}</button>
                    </div>
                  </form>
                )}
                {renameFailure && <p className="workspace-rename-message workspace-rename-message--error"
                  role="alert">{renameFailure}</p>}
                {renameNotice && <p className="workspace-rename-message" role="status">{renameNotice}</p>}
              </section>
            )}
          </>
        )}
      </div>
    </main>
  );
}
