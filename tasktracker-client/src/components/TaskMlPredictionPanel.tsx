import { useCallback, useEffect, useRef, useState } from "react";
import { Link } from "react-router-dom";
import {
  Activity,
  AlertTriangle,
  Clock,
  RefreshCw,
  ShieldAlert,
  Sparkles,
} from "lucide-react";
import {
  classifyMlPredictionError,
  getEligibleCheckpoints,
  getTaskExperimentalPrediction,
} from "../api/mlPredictionService";
import { formatDate } from "../i18n/format";
import { useLocale } from "../i18n/localeContext";
import { useUiText, type UiKey } from "../i18n/uiText";
import {
  SUPPORTED_ML_CHECKPOINTS,
  type MlPredictionError,
  type TaskExperimentalPredictionResponse,
} from "../types/mlPrediction";
import type { Task } from "../types/task";

function ineligibleMessageKey(failureReason?: string): UiKey {
  switch (failureReason) {
    case "MissingInitialSnapshot":
      return "mlPrediction.ineligibleMissingSnapshot";
    case "MissingOrInvalidInitialDeadline":
      return "mlPrediction.ineligibleMissingDeadline";
    case "TaskAlreadyClosed":
      return "mlPrediction.ineligibleClosed";
    case "TaskReopened":
      return "mlPrediction.ineligibleReopened";
    case "InconsistentWorkflowHistory":
      return "mlPrediction.ineligibleHistory";
    default:
      return "mlPrediction.ineligibleGeneric";
  }
}

function shortHash(hash: string): string {
  return hash.length > 12 ? `${hash.slice(0, 12)}…` : hash;
}

function formatLagHours(hours: number, unit: string): string {
  if (!Number.isFinite(hours) || hours <= 0) return `0 ${unit}`;
  return `${hours.toFixed(1)} ${unit}`;
}

export default function TaskMlPredictionPanel({ task }: { task: Task }) {
  const ui = useUiText();
  const { language } = useLocale();
  const [selectedCheckpoint, setSelectedCheckpoint] = useState<number | null>(null);
  const [prediction, setPrediction] = useState<TaskExperimentalPredictionResponse | null>(null);
  const [error, setError] = useState<MlPredictionError | null>(null);
  const [reloadNonce, setReloadNonce] = useState(0);
  const [settledKey, setSettledKey] = useState<string | null>(null);

  const activeKey = `${task.id}:${task.version}:${selectedCheckpoint ?? "latest"}:${reloadNonce}`;
  const loading = settledKey !== activeKey;
  const requestSeq = useRef(0);

  useEffect(() => {
    const controller = new AbortController();
    const seq = ++requestSeq.current;

    (async () => {
      try {
        const data = await getTaskExperimentalPrediction(
          task.id,
          selectedCheckpoint,
          controller.signal
        );
        if (controller.signal.aborted || seq !== requestSeq.current) return;
        setPrediction(data);
        setError(null);
        setSettledKey(activeKey);
      } catch (reason) {
        if (controller.signal.aborted || seq !== requestSeq.current) return;
        setPrediction(null);
        setError(classifyMlPredictionError(reason));
        setSettledKey(activeKey);
      }
    })();

    return () => {
      controller.abort();
    };
  }, [activeKey, task.id, selectedCheckpoint]);

  const handleRefresh = useCallback(() => {
    setReloadNonce((n) => n + 1);
  }, []);

  const renderStateBody = () => {
    if (loading) {
      return (
        <div className="ml-panel__state" role="status" aria-live="polite">
          <div className="ml-panel__state-copy">
            <strong>{ui("mlPrediction.loading")}</strong>
          </div>
        </div>
      );
    }

    if (error) {
      if (error.kind === "consent_required") {
        return (
          <div className="ml-panel__state ml-panel__state--warning" role="status">
            <div className="ml-panel__state-copy">
              <strong>
                <ShieldAlert size={14} aria-hidden="true" style={{ verticalAlign: "-2px", marginRight: 6 }} />
                {ui("mlPrediction.consentRequiredTitle")}
              </strong>
              <p>{ui("mlPrediction.consentRequiredBody")}</p>
            </div>
            <Link to="/settings/privacy?tab=permissions" className="primary-button">
              {ui("mlPrediction.manageConsent")}
            </Link>
          </div>
        );
      }

      if (error.kind === "unsupported_checkpoint") {
        return (
          <div className="ml-panel__state ml-panel__state--warning" role="alert">
            <div className="ml-panel__state-copy">
              <strong>{ui("mlPrediction.unsupportedCheckpointTitle")}</strong>
              <p>{ui("mlPrediction.unsupportedCheckpointBody")}</p>
            </div>
            <button
              type="button"
              className="secondary-button"
              onClick={() => setSelectedCheckpoint(null)}
            >
              {ui("mlPrediction.resetCheckpoint")}
            </button>
          </div>
        );
      }

      if (error.kind === "ineligible_task") {
        return (
          <div className="ml-panel__state" role="status">
            <div className="ml-panel__state-copy">
              <strong>{ui("mlPrediction.ineligibleTitle")}</strong>
              <p>{ui(ineligibleMessageKey(error.failureReason))}</p>
            </div>
          </div>
        );
      }

      if (error.kind === "forbidden") {
        return (
          <div className="ml-panel__state" role="alert">
            <div className="ml-panel__state-copy">
              <strong>{ui("mlPrediction.forbiddenTitle")}</strong>
              <p>{ui("mlPrediction.forbiddenBody")}</p>
            </div>
          </div>
        );
      }

      if (error.kind === "unauthorized") {
        return (
          <div className="ml-panel__state" role="alert">
            <div className="ml-panel__state-copy">
              <strong>{ui("mlPrediction.forbiddenTitle")}</strong>
              <p>{ui("mlPrediction.unauthorizedBody")}</p>
            </div>
          </div>
        );
      }

      if (error.kind === "not_found") {
        return (
          <div className="ml-panel__state" role="alert">
            <div className="ml-panel__state-copy">
              <strong>{ui("mlPrediction.forbiddenTitle")}</strong>
              <p>{ui("mlPrediction.notFoundBody")}</p>
            </div>
          </div>
        );
      }

      const bodyKey: UiKey =
        error.kind === "invalid_response"
          ? "mlPrediction.invalidResponseBody"
          : error.kind === "network_error"
            ? "mlPrediction.networkErrorBody"
            : "mlPrediction.serviceUnavailableBody";

      return (
        <div className="ml-panel__state ml-panel__state--warning" role="alert">
          <div className="ml-panel__state-copy">
            <strong>{ui("mlPrediction.serviceUnavailableTitle")}</strong>
            <p>{ui(bodyKey)}</p>
          </div>
          <button type="button" className="secondary-button" onClick={handleRefresh}>
            {ui("mlPrediction.retry")}
          </button>
        </div>
      );
    }

    if (!prediction) return null;

    const { delayRiskAtCreation, remainingTime, checkpoint } = prediction;
    const riskPercent = Math.max(0, Math.min(100, delayRiskAtCreation.score * 100));
    const thresholdPercent = delayRiskAtCreation.threshold * 100;
    const eligibleCheckpoints = getEligibleCheckpoints(checkpoint.actualElapsedHours);
    const totalHorizon = Math.max(
      1,
      checkpoint.checkpointElapsedHours + remainingTime.estimated_remaining_hours
    );
    const elapsedShare = (checkpoint.checkpointElapsedHours / totalHorizon) * 100;
    const remainingShare = 100 - elapsedShare;

    return (
      <>
        <p className="ml-panel__disclaimer">{ui("mlPrediction.disclaimer")}</p>

        {checkpoint.isHistoricalCheckpoint && (
          <div className="ml-panel__historical-banner" role="note">
            <AlertTriangle size={16} aria-hidden="true" style={{ flexShrink: 0, marginTop: 2 }} />
            <div>
              <strong>{ui("mlPrediction.historicalWarning")}</strong>
              <div className="ml-panel__historical-meta">
                <span>
                  {ui("mlPrediction.checkpointTime")}:{" "}
                  {formatDate(checkpoint.checkpointAtUtc, { dateStyle: "short", timeStyle: "short" }, language)}
                </span>
                <span>
                  {ui("mlPrediction.evaluatedAt")}:{" "}
                  {formatDate(checkpoint.evaluatedAtUtc, { dateStyle: "short", timeStyle: "short" }, language)}
                </span>
                <span>
                  {ui("mlPrediction.checkpointLag")}:{" "}
                  {formatLagHours(checkpoint.checkpointLagHours, ui("mlPrediction.hoursUnit"))}
                </span>
              </div>
            </div>
          </div>
        )}

        <div className="ml-panel__grid">
          <article className="ml-card" aria-label={ui("mlPrediction.delayRiskTitle")}>
            <div className="ml-card__top">
              <span className="ml-card__label">{ui("mlPrediction.delayRiskTitle")}</span>
              <span className="ml-card__model-tag">{ui("mlPrediction.delayRiskModel")}</span>
            </div>
            <div className="ml-card__metric-row">
              <span className="ml-card__value">{delayRiskAtCreation.score.toFixed(3)}</span>
              <span
                className={`ml-verdict ${
                  delayRiskAtCreation.predicted_late ? "ml-verdict--late" : "ml-verdict--ontime"
                }`}
              >
                {delayRiskAtCreation.predicted_late
                  ? ui("mlPrediction.predictedLate")
                  : ui("mlPrediction.predictedOnTime")}
              </span>
            </div>
            <div
              className="ml-meter"
              role="meter"
              aria-label={ui("mlPrediction.delayScoreLabel")}
              aria-valuemin={0}
              aria-valuemax={1}
              aria-valuenow={Number(delayRiskAtCreation.score.toFixed(3))}
            >
              <div
                className={`ml-meter__fill ${
                  delayRiskAtCreation.predicted_late ? "ml-meter__fill--late" : "ml-meter__fill--ontime"
                }`}
                style={{ width: `${riskPercent}%` }}
              />
              <div
                className="ml-meter__threshold"
                style={{ left: `${thresholdPercent}%` }}
                title={`${ui("mlPrediction.thresholdLabel")}: ${delayRiskAtCreation.threshold.toFixed(2)}`}
              />
            </div>
            <div className="ml-meter__scale">
              <span>0.00</span>
              <span>
                {ui("mlPrediction.thresholdLabel")}: {delayRiskAtCreation.threshold.toFixed(2)}
              </span>
              <span>1.00</span>
            </div>
          </article>

          <article className="ml-card" aria-label={ui("mlPrediction.remainingTimeTitle")}>
            <div className="ml-card__top">
              <span className="ml-card__label">{ui("mlPrediction.remainingTimeTitle")}</span>
              <span className="ml-card__model-tag">{ui("mlPrediction.remainingTimeModel")}</span>
            </div>
            <div className="ml-card__metric-row">
              <span className="ml-card__value">
                {remainingTime.estimated_remaining_hours.toFixed(1)}
                <span className="ml-card__unit">{ui("mlPrediction.hoursUnit")}</span>
              </span>
              <span className="ml-badge">
                <Clock size={12} aria-hidden="true" />
                T+{remainingTime.elapsed_hours}h
              </span>
            </div>
            <div className="ml-horizon-bar" aria-hidden="true">
              <div className="ml-horizon-bar__elapsed" style={{ width: `${elapsedShare}%` }} />
              <div className="ml-horizon-bar__remaining" style={{ width: `${remainingShare}%` }} />
            </div>
            <div className="ml-meter__scale">
              <span>
                {ui("mlPrediction.atCheckpoint")}: {checkpoint.checkpointElapsedHours}h
              </span>
              <span>
                {ui("mlPrediction.actualElapsed")}: {checkpoint.actualElapsedHours.toFixed(1)}h
              </span>
            </div>
          </article>
        </div>

        <div className="ml-checkpoints">
          <div className="ml-checkpoints__header">
            <span>{ui("mlPrediction.checkpointSelector")}</span>
            <span>{ui("mlPrediction.checkpointHint")}</span>
          </div>
          <div className="ml-checkpoints__list" role="group" aria-label={ui("mlPrediction.checkpointSelector")}>
            {SUPPORTED_ML_CHECKPOINTS.map((cp) => {
              const eligible = eligibleCheckpoints.includes(cp);
              const active = checkpoint.checkpointElapsedHours === cp;
              return (
                <button
                  key={cp}
                  type="button"
                  disabled={!eligible || loading}
                  aria-pressed={active}
                  className={`ml-checkpoint-btn ${active ? "ml-checkpoint-btn--active" : ""}`}
                  onClick={() => setSelectedCheckpoint(cp)}
                >
                  {cp}h
                </button>
              );
            })}
          </div>
        </div>

        <div className="ml-provenance" aria-label={ui("mlPrediction.provenanceTitle")}>
          <span>
            <Activity size={12} aria-hidden="true" style={{ verticalAlign: "-2px", marginRight: 4 }} />
            {delayRiskAtCreation.model} (<span title={delayRiskAtCreation.model_sha256}>{shortHash(delayRiskAtCreation.model_sha256)}</span>)
          </span>
          <span>
            {remainingTime.model} (<span title={remainingTime.model_sha256}>{shortHash(remainingTime.model_sha256)}</span>)
          </span>
          <span>{ui("mlPrediction.badgeSynthetic")}</span>
          <span>{ui("mlPrediction.badgeUnvalidated")}</span>
        </div>
      </>
    );
  };

  return (
    <section className="ml-panel" aria-labelledby="ml-prediction-heading">
      <header className="ml-panel__header">
        <div className="ml-panel__heading-group">
          <span className="ml-panel__kicker">
            <Sparkles size={13} aria-hidden="true" />
            {ui("mlPrediction.kicker")}
          </span>
          <h2 id="ml-prediction-heading" className="ml-panel__title">
            {ui("mlPrediction.title")}
          </h2>
        </div>

        <div className="ml-panel__header-actions">
          <div className="ml-panel__badges">
            <span className="ml-badge ml-badge--experimental">{ui("mlPrediction.badgeExperimental")}</span>
            <span className="ml-badge ml-badge--warning">{ui("mlPrediction.badgeUnvalidated")}</span>
          </div>
          <button
            type="button"
            className="secondary-button"
            disabled={loading}
            onClick={handleRefresh}
          >
            <RefreshCw size={14} aria-hidden="true" />
            <span>{ui("mlPrediction.refresh")}</span>
          </button>
        </div>
      </header>

      {renderStateBody()}
    </section>
  );
}
