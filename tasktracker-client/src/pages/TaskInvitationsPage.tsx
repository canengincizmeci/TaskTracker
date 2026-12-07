import { useLocale, useTranslation } from "../i18n/localeContext";
import { formatDate } from "../i18n/format";
import { uiText, useUiText } from "../i18n/uiText";
import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { Link, useLocation, useNavigate } from "react-router-dom";
import {
  acceptTaskInvitation,
  getMyPendingInvitations,
  rejectTaskInvitation,
} from "../api/taskInvitationService";
import { errorMessage as getErrorMessage } from "../api/errorMessage";
import { useAuth } from "../context/AuthContext";
import { invitationPermissionLabel, invitationStatusLabel } from "../utils/invitationDisplay";
import type { TaskInvitation } from "../types/taskInvitation";
import InboxLocalNav from "../components/InboxLocalNav";
import { invitationStatus, useInvitationDeadline } from "../hooks/useInvitationDeadline";


function isActionableInvitation(invitation: TaskInvitation) {
  return invitationStatus(invitation).toLowerCase() === "pending" &&
    (invitation.canAccept || invitation.canReject);
}

function Invitations({ canUseInvitationActions }: { canUseInvitationActions: boolean }) {
  const ui = useUiText();
  const { language } = useLocale();
  const t = useTranslation("invitations");
  const navigate = useNavigate();
  const location = useLocation();
  const heading = useRef<HTMLHeadingElement>(null);
  const restoreFocus = useRef<{ id: number; opener: HTMLButtonElement }>(null);
  const [invitations, setInvitations] = useState<TaskInvitation[]>([]);
  const [loading, setLoading] = useState(true);
  const [errorMessage, setErrorMessage] = useState("");
  const [reload, setReload] = useState(0);
  const mounted = useRef(false);
  useInvitationDeadline(invitations, () => setReload(n => n + 1));

  useEffect(() => {
    let cancelled = false;
    mounted.current = true;
    getMyPendingInvitations().then((data) => {
      if (!cancelled) setInvitations(data);
    }).catch((error: unknown) => {
      if (!cancelled) setErrorMessage(getErrorMessage(error, uiText("feedback.invitationsLoad")));
    }).finally(() => {
      if (!cancelled) setLoading(false);
    });
    return () => { cancelled = true; mounted.current = false; };
  }, [reload]);

  useEffect(() => {
    if (location.state?.focusInvitations) heading.current?.focus();
  }, [location.state]);

  useLayoutEffect(() => {
    const returnFocus = restoreFocus.current;
    if (!returnFocus || invitations.some(item => item.id === returnFocus.id)) return;
    restoreFocus.current = null;
    if (document.activeElement === document.body || document.activeElement === returnFocus.opener) {
      heading.current?.focus();
    }
  }, [invitations]);

  const activeRequests = useRef(new Set<number>());
  const [busyIds, setBusyIds] = useState<Set<number>>(new Set());

  const respond = async (id: number, accept: boolean, opener: HTMLButtonElement) => {
    if (activeRequests.current.has(id)) return;
    const invite = invitations.find(item => item.id === id);
    if (!invite || !canUseInvitationActions || !isActionableInvitation(invite) || !(accept ? invite.canAccept : invite.canReject)) {
      setReload(n => n + 1); return;
    }
    activeRequests.current.add(id);
    setBusyIds(new Set(activeRequests.current));
    setErrorMessage("");
    try {
      await (accept ? acceptTaskInvitation(id) : rejectTaskInvitation(id));
      if (!mounted.current) return;
      if (!accept) restoreFocus.current = { id, opener };
      setInvitations((current) => current.filter((item) => item.id !== id));
      if (accept && invite.taskRequestId !== null) navigate(`/tasks/task-detail/${invite.taskRequestId}`);
    } catch (error: unknown) {
      if (mounted.current) {
        setErrorMessage(getErrorMessage(error, ui("invitation.responseUnconfirmed")));
        setReload(n => n + 1);
      }
    } finally {
      activeRequests.current.delete(id);
      if (mounted.current) setBusyIds(new Set(activeRequests.current));
    }
  };

  const pendingInvitations = invitations.filter(isActionableInvitation);

  return (
    <main className="page public-page inbox-page">
      <div className="inbox-shell">
        <header className="inbox-header">
          <div><p className="eyebrow">{ui("inbox.heading")}</p><h1 ref={heading} tabIndex={-1}>{ui("inbox.invites")}</h1>
            <p>{ui("inbox.reviewRequests")}</p></div>
          <div role="status" aria-atomic="true">
            {!loading && !errorMessage && <span className="inbox-count">
              {t(new Intl.PluralRules(language).select(pendingInvitations.length) === "one" ? "pendingOne" : "pendingOther",
                { count: pendingInvitations.length })}
            </span>}
          </div>
        </header>

        <InboxLocalNav />

        {errorMessage && <div role="alert" className="inbox-alert">{errorMessage}{" "}
          <button type="button" className="tw-inline-action" onClick={() => {
            setErrorMessage(""); setLoading(true); setReload(n => n + 1);
          }}>{ui("inbox.reloadInvites")}</button></div>}
        {loading ? <div className="inbox-state" role="status">{ui("inbox.loadingInvites")}</div> :
          invitations.length === 0 ? (
            !errorMessage && <div className="inbox-state"><strong>{ui("inbox.emptyInvites")}</strong>
              <span>{ui("inbox.inviteFuture")}</span></div>
          ) : (
            <section className="inbox-section" aria-labelledby="task-invitations-pending">
              <div className="inbox-section__heading"><div>
                <p className="eyebrow">{ui("inbox.action")}</p>
                <h2 id="task-invitations-pending">{ui("common.pending")}</h2>
                <p>{ui("inbox.waiting")}</p>
              </div><span>{invitations.length}</span></div>

              <ol className="inbox-list">
                    {invitations.map((invitation) => {
                      const status = invitationStatus(invitation);
                      const busy = busyIds.has(invitation.id);
                      const actionable = canUseInvitationActions && isActionableInvitation(invitation);
                      const title = invitation.taskTitle ?? ui("inbox.taskInvitation");
                      return <li className="inbox-row inbox-invitation-row" key={invitation.id}>
                        <div className="inbox-row__marker" aria-hidden="true" />
                        <div className="inbox-row__content">
                          <div className="inbox-row__title-line"><h3>{title}</h3>
                            <span className={`inbox-status inbox-status--${status.toLowerCase()}`}>{ui(invitationStatusLabel(status))}</span></div>
                          {invitation.unavailableReason && <p className="inbox-row__warning" role="alert">
                            {invitation.unavailableReason}</p>}
                          <div className="inbox-row__meta">
                            {invitation.inviterUserName && <span>{t("from", { name: invitation.inviterUserName })}</span>}
                            <span>{invitation.permission ? t("permission", { permission: ui(invitationPermissionLabel(invitation.permission)) })
                              : ui(invitationPermissionLabel(invitation.permission))}</span>
                            <time dateTime={invitation.createdAt}>{formatDate(invitation.createdAt, { dateStyle: "medium", timeStyle: "short" }, language)}</time>
                          </div>
                          {invitation.message && <p className="invitation-note-preview">{invitation.message}</p>}
                        </div>
                        {canUseInvitationActions && <div className="inbox-row__actions">
                          {actionable && !invitation.message && invitation.canAccept && <button className="primary-button" disabled={busy} type="button"
                            aria-label={t("accept", { title })}
                            onClick={event => void respond(invitation.id, true, event.currentTarget)}>{ui("inbox.accept")}</button>}
                          {actionable && !invitation.message && invitation.canReject && <button className="secondary-button" disabled={busy} type="button"
                            aria-label={t("reject", { title })}
                            onClick={event => void respond(invitation.id, false, event.currentTarget)}>{ui("inbox.reject")}</button>}
                          <Link className={invitation.message ? "primary-button" : "secondary-button"} to={`/tasks/invitations/${invitation.id}`}
                            aria-label={t(actionable ? "reply" : "view", { title })}>{actionable ? ui("inbox.reviewReply") : ui("common.details")}</Link>
                        </div>}
                      </li>;
                    })}
              </ol>
            </section>
          )}
      </div>
    </main>
  );
}

export default function TaskInvitationsPage() {
  const { token, user } = useAuth();
  return <Invitations key={token} canUseInvitationActions={user?.role === "User" || user?.role === "Admin"} />;
}
