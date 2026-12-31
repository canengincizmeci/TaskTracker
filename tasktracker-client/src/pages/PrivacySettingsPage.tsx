import axios from "axios";
import { useCallback, useEffect, useRef, useState } from "react";
import toast from "react-hot-toast";
import { Link, useSearchParams } from "react-router-dom";
import {
  getMlInferenceConsent,
  updateMlInferenceConsent,
} from "../api/mlPredictionService";
import {
  acknowledgePrivacyPolicy,
  cancelPersonalDataExport,
  downloadPersonalDataExport,
  getDataProcessingCategories,
  getPersonalDataExports,
  getPrivacyConsentHistory,
  getPrivacyConsents,
  getPrivacyOverview,
  getPrivacyPolicies,
  getProductAnalyticsConsentStatus,
  requestPersonalDataExport,
  updateProductAnalyticsConsentStatus,
  type ProductAnalyticsConsent,
} from "../api/privacyService";
import { setProductAnalyticsConsent, trackFeatureOpened, trackFeatureUsed } from "../analytics/productAnalytics";
import { updateSubTaskParticipationConsent } from "../api/subTaskService";
import { updateTaskCollaborativeMlConsent, updateTaskMlConsent } from "../api/taskService";
import AccountLocalNav from "../components/AccountLocalNav";
import LanguagePreferences from "../components/LanguagePreferences";
import { useLocale } from "../i18n/localeContext";
import { useUiText } from "../i18n/uiText";
import type {
  PersonalDataExportHistoryPage,
  PersonalDataExportRequest,
  PrivacyConsentHistoryPage,
  PrivacyConsentOverview,
  PrivacyDataProcessingCategory,
  PrivacyOverview,
  PrivacyPolicyDocument,
} from "../types/privacy";
import type { MlInferenceConsentStatus } from "../types/mlPrediction";

type PrivacyTab = "overview" | "data-usage" | "permissions" | "history" | "policies" | "my-data";

const TAB_ORDER: PrivacyTab[] = ["overview", "data-usage", "permissions", "history", "policies", "my-data"];

function formatUtc(value: string | null | undefined, language: string): string {
  if (!value) return "—";
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return value;
  return new Intl.DateTimeFormat(language === "tr" ? "tr-TR" : "en-US", {
    dateStyle: "medium",
    timeStyle: "short",
  }).format(date);
}

export default function PrivacySettingsPage() {
  const ui = useUiText();
  const { language } = useLocale();
  const [searchParams] = useSearchParams();
  const requestedTab = searchParams.get("tab");
  const initialTab: PrivacyTab =
    requestedTab && TAB_ORDER.includes(requestedTab as PrivacyTab)
      ? (requestedTab as PrivacyTab)
      : "overview";
  const [activeTab, setActiveTab] = useState<PrivacyTab>(initialTab);
  const [overview, setOverview] = useState<PrivacyOverview | null>(null);
  const [consents, setConsents] = useState<PrivacyConsentOverview | null>(null);
  const [historyPage, setHistoryPage] = useState<PrivacyConsentHistoryPage | null>(null);
  const [policies, setPolicies] = useState<PrivacyPolicyDocument[]>([]);
  const [categories, setCategories] = useState<PrivacyDataProcessingCategory[]>([]);
  const [exportHistory, setExportHistory] = useState<PersonalDataExportHistoryPage | null>(null);
  const [paConsent, setPaConsent] = useState<ProductAnalyticsConsent | null>(null);
  const [mlInferenceConsent, setMlInferenceConsent] = useState<MlInferenceConsentStatus | null>(null);
  const [page, setPage] = useState(1);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [busyKey, setBusyKey] = useState<string | null>(null);
  const [selectedPolicy, setSelectedPolicy] = useState<PrivacyPolicyDocument | null>(null);

  const modalCloseRef = useRef<HTMLButtonElement | null>(null);
  const lastTriggerRef = useRef<HTMLButtonElement | null>(null);
  const tabRefs = useRef<Record<PrivacyTab, HTMLButtonElement | null>>({
    overview: null,
    "data-usage": null,
    permissions: null,
    history: null,
    policies: null,
    "my-data": null,
  });

  const resolveRequestError = useCallback(
    (err: unknown, fallback: string) => {
      if (axios.isAxiosError(err)) {
        const status = err.response?.status;
        if (status === 401) return ui("privacyCenter.unauthorized");
        if (status === 409) return ui("privacyCenter.conflictError");
        if (status === 410) return ui("privacyCenter.exportExpiredError");
        if (status === 429) return ui("privacyCenter.exportQuotaExceeded");
        if (status === 503) return ui("privacyCenter.rateLimitOrUnavailable");
        const data = err.response?.data as { message?: string } | string | undefined;
        if (typeof data === "string" && data.trim()) return data;
        if (typeof data === "object" && data?.message) return data.message;
      }
      return fallback;
    },
    [ui]
  );

  const fetchPrivacySnapshot = useCallback(
    async (targetPage: number, signal?: AbortSignal) => {
      const [ov, cs, hist, pol, cat, exp, pa, mlInf] = await Promise.all([
        getPrivacyOverview(signal),
        getPrivacyConsents(signal),
        getPrivacyConsentHistory(targetPage, 20, signal),
        getPrivacyPolicies(signal),
        getDataProcessingCategories(signal),
        getPersonalDataExports(1, 10, signal),
        getProductAnalyticsConsentStatus(signal).catch(() => null),
        getMlInferenceConsent(signal).catch(() => null),
      ]);
      if (signal?.aborted) return;
      setOverview(ov);
      setConsents(cs);
      setHistoryPage(hist);
      setPolicies(pol);
      setCategories(cat);
      setExportHistory(exp);
      setPaConsent(pa);
      setMlInferenceConsent(mlInf);
      if (pa) setProductAnalyticsConsent(pa.granted);
      setError("");
    },
    []
  );

  const loadAll = useCallback(
    async (targetPage: number, signal?: AbortSignal) => {
      try {
        setLoading(true);
        setError("");
        await fetchPrivacySnapshot(targetPage, signal);
      } catch (err: unknown) {
        if (signal?.aborted) return;
        setError(resolveRequestError(err, ui("privacyCenter.loadError")));
      } finally {
        if (!signal?.aborted) setLoading(false);
      }
    },
    [fetchPrivacySnapshot, resolveRequestError, ui]
  );

  useEffect(() => {
    trackFeatureOpened("privacy_center");
    const controller = new AbortController();
    let active = true;
    (async () => {
      try {
        const [ov, cs, hist, pol, cat, exp, pa, mlInf] = await Promise.all([
          getPrivacyOverview(controller.signal),
          getPrivacyConsents(controller.signal),
          getPrivacyConsentHistory(page, 20, controller.signal),
          getPrivacyPolicies(controller.signal),
          getDataProcessingCategories(controller.signal),
          getPersonalDataExports(1, 10, controller.signal),
          getProductAnalyticsConsentStatus(controller.signal).catch(() => null),
          getMlInferenceConsent(controller.signal).catch(() => null),
        ]);
        if (!active || controller.signal.aborted) return;
        setOverview(ov);
        setConsents(cs);
        setHistoryPage(hist);
        setPolicies(pol);
        setCategories(cat);
        setExportHistory(exp);
        setPaConsent(pa);
        setMlInferenceConsent(mlInf);
        if (pa) setProductAnalyticsConsent(pa.granted);
        setError("");
      } catch (err: unknown) {
        if (!active || controller.signal.aborted) return;
        setError(resolveRequestError(err, ui("privacyCenter.loadError")));
      } finally {
        if (active && !controller.signal.aborted) setLoading(false);
      }
    })();
    return () => {
      active = false;
      controller.abort();
    };
  }, [page, language, resolveRequestError, ui]);

  useEffect(() => {
    if (!selectedPolicy) return;
    modalCloseRef.current?.focus();
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === "Escape") {
        event.preventDefault();
        setSelectedPolicy(null);
        lastTriggerRef.current?.focus();
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [selectedPolicy]);

  const handleTabKeyDown = (event: React.KeyboardEvent<HTMLButtonElement>, current: PrivacyTab) => {
    const idx = TAB_ORDER.indexOf(current);
    let nextIdx: number | null = null;
    if (event.key === "ArrowRight") nextIdx = (idx + 1) % TAB_ORDER.length;
    else if (event.key === "ArrowLeft") nextIdx = (idx - 1 + TAB_ORDER.length) % TAB_ORDER.length;
    else if (event.key === "Home") nextIdx = 0;
    else if (event.key === "End") nextIdx = TAB_ORDER.length - 1;
    if (nextIdx === null) return;
    event.preventDefault();
    const nextTab = TAB_ORDER[nextIdx];
    setActiveTab(nextTab);
    tabRefs.current[nextTab]?.focus();
  };

  const handleAcknowledgePolicy = async (doc: PrivacyPolicyDocument) => {
    const key = `ack:${doc.policyType}:${doc.version}`;
    try {
      setBusyKey(key);
      const res = await acknowledgePrivacyPolicy({
        policyType: doc.policyType,
        policyVersion: doc.version,
      });
      toast.success(res.data.alreadyAcknowledged ? ui("privacyCenter.ackAlreadyRecorded") : ui("privacyCenter.ackSuccess"));
      await loadAll(page);
    } catch (err: unknown) {
      toast.error(resolveRequestError(err, ui("privacyCenter.ackFailed")));
    } finally {
      setBusyKey(null);
    }
  };

  const handleOwnedConsent = async (taskId: number, granted: boolean, version: number, policyVersion: string) => {
    const key = `owned:${taskId}`;
    try {
      setBusyKey(key);
      await updateTaskMlConsent(taskId, granted, version, policyVersion);
      toast.success(ui("privacyCenter.consentUpdated"));
      await loadAll(page);
    } catch (err: unknown) {
      const msg = resolveRequestError(err, ui("privacyCenter.consentUpdateFailed"));
      toast.error(msg);
      if (axios.isAxiosError(err) && err.response?.status === 409) {
        await loadAll(page);
      }
    } finally {
      setBusyKey(null);
    }
  };

  const handleCollaborativeConsent = async (taskId: number, granted: boolean, version: number, policyVersion: string) => {
    const key = `collab:${taskId}`;
    try {
      setBusyKey(key);
      await updateTaskCollaborativeMlConsent(taskId, granted, version, policyVersion);
      toast.success(ui("privacyCenter.consentUpdated"));
      await loadAll(page);
    } catch (err: unknown) {
      const msg = resolveRequestError(err, ui("privacyCenter.consentUpdateFailed"));
      toast.error(msg);
      if (axios.isAxiosError(err) && err.response?.status === 409) {
        await loadAll(page);
      }
    } finally {
      setBusyKey(null);
    }
  };

  const handleParticipationConsent = async (
    taskId: number,
    subTaskId: number,
    assignmentId: number,
    granted: boolean,
    subTaskVersion: number,
    policyVersion: string
  ) => {
    const key = `part:${assignmentId}`;
    try {
      setBusyKey(key);
      await updateSubTaskParticipationConsent(taskId, subTaskId, {
        granted,
        version: subTaskVersion,
        policyVersion,
      });
      toast.success(ui("privacyCenter.consentUpdated"));
      await loadAll(page);
    } catch (err: unknown) {
      const msg = resolveRequestError(err, ui("privacyCenter.consentUpdateFailed"));
      toast.error(msg);
      if (axios.isAxiosError(err) && err.response?.status === 409) {
        await loadAll(page);
      }
    } finally {
      setBusyKey(null);
    }
  };

  const renderStatusLabel = (status: string) => {
    if (status === "granted" || status === "active_granted") return ui("privacyCenter.statusGranted");
    if (status === "withdrawn" || status === "active_withdrawn" || status === "historical_withdrawn")
      return ui("privacyCenter.statusWithdrawn");
    if (status === "awaiting_consent") return ui("privacyCenter.statusAwaiting");
    if (status.startsWith("historical_")) return ui("privacyCenter.statusHistorical");
    return ui("privacyCenter.statusNotGranted");
  };

  return (
    <main className="page public-page account-page">
      <div className="account-shell account-shell--privacy">
        <header className="account-header">
          <div>
            <p className="eyebrow">{ui("privacyCenter.eyebrow")}</p>
            <h1>{ui("privacyCenter.title")}</h1>
            <p>{ui("privacyCenter.summary")}</p>
          </div>
          <button
            type="button"
            className="secondary-button"
            onClick={() => void loadAll(page)}
            disabled={loading}
          >
            {ui("privacyCenter.reload")}
          </button>
        </header>

        <AccountLocalNav />
        <LanguagePreferences />

        <div className="privacy-tabs" role="tablist" aria-label={ui("privacyCenter.navLabel")}>
          {(
            [
              ["overview", ui("privacyCenter.tabOverview")],
              ["data-usage", ui("privacyCenter.tabDataUsage")],
              ["permissions", ui("privacyCenter.tabPermissions")],
              ["history", ui("privacyCenter.tabHistory")],
              ["policies", ui("privacyCenter.tabPolicies")],
              ["my-data", ui("privacyCenter.tabMyData")],
            ] as const
          ).map(([tabKey, label]) => (
            <button
              key={tabKey}
              ref={(el) => {
                tabRefs.current[tabKey] = el;
              }}
              type="button"
              role="tab"
              id={`privacy-tab-${tabKey}`}
              aria-selected={activeTab === tabKey}
              aria-controls={`privacy-panel-${tabKey}`}
              tabIndex={activeTab === tabKey ? 0 : -1}
              className={
                activeTab === tabKey
                  ? "privacy-tab privacy-tab--active"
                  : "privacy-tab"
              }
              onClick={() => setActiveTab(tabKey)}
              onKeyDown={(e) => handleTabKeyDown(e, tabKey)}
            >
              {label}
            </button>
          ))}
        </div>

        {loading && !overview && (
          <p className="privacy-status-banner" role="status">
            {ui("privacyCenter.loading")}
          </p>
        )}

        {error && (
          <div className="privacy-error-banner" role="alert">
            <p>{error}</p>
          </div>
        )}

        {overview && activeTab === "overview" && (
          <section
            id="privacy-panel-overview"
            role="tabpanel"
            aria-labelledby="privacy-tab-overview"
            className="account-section"
          >
            <div className="account-section__heading">
              <h2>{ui("privacyCenter.overviewTitle")}</h2>
            </div>

            {overview.requiresPolicyAcknowledgment && (
              <div className="privacy-alert-banner" role="status">
                <p>{ui("privacyCenter.pendingPolicyAlert")}</p>
                <button
                  type="button"
                  className="secondary-button"
                  onClick={() => setActiveTab("policies")}
                >
                  {ui("privacyCenter.tabPolicies")}
                </button>
              </div>
            )}

            <div className="privacy-metrics-grid">
              <article className="privacy-metric-card">
                <span className="privacy-metric-card__label">{ui("privacyCenter.privacyPolicyVersion")}</span>
                <strong className="privacy-metric-card__value">{overview.currentPrivacyPolicyVersion}</strong>
              </article>
              <article className="privacy-metric-card">
                <span className="privacy-metric-card__label">{ui("privacyCenter.termsVersion")}</span>
                <strong className="privacy-metric-card__value">{overview.currentTermsVersion}</strong>
              </article>
              <article className="privacy-metric-card">
                <span className="privacy-metric-card__label">{ui("privacyCenter.mlPolicyVersion")}</span>
                <strong className="privacy-metric-card__value">{overview.currentMlPolicyVersion}</strong>
              </article>
              <article className="privacy-metric-card">
                <span className="privacy-metric-card__label">{ui("privacyCenter.lastAckDate")}</span>
                <strong className="privacy-metric-card__value">
                  {overview.lastPolicyAcknowledgmentAtUtc
                    ? formatUtc(overview.lastPolicyAcknowledgmentAtUtc, language)
                    : ui("privacyCenter.neverAcknowledged")}
                </strong>
              </article>
            </div>

            <div className="privacy-metrics-grid">
              <article className="privacy-metric-card">
                <span className="privacy-metric-card__label">{ui("privacyCenter.activeOwnedConsents")}</span>
                <strong className="privacy-metric-card__value">{overview.mlConsentSummary.activeOwnedTaskConsentsCount}</strong>
              </article>
              <article className="privacy-metric-card">
                <span className="privacy-metric-card__label">{ui("privacyCenter.activeCollabConsents")}</span>
                <strong className="privacy-metric-card__value">{overview.mlConsentSummary.activeCollaborativeConsentsCount}</strong>
              </article>
              <article className="privacy-metric-card">
                <span className="privacy-metric-card__label">{ui("privacyCenter.activeParticipationConsents")}</span>
                <strong className="privacy-metric-card__value">{overview.mlConsentSummary.activeParticipationPeriodConsentsCount}</strong>
              </article>
              <article className="privacy-metric-card">
                <span className="privacy-metric-card__label">{ui("privacyCenter.awaitingParticipationConsents")}</span>
                <strong className="privacy-metric-card__value">{overview.mlConsentSummary.awaitingParticipationConsentsCount}</strong>
              </article>
              <article className="privacy-metric-card">
                <span className="privacy-metric-card__label">{ui("privacyCenter.withdrawnConsents")}</span>
                <strong className="privacy-metric-card__value">{overview.mlConsentSummary.withdrawnConsentsCount}</strong>
              </article>
            </div>

            <div className="privacy-recent-activity">
              <h3>{ui("privacyCenter.mostRecentActivity")}</h3>
              {overview.mostRecentActivity ? (
                <div className="privacy-list-item">
                  <div>
                    <strong>{overview.mostRecentActivity.eventType}</strong>
                    <p>{overview.mostRecentActivity.details}</p>
                  </div>
                  <span>{formatUtc(overview.mostRecentActivity.occurredAtUtc, language)}</span>
                </div>
              ) : (
                <p>{ui("privacyCenter.noActivityYet")}</p>
              )}
            </div>
          </section>
        )}

        {activeTab === "data-usage" && (
          <section
            id="privacy-panel-data-usage"
            role="tabpanel"
            aria-labelledby="privacy-tab-data-usage"
            className="account-section"
          >
            <div className="account-section__heading">
              <h2>{ui("privacyCenter.dataUsageTitle")}</h2>
              <p>{ui("privacyCenter.dataUsageSummary")}</p>
            </div>
            {paConsent && (
              <article className="privacy-detail-card" style={{ marginBottom: "1rem" }}>
                <div className="privacy-detail-card__header">
                  <div>
                    <h3>{ui("privacyCenter.productAnalyticsTitle")}</h3>
                    <p className="privacy-meta-line">{paConsent.currentPolicyVersion}</p>
                  </div>
                  <span
                    className={
                      paConsent.granted
                        ? "privacy-badge privacy-badge--ok"
                        : "privacy-badge privacy-badge--pending"
                    }
                  >
                    {paConsent.granted
                      ? ui("privacyCenter.productAnalyticsEnabled")
                      : ui("privacyCenter.productAnalyticsDisabled")}
                  </span>
                </div>
                <p>{ui("privacyCenter.productAnalyticsDescription")}</p>
                <div className="privacy-item-actions">
                  <button
                    type="button"
                    className={paConsent.granted ? "secondary-button" : "primary-button"}
                    disabled={busyKey === "pa-consent"}
                    onClick={async () => {
                      try {
                        setBusyKey("pa-consent");
                        const updated = await updateProductAnalyticsConsentStatus(
                          !paConsent.granted,
                          paConsent.currentPolicyVersion
                        );
                        setPaConsent(updated);
                        setProductAnalyticsConsent(updated.granted);
                        toast.success(ui("privacyCenter.productAnalyticsSaved"));
                      } catch (err: unknown) {
                        toast.error(
                          resolveRequestError(err, ui("privacyCenter.consentUpdateFailed"))
                        );
                      } finally {
                        setBusyKey(null);
                      }
                    }}
                  >
                    {paConsent.granted
                      ? ui("privacyCenter.productAnalyticsOptOut")
                      : ui("privacyCenter.productAnalyticsOptIn")}
                  </button>
                </div>
              </article>
            )}
            <div className="privacy-cards-stack">
              {categories.map((cat) => (
                <article key={cat.categoryKey} className="privacy-detail-card">
                  <div className="privacy-detail-card__header">
                    <h3>{cat.title}</h3>
                    <span className={cat.optional ? "privacy-badge privacy-badge--optional" : "privacy-badge"}>
                      {cat.optional ? ui("privacyCenter.optionalBadge") : ui("privacyCenter.requiredBadge")}
                    </span>
                  </div>
                  <p>{cat.description}</p>
                  <dl className="privacy-dl">
                    <div>
                      <dt>{ui("privacyCenter.purposeLabel")}</dt>
                      <dd>{cat.purpose}</dd>
                    </div>
                    <div>
                      <dt>{ui("privacyCenter.retentionLabel")}</dt>
                      <dd>{cat.retentionDisclosure}</dd>
                    </div>
                    <div>
                      <dt>{ui("privacyCenter.withdrawalLabel")}</dt>
                      <dd>{cat.withdrawalGuidance}</dd>
                    </div>
                  </dl>
                </article>
              ))}
            </div>
          </section>
        )}

        {consents && activeTab === "permissions" && (
          <section
            id="privacy-panel-permissions"
            role="tabpanel"
            aria-labelledby="privacy-tab-permissions"
            className="account-section"
          >
            <div className="account-section__heading">
              <h2>{ui("privacyCenter.permissionsTitle")}</h2>
              <p>{ui("privacyCenter.permissionsSummary")}</p>
            </div>

            {mlInferenceConsent && (
              <article className="privacy-detail-card" style={{ marginBottom: "1rem" }}>
                <div className="privacy-detail-card__header">
                  <div>
                    <h3>{ui("privacyCenter.mlInferenceTitle")}</h3>
                    <p className="privacy-meta-line">
                      {mlInferenceConsent.currentPolicyVersion}
                      {mlInferenceConsent.updatedAtUtc
                        ? ` · ${ui("privacyCenter.mlInferenceUpdatedAt")}: ${formatUtc(mlInferenceConsent.updatedAtUtc, language)}`
                        : ""}
                    </p>
                  </div>
                  <span
                    className={
                      mlInferenceConsent.granted
                        ? "privacy-badge privacy-badge--ok"
                        : "privacy-badge privacy-badge--pending"
                    }
                  >
                    {mlInferenceConsent.granted
                      ? ui("privacyCenter.mlInferenceEnabled")
                      : ui("privacyCenter.mlInferenceDisabled")}
                  </span>
                </div>
                <p>{ui("privacyCenter.mlInferenceDescription")}</p>
                <div className="privacy-item-actions">
                  <button
                    type="button"
                    className={mlInferenceConsent.granted ? "secondary-button" : "primary-button"}
                    disabled={busyKey === "ml-inference-consent"}
                    onClick={async () => {
                      try {
                        setBusyKey("ml-inference-consent");
                        const updated = await updateMlInferenceConsent({
                          granted: !mlInferenceConsent.granted,
                          policyVersion: mlInferenceConsent.currentPolicyVersion,
                          source: "privacy_center",
                        });
                        setMlInferenceConsent(updated);
                        toast.success(ui("privacyCenter.mlInferenceSaved"));
                      } catch (err: unknown) {
                        toast.error(
                          resolveRequestError(err, ui("privacyCenter.consentUpdateFailed"))
                        );
                      } finally {
                        setBusyKey(null);
                      }
                    }}
                  >
                    {mlInferenceConsent.granted
                      ? ui("privacyCenter.mlInferenceOptOut")
                      : ui("privacyCenter.mlInferenceOptIn")}
                  </button>
                </div>
              </article>
            )}

            <div className="privacy-group">
              <h3>{ui("privacyCenter.ownedTasksHeading")}</h3>
              {consents.ownedTasks.length === 0 ? (
                <p>{ui("privacyCenter.noOwnedTasks")}</p>
              ) : (
                <div className="privacy-cards-stack">
                  {consents.ownedTasks.map((item) => (
                    <article key={`owned-${item.taskId}`} className="privacy-list-item">
                      <div>
                        <strong>{item.taskTitle}</strong>
                        <p>
                          {renderStatusLabel(item.currentStatus)} ·{" "}
                          {item.policyVersion ?? item.currentPolicyVersion}
                          {item.lastChangedAtUtc ? ` · ${formatUtc(item.lastChangedAtUtc, language)}` : ""}
                        </p>
                      </div>
                      <div className="privacy-item-actions">
                        <Link className="secondary-button" to={`/tasks/${item.taskId}`}>
                          {ui("privacyCenter.openTask")}
                        </Link>
                        {item.canGrant && (
                          <button
                            type="button"
                            className="primary-button"
                            disabled={busyKey === `owned:${item.taskId}`}
                            onClick={() =>
                              void handleOwnedConsent(
                                item.taskId,
                                true,
                                item.taskVersion,
                                item.currentPolicyVersion
                              )
                            }
                          >
                            {ui("privacyCenter.grantConsent")}
                          </button>
                        )}
                        {item.canWithdraw && (
                          <button
                            type="button"
                            className="secondary-button"
                            disabled={busyKey === `owned:${item.taskId}`}
                            onClick={() =>
                              void handleOwnedConsent(
                                item.taskId,
                                false,
                                item.taskVersion,
                                item.currentPolicyVersion
                              )
                            }
                          >
                            {ui("privacyCenter.withdrawConsent")}
                          </button>
                        )}
                      </div>
                    </article>
                  ))}
                </div>
              )}
            </div>

            <div className="privacy-group">
              <h3>{ui("privacyCenter.collaborativeTasksHeading")}</h3>
              {consents.collaborativeTasks.length === 0 ? (
                <p>{ui("privacyCenter.noCollaborativeTasks")}</p>
              ) : (
                <div className="privacy-cards-stack">
                  {consents.collaborativeTasks.map((item) => (
                    <article key={`collab-${item.taskId}`} className="privacy-list-item">
                      <div>
                        <strong>{item.taskTitle}</strong>
                        <p>
                          {item.accessLevel} · {renderStatusLabel(item.currentStatus)} ·{" "}
                          {item.policyVersion ?? item.currentPolicyVersion}
                        </p>
                      </div>
                      <div className="privacy-item-actions">
                        <Link className="secondary-button" to={`/tasks/${item.taskId}`}>
                          {ui("privacyCenter.openTask")}
                        </Link>
                        {item.canGrant && (
                          <button
                            type="button"
                            className="primary-button"
                            disabled={busyKey === `collab:${item.taskId}`}
                            onClick={() =>
                              void handleCollaborativeConsent(
                                item.taskId,
                                true,
                                item.taskVersion,
                                item.currentPolicyVersion
                              )
                            }
                          >
                            {ui("privacyCenter.grantConsent")}
                          </button>
                        )}
                        {item.canWithdraw && (
                          <button
                            type="button"
                            className="secondary-button"
                            disabled={busyKey === `collab:${item.taskId}`}
                            onClick={() =>
                              void handleCollaborativeConsent(
                                item.taskId,
                                false,
                                item.taskVersion,
                                item.currentPolicyVersion
                              )
                            }
                          >
                            {ui("privacyCenter.withdrawConsent")}
                          </button>
                        )}
                      </div>
                    </article>
                  ))}
                </div>
              )}
            </div>

            <div className="privacy-group">
              <h3>{ui("privacyCenter.participationHeading")}</h3>
              {consents.participationPeriods.length === 0 ? (
                <p>{ui("privacyCenter.noParticipationPeriods")}</p>
              ) : (
                <div className="privacy-cards-stack">
                  {consents.participationPeriods.map((item) => (
                    <article key={`part-${item.subTaskAssignmentId}`} className="privacy-list-item">
                      <div>
                        <strong>
                          {item.taskTitle} / {item.subTaskTitle} (#{item.subTaskAssignmentId})
                        </strong>
                        <p>
                          {renderStatusLabel(item.status)} ·{" "}
                          {item.eligibleForMlCollection
                            ? ui("privacyCenter.eligibleLabel")
                            : ui("privacyCenter.ineligibleLabel")}
                        </p>
                      </div>
                      <div className="privacy-item-actions">
                        <Link
                          className="secondary-button"
                          to={`/tasks/${item.taskId}/subtasks/${item.subTaskId}`}
                        >
                          {ui("privacyCenter.openSubTask")}
                        </Link>
                        {item.canGrant && (
                          <button
                            type="button"
                            className="primary-button"
                            disabled={busyKey === `part:${item.subTaskAssignmentId}`}
                            onClick={() =>
                              void handleParticipationConsent(
                                item.taskId,
                                item.subTaskId,
                                item.subTaskAssignmentId,
                                true,
                                item.subTaskVersion,
                                item.currentPolicyVersion
                              )
                            }
                          >
                            {ui("privacyCenter.grantConsent")}
                          </button>
                        )}
                        {item.canWithdraw && (
                          <button
                            type="button"
                            className="secondary-button"
                            disabled={busyKey === `part:${item.subTaskAssignmentId}`}
                            onClick={() =>
                              void handleParticipationConsent(
                                item.taskId,
                                item.subTaskId,
                                item.subTaskAssignmentId,
                                false,
                                item.subTaskVersion,
                                item.currentPolicyVersion
                              )
                            }
                          >
                            {ui("privacyCenter.withdrawConsent")}
                          </button>
                        )}
                      </div>
                    </article>
                  ))}
                </div>
              )}
            </div>
          </section>
        )}

        {historyPage && activeTab === "history" && (
          <section
            id="privacy-panel-history"
            role="tabpanel"
            aria-labelledby="privacy-tab-history"
            className="account-section"
          >
            <div className="account-section__heading">
              <h2>{ui("privacyCenter.historyTitle")}</h2>
              <p>{ui("privacyCenter.historySummary")}</p>
            </div>

            {historyPage.items.length === 0 ? (
              <p>{ui("privacyCenter.noActivityYet")}</p>
            ) : (
              <>
                <div className="privacy-cards-stack">
                  {historyPage.items.map((item) => (
                    <article key={item.eventId} className="privacy-list-item">
                      <div>
                        <strong>{item.eventType}</strong>
                        <p>
                          {item.scope} · {item.status}
                          {item.policyVersion ? ` · ${item.policyVersion}` : ""} · {item.details}
                        </p>
                      </div>
                      <span>{formatUtc(item.occurredAtUtc, language)}</span>
                    </article>
                  ))}
                </div>

                <div className="privacy-pagination">
                  <button
                    type="button"
                    className="secondary-button"
                    disabled={historyPage.page <= 1}
                    onClick={() => setPage((p) => Math.max(1, p - 1))}
                  >
                    {ui("privacyCenter.previousPage")}
                  </button>
                  <span>
                    {ui("privacyCenter.pageIndicator")
                      .replace("{page}", String(historyPage.page))
                      .replace("{totalPages}", String(Math.max(1, historyPage.totalPages)))
                      .replace("{totalCount}", String(historyPage.totalCount))}
                  </span>
                  <button
                    type="button"
                    className="secondary-button"
                    disabled={historyPage.page >= historyPage.totalPages}
                    onClick={() => setPage((p) => p + 1)}
                  >
                    {ui("privacyCenter.nextPage")}
                  </button>
                </div>
              </>
            )}
          </section>
        )}

        {activeTab === "policies" && (
          <section
            id="privacy-panel-policies"
            role="tabpanel"
            aria-labelledby="privacy-tab-policies"
            className="account-section"
          >
            <div className="account-section__heading">
              <h2>{ui("privacyCenter.policiesTitle")}</h2>
              <p>{ui("privacyCenter.policiesSummary")}</p>
            </div>

            <div className="privacy-cards-stack">
              {policies.map((doc) => (
                <article key={doc.policyType} className="privacy-detail-card">
                  <div className="privacy-detail-card__header">
                    <div>
                      <h3>
                        {doc.title} ({doc.version})
                      </h3>
                      <p className="privacy-meta-line">
                        {ui("privacyCenter.publishedAt")}: {formatUtc(doc.publishedAtUtc, language)}
                      </p>
                    </div>
                    <span
                      className={
                        doc.acknowledgedCurrentVersion
                          ? "privacy-badge privacy-badge--ok"
                          : "privacy-badge privacy-badge--pending"
                      }
                    >
                      {doc.acknowledgedCurrentVersion
                        ? ui("privacyCenter.acknowledgedBadge")
                        : ui("privacyCenter.pendingBadge")}
                    </span>
                  </div>
                  {doc.requiresLegalReview && (
                    <p className="register-policy-preview__badge">{doc.legalReviewNotice}</p>
                  )}
                  <p>{doc.summary}</p>
                  {doc.currentVersionAcknowledgedAtUtc && (
                    <p className="privacy-meta-line">
                      {ui("privacyCenter.acknowledgedAt")}:{" "}
                      {formatUtc(doc.currentVersionAcknowledgedAtUtc, language)}
                    </p>
                  )}
                  <div className="privacy-item-actions">
                    <button
                      type="button"
                      className="secondary-button"
                      onClick={(event) => {
                        lastTriggerRef.current = event.currentTarget;
                        setSelectedPolicy(doc);
                      }}
                    >
                      {ui("privacyCenter.viewDocument")}
                    </button>
                    {!doc.acknowledgedCurrentVersion && (
                      <button
                        type="button"
                        className="primary-button"
                        disabled={busyKey === `ack:${doc.policyType}:${doc.version}`}
                        onClick={() => void handleAcknowledgePolicy(doc)}
                      >
                        {busyKey === `ack:${doc.policyType}:${doc.version}`
                          ? ui("privacyCenter.acknowledging")
                          : ui("privacyCenter.acknowledgePolicy")}
                      </button>
                    )}
                  </div>
                </article>
              ))}
            </div>
          </section>
        )}

        {activeTab === "my-data" && (
          <section
            id="privacy-panel-my-data"
            role="tabpanel"
            aria-labelledby="privacy-tab-my-data"
            className="account-section"
          >
            <div className="account-section__heading">
              <h2>{ui("privacyCenter.myDataTitle")}</h2>
              <p>{ui("privacyCenter.myDataSummary")}</p>
              <p className="privacy-meta-line">{ui("privacyCenter.myDataScopeNote")}</p>
            </div>

            <div className="privacy-item-actions" style={{ marginBottom: "1rem" }}>
              <button
                type="button"
                className="primary-button"
                disabled={busyKey === "dsar:request"}
                onClick={async () => {
                  try {
                    setBusyKey("dsar:request");
                    await requestPersonalDataExport();
                    trackFeatureUsed("dsar_export_request");
                    toast.success(ui("privacyCenter.exportQueued"));
                    await loadAll(page);
                  } catch (err: unknown) {
                    toast.error(resolveRequestError(err, ui("privacyCenter.exportFailed")));
                  } finally {
                    setBusyKey(null);
                  }
                }}
              >
                {busyKey === "dsar:request"
                  ? ui("privacyCenter.requestingExport")
                  : ui("privacyCenter.requestExport")}
              </button>
            </div>

            {exportHistory && exportHistory.items.length > 0 ? (
              <>
                <div className="privacy-group">
                  <h3>{ui("privacyCenter.currentExportHeading")}</h3>
                  {(() => {
                    const latest: PersonalDataExportRequest = exportHistory.items[0];
                    const statusText =
                      latest.status === "Pending"
                        ? ui("privacyCenter.exportStatusPending")
                        : latest.status === "Processing"
                          ? ui("privacyCenter.exportStatusProcessing")
                          : latest.status === "Ready"
                            ? ui("privacyCenter.exportStatusReady")
                            : latest.status === "Failed"
                              ? ui("privacyCenter.exportStatusFailed")
                              : latest.status === "Expired"
                                ? ui("privacyCenter.exportStatusExpired")
                                : ui("privacyCenter.exportStatusCancelled");
                    return (
                      <article className="privacy-detail-card">
                        <div className="privacy-detail-card__header">
                          <div>
                            <strong>{statusText}</strong>
                            <p className="privacy-meta-line">
                              {ui("privacyCenter.exportRequestedAt")}:{" "}
                              {formatUtc(latest.requestedAtUtc, language)}
                            </p>
                          </div>
                          <span className="privacy-badge">{latest.schemaVersion}</span>
                        </div>
                        {latest.expiresAtUtc && (
                          <p className="privacy-meta-line">
                            {ui("privacyCenter.exportExpiresAt")}:{" "}
                            {formatUtc(latest.expiresAtUtc, language)}
                          </p>
                        )}
                        {latest.archiveSizeBytes !== null && (
                          <p className="privacy-meta-line">
                            {ui("privacyCenter.exportSizeLabel")}: {latest.archiveSizeBytes} B
                          </p>
                        )}
                        {latest.archiveSha256 && (
                          <p className="privacy-meta-line">
                            {ui("privacyCenter.exportShaLabel")}: {latest.archiveSha256.slice(0, 16)}…
                          </p>
                        )}
                        <div className="privacy-item-actions">
                          {latest.canDownload && (
                            <button
                              type="button"
                              className="primary-button"
                              disabled={busyKey === `dsar:download:${latest.id}`}
                              onClick={async () => {
                                try {
                                  setBusyKey(`dsar:download:${latest.id}`);
                                  const file = await downloadPersonalDataExport(latest.id);
                                  const url = URL.createObjectURL(file.blob);
                                  const anchor = document.createElement("a");
                                  anchor.href = url;
                                  anchor.download = file.fileName;
                                  document.body.appendChild(anchor);
                                  anchor.click();
                                  anchor.remove();
                                  URL.revokeObjectURL(url);
                                  toast.success(ui("privacyCenter.downloadStarted"));
                                } catch (err: unknown) {
                                  toast.error(
                                    resolveRequestError(err, ui("privacyCenter.downloadFailed"))
                                  );
                                  await loadAll(page);
                                } finally {
                                  setBusyKey(null);
                                }
                              }}
                            >
                              {busyKey === `dsar:download:${latest.id}`
                                ? ui("privacyCenter.downloadingExport")
                                : ui("privacyCenter.downloadExport")}
                            </button>
                          )}
                          {latest.canCancel && (
                            <button
                              type="button"
                              className="secondary-button"
                              disabled={busyKey === `dsar:cancel:${latest.id}`}
                              onClick={async () => {
                                try {
                                  setBusyKey(`dsar:cancel:${latest.id}`);
                                  await cancelPersonalDataExport(latest.id);
                                  toast.success(ui("privacyCenter.exportCancelled"));
                                  await loadAll(page);
                                } catch (err: unknown) {
                                  toast.error(
                                    resolveRequestError(err, ui("privacyCenter.exportFailed"))
                                  );
                                } finally {
                                  setBusyKey(null);
                                }
                              }}
                            >
                              {ui("privacyCenter.cancelExport")}
                            </button>
                          )}
                        </div>
                      </article>
                    );
                  })()}
                </div>

                {exportHistory.items.length > 1 && (
                  <div className="privacy-group">
                    <h3>{ui("privacyCenter.previousExportsHeading")}</h3>
                    <div className="privacy-cards-stack">
                      {exportHistory.items.slice(1).map((item) => (
                        <article key={item.id} className="privacy-list-item">
                          <div>
                            <strong>{item.status}</strong>
                            <p>
                              {formatUtc(item.requestedAtUtc, language)}
                              {item.expiresAtUtc
                                ? ` · ${ui("privacyCenter.exportExpiresAt")}: ${formatUtc(item.expiresAtUtc, language)}`
                                : ""}
                            </p>
                          </div>
                        </article>
                      ))}
                    </div>
                  </div>
                )}
              </>
            ) : (
              <p>{ui("privacyCenter.noExportsYet")}</p>
            )}
          </section>
        )}
      </div>

      {selectedPolicy && (
        <div
          className="privacy-modal-backdrop"
          role="presentation"
          onClick={(event) => {
            if (event.target === event.currentTarget) {
              setSelectedPolicy(null);
              lastTriggerRef.current?.focus();
            }
          }}
        >
          <div
            className="privacy-modal"
            role="dialog"
            aria-modal="true"
            aria-labelledby="privacy-policy-modal-title"
          >
            <div className="privacy-modal__header">
              <div>
                <h2 id="privacy-policy-modal-title">
                  {selectedPolicy.title} ({selectedPolicy.version})
                </h2>
                <p className="privacy-meta-line">
                  {ui("privacyCenter.publishedAt")}: {formatUtc(selectedPolicy.publishedAtUtc, language)}
                </p>
              </div>
              <button
                ref={modalCloseRef}
                type="button"
                className="secondary-button"
                onClick={() => {
                  setSelectedPolicy(null);
                  lastTriggerRef.current?.focus();
                }}
              >
                {ui("privacyCenter.closeModal")}
              </button>
            </div>
            {selectedPolicy.requiresLegalReview && (
              <p className="register-policy-preview__badge">{selectedPolicy.legalReviewNotice}</p>
            )}
            <p>{selectedPolicy.summary}</p>
            <div className="privacy-modal__sections">
              {selectedPolicy.sections.map((section) => (
                <section key={section.heading}>
                  <h3>{section.heading}</h3>
                  <p>{section.body}</p>
                </section>
              ))}
            </div>
            <div className="privacy-modal__history">
              <h3>{ui("privacyCenter.ackHistoryHeading")}</h3>
              {selectedPolicy.acknowledgmentHistory.length === 0 ? (
                <p>{ui("privacyCenter.noAckHistory")}</p>
              ) : (
                <ul>
                  {selectedPolicy.acknowledgmentHistory.map((ack) => (
                    <li key={`${ack.policyType}-${ack.policyVersion}`}>
                      {ack.policyVersion} · {formatUtc(ack.acknowledgedAtUtc, language)} ({ack.source})
                    </li>
                  ))}
                </ul>
              )}
            </div>
          </div>
        </div>
      )}
    </main>
  );
}
