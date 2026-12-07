import { useEffect, useId, useRef, useState, type FormEvent } from "react";
import { isAxiosError } from "axios";
import {
  getSubTaskParticipationConsent,
  updateSubTaskParticipationConsent,
} from "../api/subTaskService";
import { formatDate } from "../i18n/format";
import { useLocale, useTranslation } from "../i18n/localeContext";
import type {
  SubTask,
  SubTaskParticipationConsent,
  SubTaskParticipationConsentHistoryItem,
} from "../types/subTask";
import { TaskDialog } from "./TaskEditDialog";

type ConsentVisualState = "granted" | "awaiting" | "withdrawn" | "historical" | "unknown";
type ConsentErrorKey = "" | "sessionExpired" | "forbidden" | "conflict" | "unavailable" | "loadFailed" | "saveFailed";

function isValidConsentPayload(value: unknown): value is SubTaskParticipationConsent {
  if (!value || typeof value !== "object") return false;
  const candidate = value as Partial<SubTaskParticipationConsent>;
  return (
    typeof candidate.subTaskId === "number" &&
    typeof candidate.hasActiveAssignment === "boolean" &&
    typeof candidate.granted === "boolean" &&
    typeof candidate.currentPolicyVersion === "string" &&
    candidate.currentPolicyVersion.trim().length > 0 &&
    typeof candidate.subTaskVersion === "number"
  );
}

function resolveVisualState(
  data: SubTaskParticipationConsent | null,
  hasParticipant: boolean
): ConsentVisualState {
  if (!data) return "unknown";
  if (data.granted) {
    if (!data.hasActiveAssignment) return "historical";
    if (data.eligibleForMlCollection === false) return "unknown";
    return "granted";
  }
  if (data.revokedAtUtc) return "withdrawn";
  if (data.hasActiveAssignment && data.assignmentId != null) {
    return data.canGrant === false ? "unknown" : "awaiting";
  }
  if (data.assignmentId != null && !data.hasActiveAssignment) return "historical";
  return hasParticipant ? "unknown" : "unknown";
}

function resolveErrorKey(reason: unknown, fallbackKey: "loadFailed" | "saveFailed"): Exclude<ConsentErrorKey, ""> {
  if (isAxiosError(reason)) {
    const status = reason.response?.status;
    if (status === 401) return "sessionExpired";
    if (status === 403) return "forbidden";
    if (status === 409) return "conflict";
    if (status === 503) return "unavailable";
  }
  return fallbackKey;
}

export default function SubTaskParticipationConsentSection({
  taskId,
  subTask,
  currentUserId,
  refreshKey,
  disabled,
  onConsentChanged,
}: {
  taskId: number;
  subTask: SubTask;
  currentUserId?: number | null;
  refreshKey: string;
  disabled: boolean;
  onConsentChanged: () => void;
}) {
  const t = useTranslation("participationConsent");
  const { language } = useLocale();
  const headingId = useId();
  const historyListId = useId();
  const [reloadTick, setReloadTick] = useState(0);
  const [state, setState] = useState<{
    key: string;
    data: SubTaskParticipationConsent | null;
    invalidPayload: boolean;
    errorKey: ConsentErrorKey;
  }>();
  const [busy, setBusy] = useState(false);
  const [mutationErrorKey, setMutationErrorKey] = useState<ConsentErrorKey>("");
  const [announcement, setAnnouncement] = useState("");
  const [historyOpen, setHistoryOpen] = useState(false);
  const [confirmAssignmentId, setConfirmAssignmentId] = useState<number | null>(null);
  const confirmOpener = useRef<HTMLButtonElement | null>(null);
  const submitting = useRef(false);

  const requestKey = `${taskId}:${subTask.id}:${subTask.version}:${refreshKey}:${currentUserId ?? ""}:${reloadTick}`;
  const loading = state?.key !== requestKey;
  const data = state?.key === requestKey ? state.data : null;
  const invalidPayload = state?.key === requestKey ? state.invalidPayload : false;
  const loadErrorKey = state?.key === requestKey ? state.errorKey : "";

  useEffect(() => {
    const controller = new AbortController();
    let settled = false;
    getSubTaskParticipationConsent(taskId, subTask.id, controller.signal)
      .then((payload) => {
        if (controller.signal.aborted) return;
        if (isValidConsentPayload(payload)) {
          setState({ key: requestKey, data: payload, invalidPayload: false, errorKey: "" });
        } else {
          setState({ key: requestKey, data: null, invalidPayload: true, errorKey: "" });
        }
      })
      .catch((reason: unknown) => {
        if (controller.signal.aborted) return;
        setState({
          key: requestKey,
          data: null,
          invalidPayload: false,
          errorKey: resolveErrorKey(reason, "loadFailed"),
        });
      })
      .finally(() => {
        settled = true;
      });
    return () => {
      if (!settled) controller.abort();
    };
  }, [taskId, subTask.id, requestKey]);

  const activeParticipant =
    subTask.participants?.find((p) => p.userId === currentUserId)?.userName ??
    (currentUserId != null && subTask.assigneeUserId === currentUserId
      ? subTask.assigneeUserName
      : null) ??
    subTask.participants?.map((p) => p.userName).join(", ") ??
    subTask.assigneeUserName ??
    null;

  const isCurrentUserAssigned = Boolean(
    data?.hasActiveAssignment ||
      (currentUserId != null &&
        (subTask.assigneeUserId === currentUserId ||
          subTask.participants?.some((p) => p.userId === currentUserId)))
  );

  const visualState = resolveVisualState(data, isCurrentUserAssigned);
  const badgeClass = `st-consent-badge st-consent-badge--${visualState}`;
  const badgeLabel =
    visualState === "granted"
      ? t("statusGranted")
      : visualState === "awaiting"
        ? t("statusAwaiting")
        : visualState === "withdrawn"
          ? t("statusWithdrawn")
          : visualState === "historical"
            ? t("statusHistorical")
            : t("statusUnknown");

  const canGrant = Boolean(!disabled && !busy && data?.canGrant && data.assignmentId != null);
  const canWithdraw = Boolean(!disabled && !busy && data?.canWithdraw && data.assignmentId != null);
  const historyItems: SubTaskParticipationConsentHistoryItem[] = data?.history ?? [];

  async function submitDecision(granted: boolean, assignmentId: number) {
    if (submitting.current || !data || disabled || busy) return;
    submitting.current = true;
    setBusy(true);
    setMutationErrorKey("");
    setAnnouncement("");
    try {
      const updated = await updateSubTaskParticipationConsent(taskId, subTask.id, {
        granted,
        version: data.subTaskVersion,
        assignmentId,
        policyVersion: granted ? data.currentPolicyVersion : undefined,
      });
      if (isValidConsentPayload(updated)) {
        setState({ key: requestKey, data: updated, invalidPayload: false, errorKey: "" });
      }
      setConfirmAssignmentId(null);
      setAnnouncement(t(granted ? "grantedAnnouncement" : "withdrawnAnnouncement"));
      onConsentChanged();
    } catch (reason) {
      const key = resolveErrorKey(reason, "saveFailed");
      setMutationErrorKey(key);
      if (key === "conflict" || key === "forbidden") {
        setConfirmAssignmentId(null);
        setReloadTick((tick) => tick + 1);
        onConsentChanged();
      }
    } finally {
      submitting.current = false;
      setBusy(false);
    }
  }

  function formatTimestamp(iso: string | null | undefined) {
    if (!iso) return null;
    return formatDate(iso, { dateStyle: "medium", timeStyle: "short" }, language);
  }

  const effectiveErrorKey = mutationErrorKey || loadErrorKey;

  return (
    <section className="st-consent" aria-labelledby={headingId}>
      <div className="st-consent-header">
        <h4 id={headingId}>{t("title")}</h4>
        {!loading && <span className={badgeClass}>{badgeLabel}</span>}
      </div>

      {loading && (
        <div className="st-consent-skeleton" role="status" aria-busy="true">
          <span>{t("loading")}</span>
        </div>
      )}

      {effectiveErrorKey && (
        <p className="tw-notice tw-notice--error" role="alert">
          {t(effectiveErrorKey)}{" "}
          {loadErrorKey && (
            <button
              type="button"
              className="tw-inline-action"
              onClick={() => setReloadTick((tick) => tick + 1)}
            >
              {t("reload")}
            </button>
          )}
        </p>
      )}

      {announcement && (
        <p className="tw-notice" role="status">
          {announcement}
        </p>
      )}

      {!loading && !loadErrorKey && (
        <>
          <dl className="st-consent-grid">
            <div>
              <dt>{t("periodLabel")}</dt>
              <dd>
                {data?.assignmentId != null
                  ? t("periodValue", { id: data.assignmentId })
                  : t("notAssigned")}
              </dd>
            </div>
            <div>
              <dt>{t("participantLabel")}</dt>
              <dd>{activeParticipant || t("notAvailable")}</dd>
            </div>
            <div>
              <dt>{t("policyLabel")}</dt>
              <dd>{data?.policyVersion || data?.currentPolicyVersion || t("notAvailable")}</dd>
            </div>
            <div>
              <dt>{t("eligibilityLabel")}</dt>
              <dd>{data?.eligibleForMlCollection ? t("eligibleValue") : t("ineligibleValue")}</dd>
            </div>
            {data?.grantedAtUtc && (
              <div>
                <dt>{t("grantedAtLabel")}</dt>
                <dd>
                  <time dateTime={data.grantedAtUtc}>{formatTimestamp(data.grantedAtUtc)}</time>
                </dd>
              </div>
            )}
            {data?.revokedAtUtc && (
              <div>
                <dt>{t("revokedAtLabel")}</dt>
                <dd>
                  <time dateTime={data.revokedAtUtc}>{formatTimestamp(data.revokedAtUtc)}</time>
                </dd>
              </div>
            )}
          </dl>

          {visualState === "awaiting" && <p className="st-muted">{t("awaitingHint")}</p>}
          {visualState === "historical" && <p className="st-muted">{t("historicalHint")}</p>}
          {(invalidPayload || (visualState === "unknown" && isCurrentUserAssigned)) && (
            <p className="st-muted">{t("unknownHint")}</p>
          )}
          {!isCurrentUserAssigned && data?.assignmentId == null && !invalidPayload && (
            <p className="st-muted">{t("nonParticipantHint")}</p>
          )}

          {(canGrant || canWithdraw || historyItems.length > 0) && (
            <div className="st-actions">
              {canGrant && data?.assignmentId != null && (
                <button
                  type="button"
                  className="tw-control tw-control--primary"
                  disabled={busy || disabled}
                  onClick={() => void submitDecision(true, data.assignmentId!)}
                >
                  {busy ? t("saving") : t("grantAction")}
                </button>
              )}
              {canWithdraw && data?.assignmentId != null && (
                <button
                  type="button"
                  className="tw-control"
                  disabled={busy || disabled}
                  onClick={(event) => {
                    confirmOpener.current = event.currentTarget;
                    setMutationErrorKey("");
                    setConfirmAssignmentId(data.assignmentId!);
                  }}
                >
                  {t("withdrawAction")}
                </button>
              )}
              {historyItems.length > 0 && (
                <button
                  type="button"
                  className="tw-control"
                  aria-expanded={historyOpen}
                  aria-controls={historyListId}
                  onClick={() => setHistoryOpen((open) => !open)}
                >
                  {t(historyOpen ? "hideHistory" : "showHistory", { count: historyItems.length })}
                </button>
              )}
            </div>
          )}

          {historyOpen && historyItems.length > 0 && (
            <ul id={historyListId} className="st-consent-history">
              {historyItems.map((entry) => {
                const entryStatus = entry.granted
                  ? t("statusGranted")
                  : entry.revokedAtUtc
                    ? t("statusWithdrawn")
                    : entry.isActivePeriod
                      ? t("statusAwaiting")
                      : t("statusHistorical");
                return (
                  <li key={entry.assignmentId}>
                    <div>
                      <strong>{t("periodValue", { id: entry.assignmentId })}</strong>{" "}
                      <span className="st-muted">
                        ({entry.isActivePeriod ? t("historyActive") : t("historyClosed")}) · {entryStatus}
                      </span>
                      {entry.policyVersion && <small>{t("policyLabel")}: {entry.policyVersion}</small>}
                      {entry.grantedAtUtc && (
                        <small>
                          {t("grantedAtLabel")}: <time dateTime={entry.grantedAtUtc}>{formatTimestamp(entry.grantedAtUtc)}</time>
                        </small>
                      )}
                      {entry.revokedAtUtc && (
                        <small>
                          {t("revokedAtLabel")}: <time dateTime={entry.revokedAtUtc}>{formatTimestamp(entry.revokedAtUtc)}</time>
                        </small>
                      )}
                    </div>
                    {entry.canWithdraw && !disabled && (
                      <button
                        type="button"
                        className="tw-control"
                        disabled={busy}
                        onClick={(event) => {
                          confirmOpener.current = event.currentTarget;
                          setMutationErrorKey("");
                          setConfirmAssignmentId(entry.assignmentId);
                        }}
                      >
                        {t("withdrawAction")}
                      </button>
                    )}
                  </li>
                );
              })}
            </ul>
          )}
        </>
      )}

      {confirmAssignmentId != null && (
        <TaskDialog
          title={t("confirmTitle")}
          onClose={() => {
            setConfirmAssignmentId(null);
            setMutationErrorKey("");
          }}
          opener={confirmOpener}
          busy={busy}
        >
          <form
            onSubmit={(event: FormEvent<HTMLFormElement>) => {
              event.preventDefault();
              if (!busy) void submitDecision(false, confirmAssignmentId);
            }}
          >
            <p>{t("confirmBody")}</p>
            {mutationErrorKey && (
              <p className="tw-notice tw-notice--error" role="alert">
                {t(mutationErrorKey)}
              </p>
            )}
            <div className="tw-dialog-actions">
              <button
                type="button"
                className="tw-control"
                disabled={busy}
                onClick={() => setConfirmAssignmentId(null)}
              >
                {t("confirmCancel")}
              </button>
              <button
                type="submit"
                className="tw-control tw-control--danger"
                disabled={busy}
              >
                {busy ? t("saving") : t("confirmSubmit")}
              </button>
            </div>
          </form>
        </TaskDialog>
      )}
    </section>
  );
}
