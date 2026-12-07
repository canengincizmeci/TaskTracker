import CharacterCount from "../components/CharacterCount";
import { normalizeText, validText } from "../validation/text";
import { formatDate } from "../i18n/format";
import { useLocale, useTranslation } from "../i18n/localeContext";
import { uiText, useUiText } from "../i18n/uiText";
import { isAxiosError } from "axios";
import { useCallback, useEffect, useRef, useState } from "react";
import type { FormEvent } from "react";
import { Link, useNavigate } from "react-router-dom";
import {
  acceptWorkspaceInvitation,
  createWorkspace,
  getMyWorkspaceInvitations,
  getMyWorkspaces,
  rejectWorkspaceInvitation,
} from "../api/workspaceService";
import { errorMessage } from "../api/errorMessage";
import { trackFeatureOpened, trackFeatureUsed } from "../analytics/productAnalytics";
import LoadingSpinner from "../components/LoadingSpinner";
import type { WorkspaceInvitation, WorkspaceListItem } from "../types/workspace";
import "../styles/workspaces.css";


function isConflict(error: unknown) {
  return isAxiosError(error) && error.response?.status === 409;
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

export default function WorkspacesPage() {
  const ui = useUiText();
  const { language } = useLocale();
  const workspaceText = useTranslation("workspaceFeedback");
  const navigate = useNavigate();
  const [workspaces, setWorkspaces] = useState<WorkspaceListItem[]>([]);
  const [loading, setLoading] = useState(true);
  const [loadFailure, setLoadFailure] = useState("");
  const [name, setName] = useState("");
  const [creating, setCreating] = useState(false);
  const [createFailure, setCreateFailure] = useState("");
  const [createOpen, setCreateOpen] = useState(false);
  const workspaceRequestId = useRef(0);
  const createInProgress = useRef(false);

  const [invitations, setInvitations] = useState<WorkspaceInvitation[]>([]);
  const [invitationsLoading, setInvitationsLoading] = useState(true);
  const [invitationFailure, setInvitationFailure] = useState("");
  const [invitationNotice, setInvitationNotice] = useState("");
  const [invitationsOpen, setInvitationsOpen] = useState(false);
  const invitationRequestId = useRef(0);
  const activeInvitationRequests = useRef(new Set<number>());
  const [busyInvitationIds, setBusyInvitationIds] = useState<Set<number>>(new Set());

  const invalidateRequests = useCallback(() => {
    workspaceRequestId.current++;
    invitationRequestId.current++;
  }, []);

  const loadWorkspaces = useCallback(async (initial = true) => {
    const currentRequest = ++workspaceRequestId.current;
    if (initial) setLoading(true);
    setLoadFailure("");

    try {
      const data = await getMyWorkspaces();
      if (currentRequest === workspaceRequestId.current) setWorkspaces(data);
      return true;
    } catch (reason: unknown) {
      if (currentRequest === workspaceRequestId.current) {
        setLoadFailure(errorMessage(reason, uiText("feedback.workspacesLoad")));
      }
      return false;
    } finally {
      if (initial && currentRequest === workspaceRequestId.current) setLoading(false);
    }
  }, []);

  const loadInvitations = useCallback(async (initial = true) => {
    const currentRequest = ++invitationRequestId.current;
    if (initial) setInvitationsLoading(true);
    setInvitationFailure("");

    try {
      const data = await getMyWorkspaceInvitations();
      if (currentRequest === invitationRequestId.current) setInvitations(data);
      return true;
    } catch (reason: unknown) {
      if (currentRequest === invitationRequestId.current) {
        setInvitationFailure(errorMessage(reason, uiText("feedback.workspaceOwnInvites")));
      }
      return false;
    } finally {
      if (initial && currentRequest === invitationRequestId.current) setInvitationsLoading(false);
    }
  }, []);

  useEffect(() => {
    trackFeatureOpened("workspaces");
    const request = window.setTimeout(() => {
      void Promise.all([loadWorkspaces(), loadInvitations()]);
    }, 0);

    return () => {
      window.clearTimeout(request);
      invalidateRequests();
    };
  }, [invalidateRequests, loadInvitations, loadWorkspaces]);

  const handleCreate = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const normalizedName = normalizeText(name);

    if (!validText(normalizedName, "workspaceName") || createInProgress.current) return;

    createInProgress.current = true;
    setCreating(true);
    setCreateFailure("");

    try {
      const workspace = await createWorkspace(normalizedName);
      trackFeatureUsed("workspace_create");
      navigate(`/workspaces/${workspace.id}`);
    } catch (reason: unknown) {
      setCreateFailure(errorMessage(reason, uiText("feedback.workspaceCreateFailed")));
      createInProgress.current = false;
      setCreating(false);
    }
  };

  const respondToInvitation = async (invitation: WorkspaceInvitation, accept: boolean) => {
    if (activeInvitationRequests.current.has(invitation.id)) return;

    activeInvitationRequests.current.add(invitation.id);
    setBusyInvitationIds(new Set(activeInvitationRequests.current));
    setInvitationFailure("");
    setInvitationNotice("");

    try {
      await (accept
        ? acceptWorkspaceInvitation(invitation.id, invitation.version)
        : rejectWorkspaceInvitation(invitation.id, invitation.version));
      setInvitations((current) => current.filter((item) => item.id !== invitation.id));
      setInvitationNotice(accept
        ? workspaceText("joined", { name: invitation.workspaceName })
        : workspaceText("rejected", { name: invitation.workspaceName }));
      if (accept) await loadWorkspaces(false);
    } catch (reason: unknown) {
      const message = errorMessage(reason, uiText("feedback.workspaceInviteUpdate"));
      if (isConflict(reason)) {
        const refreshed = await loadInvitations(false);
        setInvitationFailure(`${message} ${ui(refreshed ? "feedback.workspaceInvitesLoaded" : "feedback.refreshAndRetry")}`);
      } else {
        setInvitationFailure(message);
      }
    } finally {
      activeInvitationRequests.current.delete(invitation.id);
      setBusyInvitationIds(new Set(activeInvitationRequests.current));
    }
  };

  const pendingInvitations = invitations.filter(isPendingAndCurrent);
  const invitationHistory = invitations.filter((invitation) => !isPendingAndCurrent(invitation));
  const pendingInvitationCount = pendingInvitations.length;

  return (
    <main className="page workspace-page">
      <div className="workspace-shell">
        <header className="workspace-header">
          <div>
            <p className="eyebrow">{ui("workspaces.shared")}</p>
            <h1>{ui("nav.workspaces")}</h1>
            <p>{ui("workspaces.listHint")}</p>
          </div>
          <button className="primary-button" type="button" aria-expanded={createOpen}
            aria-controls="create-workspace-panel" onClick={() => setCreateOpen((current) => !current)}>
            {createOpen ? "Close" : "Create workspace"}
          </button>
        </header>

        <section id="create-workspace-panel" className="workspace-compose-panel"
          aria-labelledby="create-workspace-title" hidden={!createOpen}>
          <div>
            <p className="eyebrow">{ui("workspaces.new")}</p>
            <h2 id="create-workspace-title">{ui("workspaces.create")}</h2>
            <p>{ui("workspaces.createHint")}</p>
          </div>
          <form className="workspace-create-form" onSubmit={handleCreate}>
            <label htmlFor="workspace-name">{ui("workspaces.name")}</label>
            <div>
              <CharacterCount field="workspaceName" value={name}><input id="workspace-name" value={name}
                onChange={(event) => {
                  setName(event.target.value);
                  if (createFailure) setCreateFailure("");
                }}
                placeholder={ui("workspaces.example")} disabled={creating} required /></CharacterCount>
              <button className="primary-button" disabled={!validText(name, "workspaceName") || creating} type="submit">
                {creating ? ui("feedback.creating") : ui("workspaces.create")}
              </button>
            </div>
            <p>{ui("workspaces.ownerInfo")}</p>
            {createFailure && <p className="workspace-inline-error" role="alert">{createFailure}</p>}
          </form>
        </section>

        <section className="workspace-collection" aria-labelledby="your-workspaces-title">
          <div className="workspace-section-heading">
            <div>
              <p className="eyebrow">{ui("workspaces.spaces")}</p>
              <h2 id="your-workspaces-title">{ui("workspaces.yours")}</h2>
            </div>
            {!loading && !loadFailure && <span>{workspaces.length} {ui("common.total")}</span>}
          </div>

          {loading ? (
            <div className="workspace-state"><LoadingSpinner text={ui("workspace.loadingList")} /></div>
          ) : loadFailure ? (
            <div className="workspace-state workspace-state--error" role="alert">
              <h3>{ui("workspaces.loadFailed")}</h3>
              <p>{loadFailure}</p>
              <button className="secondary-button" onClick={() => void loadWorkspaces()} type="button">{ui("common.tryAgain")}              </button>
            </div>
          ) : workspaces.length === 0 ? (
            <div className="workspace-state">
              <div className="workspace-state__icon" aria-hidden="true">W</div>
              <h3>{ui("workspaces.empty")}</h3>
              <p>{ui("workspaces.first")}</p>
            </div>
          ) : (
            <div className="workspace-grid">
              {workspaces.map((workspace) => (
                <Link className="workspace-card" key={workspace.id} to={`/workspaces/${workspace.id}`}>
                  <div className="workspace-card__top">
                    <span className={`workspace-role workspace-role--${workspace.role.toLowerCase()}`}>{ui(`workspaceFeedback.role${workspace.role}`)}</span>
                    <span className="workspace-card__open">{ui("common.open")} <span aria-hidden="true">→</span></span>
                  </div>
                  <h3>{workspace.name}</h3>
                  <p>{ui("common.created")} {formatDate(workspace.createdAt, { dateStyle: "medium" }, language)}</p>
                </Link>
              ))}
            </div>
          )}
        </section>

        <section className="workspace-invitations-summary"
          aria-labelledby="workspace-invitations-title">
          <div className="workspace-disclosure-heading">
            <div>
              <p className="eyebrow">{ui("common.genericInvites")}</p>
              <h2 id="workspace-invitations-title">{ui("workspaces.incoming")}</h2>
              <p>{invitationsLoading ? ui("workspaceFeedback.checkingInvites") : invitationFailure
                ? ui("workspaceFeedback.cannotLoadInvites")
                : pendingInvitationCount === 0 ? ui("workspaceFeedback.noInvites")
                  : workspaceText(new Intl.PluralRules(language).select(pendingInvitationCount) === "one" ? "waitingOne" : "waitingOther", { count: pendingInvitationCount })}</p>
            </div>
            <button className="secondary-button" type="button" aria-expanded={invitationsOpen}
              aria-controls="workspace-invitations-panel"
              onClick={() => setInvitationsOpen((current) => !current)}>
              {invitationsOpen ? "Hide" : "View invitations"}
            </button>
          </div>

          <div id="workspace-invitations-panel" className="workspace-disclosure-content"
            hidden={!invitationsOpen}>
            {invitationFailure && <p className="workspace-section-alert" role="alert">{invitationFailure}</p>}
            {invitationNotice && <p className="workspace-section-notice" role="status">{invitationNotice}</p>}

            {invitationsLoading ? (
              <div className="workspace-compact-state"><LoadingSpinner text={ui("inbox.loadingInvites")} /></div>
            ) : invitationFailure && invitations.length === 0 ? (
              <div className="workspace-compact-state">
                <button className="secondary-button" onClick={() => void loadInvitations()} type="button">{ui("common.tryAgain")}                </button>
              </div>
            ) : invitations.length === 0 ? (
              <div className="workspace-empty-row">
                <strong>{ui("inbox.emptyInvites")}</strong>
                <span>{ui("workspaces.invitationsHint")}</span>
              </div>
            ) : (
              <div className="workspace-invitation-groups">
                {[
                  { label: "Pending", items: pendingInvitations, history: false },
                  { label: "History", items: invitationHistory, history: true },
                ].filter((group) => group.items.length > 0).map((group) => (
                  <section className={`workspace-invitation-group${group.history ? " workspace-invitation-group--history" : ""}`}
                    aria-labelledby={`workspace-invitation-group-${group.label.toLowerCase()}`} key={group.label}>
                    <h3 id={`workspace-invitation-group-${group.label.toLowerCase()}`}>{group.label}</h3>
                    <div className="workspace-invitation-list">
                      {group.items.map((invitation) => {
                        const busy = busyInvitationIds.has(invitation.id);
                        const canRespond = isPendingAndCurrent(invitation);
                        const displayStatus = invitationDisplayStatus(invitation);
                        return (
                          <article className="workspace-invitation-row" key={invitation.id}>
                            <div>
                              <div className="workspace-invitation-row__title">
                                <h4>{invitation.workspaceName}</h4>
                                <span className={`workspace-invitation-status workspace-invitation-status--${displayStatus.toLowerCase()}`}>
                                  {displayStatus}
                                </span>
                              </div>
                              <p>{ui("inbox.invitedBy")} {invitation.invitedByUserName} · {formatDate(invitation.createdAt, { dateStyle: "medium" }, language)}</p>
                              {invitation.expiresAt && <p>{ui("inbox.expires")} {formatDate(invitation.expiresAt, { dateStyle: "medium" }, language)}</p>}
                            </div>
                            {canRespond && (
                              <div className="workspace-row-actions">
                                <button className="primary-button" disabled={busy}
                                  onClick={() => void respondToInvitation(invitation, true)} type="button">
                                  {busy ? ui("workspaceFeedback.working") : ui("inbox.accept")}
                                </button>
                                <button className="secondary-button" disabled={busy}
                                  onClick={() => void respondToInvitation(invitation, false)} type="button">{ui("inbox.reject")}                                </button>
                              </div>
                            )}
                          </article>
                        );
                      })}
                    </div>
                  </section>
                ))}
              </div>
            )}
          </div>
        </section>
      </div>
    </main>
  );
}
