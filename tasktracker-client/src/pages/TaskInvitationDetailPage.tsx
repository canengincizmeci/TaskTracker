import { useLocale, useTranslation } from "../i18n/localeContext";
import CharacterCount from "../components/CharacterCount";
import { validText } from "../validation/text";
import { formatDate } from "../i18n/format";
import { uiText, useUiText, type UiKey } from "../i18n/uiText";
import { useCallback, useEffect, useRef, useState } from "react";
import { Link, useNavigate, useParams } from "react-router-dom";
import toast from "react-hot-toast";
import { respondToTaskInvitation, getTaskInvitation } from "../api/taskInvitationService";
import { errorMessage } from "../api/errorMessage";
import { useAuth } from "../context/AuthContext";
import { invitationPermissionLabel, invitationStatusLabel } from "../utils/invitationDisplay";
import type { TaskInvitation } from "../types/taskInvitation";
import InboxLocalNav from "../components/InboxLocalNav";
import MlConsentCheckbox from "../components/MlConsentCheckbox";
import { invitationStatus, useInvitationDeadline } from "../hooks/useInvitationDeadline";


function statusKey(status: string) {
  return status.toLowerCase().replaceAll(" ", "-");
}

function statusMessage(status: string): UiKey {
  switch (status.toLowerCase()) {
    case "pending": return "invitation.pendingHint";
    case "accepted": return "invitation.acceptedHint";
    case "rejected": return "invitation.rejectedHint";
    case "cancelled": return "invitation.cancelledHint";
    case "expired": return "invitation.expiredHint";
    default: return "invitation.closedHint";
  }
}

function InvitationDetails({ id }: { id: number }) {
  const ui = useUiText();
  const { language } = useLocale();
  const t = useTranslation("invitations");
  const navigate = useNavigate();
  const { user } = useAuth();
  const [invitation, setInvitation] = useState<TaskInvitation | null>(null);
  const [action, setAction] = useState<"accept" | "reject" | null>(null);
  const [error, setError] = useState("");
  const [responseMessage, setResponseMessage] = useState("");
  const [selectedConsentPolicy, setSelectedConsentPolicy] = useState<string | null>(null);
  const busy = useRef(false);
  const mounted = useRef(false);
  const request = useRef(0);
  const heading = useRef<HTMLHeadingElement>(null);
  const load = useCallback(async () => {
    const seq = ++request.current;
    try {
      const data = await getTaskInvitation(id);
      if (mounted.current && seq === request.current) { setInvitation(data); setError(""); }
    } catch (reason) {
      if (mounted.current && seq === request.current) {
        setInvitation(null); setError(errorMessage(reason, uiText("feedback.invitationLoad")));
      }
    }
  }, [id]);
  useEffect(() => {
    mounted.current = true;
    heading.current?.focus();
    const refresh = () => { if (!busy.current) void load(); };
    refresh(); window.addEventListener("focus", refresh);
    return () => { mounted.current = false; window.removeEventListener("focus", refresh); };
  }, [load]);
  useInvitationDeadline(invitation ? [invitation] : [], () => { if (!busy.current) void load(); });

  const canUseInvitationRole = user?.role === "User" || user?.role === "Admin";
  const noteValid = validText(responseMessage, "invitationNote");

  const respond = async (accept: boolean) => {
    if (busy.current || !invitation || !canUseInvitationRole || !noteValid) return;
    if (invitationStatus(invitation) !== "Pending" || !(accept ? invitation.canAccept : invitation.canReject)) {
      await load(); return;
    }
    busy.current = true;
    request.current++;
    setAction(accept ? "accept" : "reject");
    setError("");
    try {
      const offeredPolicy = invitation.collaborativeMlConsentPolicyVersion;
      await respondToTaskInvitation(id, accept, responseMessage,
        accept && offeredPolicy && offeredPolicy === selectedConsentPolicy ? offeredPolicy : undefined);
      if (!mounted.current) return;
      toast.success(ui(accept ? "invitation.acceptedToast" : "invitation.rejectedToast"));
      navigate(accept && invitation.taskRequestId !== null ? `/tasks/task-detail/${invitation.taskRequestId}` : "/tasks/invitations", { replace: true, state: accept && invitation.taskRequestId !== null ? null : { focusInvitations: true } });
    } catch (reason: unknown) {
      if (!mounted.current) return;
      await load();
      if (mounted.current) setError(errorMessage(reason, ui("invitation.detailResponseUnconfirmed")));
    } finally {
      busy.current = false;
      if (mounted.current) setAction(null);
    }
  };

  const status = invitation ? invitationStatus(invitation) : null;
  const consentPolicy = invitation?.collaborativeMlConsentPolicyVersion;
  const canRespond = canUseInvitationRole && status === "Pending" &&
    Boolean(invitation?.canAccept || invitation?.canReject);

  return (
    <main className="page public-page inbox-page invitation-detail-page">
      <div className="inbox-shell inbox-shell--detail">
        <Link className="inbox-back-link" to="/tasks/invitations" state={{ focusInvitations: true }}>{ui("inbox.backInvites")}</Link>
        <header className="inbox-header inbox-header--detail">
          <div>
            <p className="eyebrow">{ui("inbox.inviteHeading")}</p>
            <h1 ref={heading} tabIndex={-1}>{invitation?.taskTitle ?? ui("inbox.taskInvitation")}</h1>
          </div>
          {invitation && status && <span className={`inbox-status inbox-status--${statusKey(status)}`}>{ui(invitationStatusLabel(status))}</span>}
        </header>

        <InboxLocalNav />

        {error && <div role="alert" className="inbox-alert">{error}{" "}
          <button className="tw-inline-action" type="button" disabled={action !== null} onClick={() => void load()}>{ui("inbox.reload")}</button></div>}
        {!invitation && !error && <div className="inbox-state" role="status">{ui("inbox.invitationLoading")}</div>}
        {invitation && status && <>
          <section className={`invitation-status-summary invitation-status-summary--${statusKey(status)}`} aria-label={t("status", { status: ui(invitationStatusLabel(status)) })}>
            <span aria-hidden="true" />
            <div><strong>{ui(invitationStatusLabel(status))}</strong><p>{ui(statusMessage(status))}</p></div>
          </section>

          <section className="inbox-invitation-detail" aria-labelledby="invitation-context-title">
            <div className="inbox-section__heading">
              <h2 id="invitation-context-title">{ui("inbox.invitationDetails")}</h2>
            </div>
            <dl className="inbox-detail-list">
              {invitation.inviterUserName && <div><dt>{ui("inbox.invitedBy")}</dt><dd>{invitation.inviterUserName}</dd></div>}
              <div><dt>{ui("inbox.permission")}</dt><dd>{ui(invitationPermissionLabel(invitation.permission))}</dd></div>
              <div><dt>{ui("inbox.received")}</dt><dd><time dateTime={invitation.createdAt}>{formatDate(invitation.createdAt, { dateStyle: "medium", timeStyle: "short" }, language)}</time></dd></div>
              {invitation.expiresAt && (status === "Pending" || status === "Expired") && <div><dt>{ui("inbox.expires")}</dt><dd>
                <time dateTime={invitation.expiresAt}>{formatDate(invitation.expiresAt, { dateStyle: "medium", timeStyle: "short" }, language)}</time></dd></div>}
            </dl>
            {invitation.message && <div className="invitation-personal-note"><strong>{invitation.inviterUserName ? t("noteFrom", { name: invitation.inviterUserName }) : ui("inbox.senderMessage")}</strong>
              <p>{invitation.message}</p></div>}
            {invitation.responseMessage && <div className="invitation-personal-note"><strong>{ui("inbox.reply")}</strong>
              <p>{invitation.responseMessage}</p></div>}
            {status === "Pending" && invitation.unavailableReason && <p className="inbox-row__warning" role="alert">{invitation.unavailableReason}</p>}
            {canRespond ? <div className="inbox-detail-response">
              <p>{ui("inbox.acceptHint")}</p>
              <label htmlFor="invitation-response">{ui("inbox.optionalNote")}</label>
              <CharacterCount field="invitationNote" value={responseMessage}><textarea id="invitation-response" rows={3} value={responseMessage} disabled={action !== null}
                placeholder={ui("inbox.replyHint")} onChange={(event) => setResponseMessage(event.target.value)} /></CharacterCount>
              {invitation.canAccept && consentPolicy && <MlConsentCheckbox collaborative
                checked={selectedConsentPolicy === consentPolicy} disabled={action !== null}
                onChange={checked => setSelectedConsentPolicy(checked ? consentPolicy : null)} />}
              <div className="inbox-detail-actions">
                {invitation.canAccept && <button className="primary-button" onClick={() => respond(true)} disabled={action !== null || !noteValid}
                  type="button">{action === "accept" ? ui("inbox.accepting") : ui("inbox.acceptInvitation")}</button>}
                {invitation.canReject && <button className="secondary-button" onClick={() => respond(false)} disabled={action !== null || !noteValid}
                  type="button">{action === "reject" ? ui("inbox.rejecting") : ui("inbox.rejectInvitation")}</button>}
              </div>
            </div> : status === "Accepted" && invitation.taskRequestId !== null &&
              <Link className="primary-button" to={`/tasks/task-detail/${invitation.taskRequestId}`}>{ui("common.openTask")}</Link>}
          </section>
        </>}
      </div>
    </main>
  );
}

export default function TaskInvitationDetailPage() {
  const ui = useUiText();
  const { invitationId } = useParams();
  const { token } = useAuth();
  const id = Number(invitationId);
  return Number.isInteger(id) && id > 0
    ? <InvitationDetails key={`${id}:${token}`} id={id} />
    : <main className="page public-page inbox-page invitation-detail-page"><div className="inbox-shell inbox-shell--detail">
      <Link className="inbox-back-link" to="/tasks/invitations" state={{ focusInvitations: true }}>{ui("inbox.backInvites")}</Link>
      <div className="inbox-state inbox-state--error" role="alert"><h1>{ui("inbox.unavailable")}</h1>
        <span>{ui("inbox.invalid")}</span></div>
    </div></main>;
}
