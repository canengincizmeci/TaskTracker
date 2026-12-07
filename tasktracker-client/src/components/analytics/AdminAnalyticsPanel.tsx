import { useCallback, useEffect, useState } from "react";
import {
  getAdminEngagementAnalytics,
  getAdminFeatureAdoption,
  getAdminFunnels,
  getAdminPipelineHealth,
  getAdminRetention,
  getAdminSecurityAudit,
  getAdminSystemPerformance,
  getAdminWorkflowAnalytics,
  getProductAnalyticsAdminSummary,
  type AdminEngagementAnalytics,
  type AdminFeatureAdoption,
  type AdminFunnels,
  type AdminPipelineHealth,
  type AdminRetention,
  type AdminSecurityAudit,
  type AdminSystemPerformance,
  type AdminWorkflowAnalytics,
  type ProductAnalyticsAdminSummary,
} from "../../api/privacyService";
import { useUiText } from "../../i18n/uiText";
import AnalyticsBarChart from "./AnalyticsBarChart";
import AnalyticsFunnelChart from "./AnalyticsFunnelChart";
import AnalyticsLineChart from "./AnalyticsLineChart";
import AnalyticsRetentionHeatmap from "./AnalyticsRetentionHeatmap";

export type AnalyticsSectionTab =
  | "overview"
  | "engagement"
  | "features"
  | "workflows"
  | "funnels"
  | "performance"
  | "security"
  | "pipeline";

type RangePreset = 7 | 30 | 90 | "custom";

function formatPct(value: number | null): string {
  return value === null ? "—" : `${(value * 100).toFixed(1)}%`;
}

function formatNum(value: number | null, suffix = ""): string {
  return value === null ? "—" : `${value}${suffix}`;
}

function computeIsoWindow(preset: RangePreset, customFrom: string, customTo: string): { fromIso: string; toIso: string } | null {
  if (preset !== "custom") {
    const to = new Date();
    const from = new Date(to.getTime() - preset * 24 * 60 * 60 * 1000);
    return { fromIso: from.toISOString(), toIso: to.toISOString() };
  }
  if (!customFrom || !customTo) return null;
  const from = new Date(`${customFrom}T00:00:00.000Z`);
  const to = new Date(`${customTo}T23:59:59.999Z`);
  if (Number.isNaN(from.getTime()) || Number.isNaN(to.getTime()) || from >= to) return null;
  const diffDays = (to.getTime() - from.getTime()) / (24 * 60 * 60 * 1000);
  if (diffDays > 366) return null;
  return { fromIso: from.toISOString(), toIso: to.toISOString() };
}

export default function AdminAnalyticsPanel() {
  const ui = useUiText();
  const [activeTab, setActiveTab] = useState<AnalyticsSectionTab>("overview");
  const [preset, setPreset] = useState<RangePreset>(7);
  const [customFrom, setCustomFrom] = useState("");
  const [customTo, setCustomTo] = useState("");
  const [rangeError, setRangeError] = useState("");
  const [appliedWindow, setAppliedWindow] = useState<{ fromIso: string; toIso: string }>(() => {
    const to = new Date();
    const from = new Date(to.getTime() - 7 * 24 * 60 * 60 * 1000);
    return { fromIso: from.toISOString(), toIso: to.toISOString() };
  });

  const [funnelWindowDays, setFunnelWindowDays] = useState(14);
  const [securityFilter, setSecurityFilter] = useState("");
  const [securityPage, setSecurityPage] = useState(1);

  const [loading, setLoading] = useState(false);
  const [loadError, setLoadError] = useState("");

  const [overview, setOverview] = useState<ProductAnalyticsAdminSummary | null>(null);
  const [engagement, setEngagement] = useState<AdminEngagementAnalytics | null>(null);
  const [features, setFeatures] = useState<AdminFeatureAdoption | null>(null);
  const [workflows, setWorkflows] = useState<AdminWorkflowAnalytics | null>(null);
  const [funnels, setFunnels] = useState<AdminFunnels | null>(null);
  const [retention, setRetention] = useState<AdminRetention | null>(null);
  const [performance, setPerformance] = useState<AdminSystemPerformance | null>(null);
  const [security, setSecurity] = useState<AdminSecurityAudit | null>(null);
  const [pipeline, setPipeline] = useState<AdminPipelineHealth | null>(null);

  const fetchTab = useCallback(
    async (
      tab: AnalyticsSectionTab,
      win: { fromIso: string; toIso: string },
      fWindow: number,
      secFilter: string,
      secPage: number,
      signal?: AbortSignal
    ) => {
      setLoading(true);
      setLoadError("");
      try {
        if (tab === "overview") {
          setOverview(await getProductAnalyticsAdminSummary(win.fromIso, win.toIso, signal));
        } else if (tab === "engagement") {
          setEngagement(await getAdminEngagementAnalytics(win.fromIso, win.toIso, signal));
        } else if (tab === "features") {
          setFeatures(await getAdminFeatureAdoption(win.fromIso, win.toIso, signal));
        } else if (tab === "workflows") {
          setWorkflows(await getAdminWorkflowAnalytics(win.fromIso, win.toIso, signal));
        } else if (tab === "funnels") {
          const [fn, ret] = await Promise.all([
            getAdminFunnels(win.fromIso, win.toIso, fWindow, signal),
            getAdminRetention(win.fromIso, win.toIso, signal),
          ]);
          if (signal?.aborted) return;
          setFunnels(fn);
          setRetention(ret);
        } else if (tab === "performance") {
          setPerformance(await getAdminSystemPerformance(win.fromIso, win.toIso, signal));
        } else if (tab === "security") {
          setSecurity(await getAdminSecurityAudit(win.fromIso, win.toIso, secFilter, secPage, 20, signal));
        } else if (tab === "pipeline") {
          setPipeline(await getAdminPipelineHealth(signal));
        }
      } catch {
        if (!signal?.aborted) setLoadError(ui("admin.analytics.loadError"));
      } finally {
        if (!signal?.aborted) setLoading(false);
      }
    },
    [ui]
  );

  useEffect(() => {
    const controller = new AbortController();
    const timer = window.setTimeout(() => {
      void fetchTab(activeTab, appliedWindow, funnelWindowDays, securityFilter, securityPage, controller.signal);
    }, 0);
    return () => {
      window.clearTimeout(timer);
      controller.abort();
    };
  }, [activeTab, appliedWindow, fetchTab, funnelWindowDays, securityFilter, securityPage]);

  const selectPreset = (days: 7 | 30 | 90) => {
    setPreset(days);
    setRangeError("");
    const next = computeIsoWindow(days, "", "");
    if (next) setAppliedWindow(next);
  };

  const applyCustomRange = () => {
    const next = computeIsoWindow("custom", customFrom, customTo);
    if (!next) {
      setRangeError(ui("admin.analytics.invalidRange"));
      return;
    }
    setPreset("custom");
    setRangeError("");
    setAppliedWindow(next);
  };

  const tabs: { id: AnalyticsSectionTab; label: string }[] = [
    { id: "overview", label: ui("admin.analytics.tabOverview") },
    { id: "engagement", label: ui("admin.analytics.tabEngagement") },
    { id: "features", label: ui("admin.analytics.tabFeatures") },
    { id: "workflows", label: ui("admin.analytics.tabWorkflows") },
    { id: "funnels", label: ui("admin.analytics.tabFunnelsRetention") },
    { id: "performance", label: ui("admin.analytics.tabPerformance") },
    { id: "security", label: ui("admin.analytics.tabSecurity") },
    { id: "pipeline", label: ui("admin.analytics.tabPipeline") },
  ];

  const unavail = ui("admin.unavailableMetric");

  return (
    <section className="admin-full-list-card" aria-labelledby="admin-pa-title" style={{ marginTop: "1.5rem" }}>
      <div className="admin-list-header">
        <div>
          <p className="eyebrow">{ui("admin.productAnalyticsHeading")}</p>
          <h2 id="admin-pa-title">{ui("admin.productAnalyticsHeading")}</h2>
          <p className="privacy-meta-line">{ui("admin.productAnalyticsSubtitle")}</p>
        </div>
        <div className="analytics-range-bar">
          <button type="button" className={preset === 7 ? "primary-button" : "secondary-button"} onClick={() => selectPreset(7)}>
            {ui("admin.range7d")}
          </button>
          <button type="button" className={preset === 30 ? "primary-button" : "secondary-button"} onClick={() => selectPreset(30)}>
            {ui("admin.range30d")}
          </button>
          <button type="button" className={preset === 90 ? "primary-button" : "secondary-button"} onClick={() => selectPreset(90)}>
            {ui("admin.analytics.range90d")}
          </button>
          <div className="analytics-custom-range">
            <input type="date" aria-label="From date" value={customFrom} onChange={(e) => setCustomFrom(e.target.value)} />
            <input type="date" aria-label="To date" value={customTo} onChange={(e) => setCustomTo(e.target.value)} />
            <button type="button" className="secondary-button" onClick={applyCustomRange}>
              {ui("admin.analytics.applyRange")}
            </button>
          </div>
        </div>
      </div>

      {rangeError && <p className="admin-error-box" role="alert">{rangeError}</p>}

      <nav className="analytics-tabs" aria-label={ui("admin.productAnalyticsHeading")}>
        {tabs.map((tab) => (
          <button
            key={tab.id}
            type="button"
            className={`analytics-tab-btn ${activeTab === tab.id ? "analytics-tab-btn--active" : ""}`}
            onClick={() => setActiveTab(tab.id)}
          >
            {tab.label}
          </button>
        ))}
      </nav>

      {loading && <p className="privacy-meta-line" style={{ marginTop: "1rem" }}>{ui("admin.analytics.loading")}</p>}

      {loadError && (
        <div className="admin-error-box" role="alert" style={{ marginTop: "1rem" }}>
          <span>{loadError}</span>
          <button
            type="button"
            className="secondary-button"
            onClick={() => void fetchTab(activeTab, appliedWindow, funnelWindowDays, securityFilter, securityPage)}
          >
            {ui("common.tryAgain")}
          </button>
        </div>
      )}

      {!loading && !loadError && activeTab === "overview" && overview && (
        !overview.productAnalyticsStoreConfigured ? (
          <div className="admin-empty-state"><strong>{ui("admin.storeNotConfigured")}</strong></div>
        ) : (
          <>
            <div className="admin-metrics-grid" style={{ marginTop: "1rem" }}>
              <div className="admin-metric-card"><span>{ui("admin.dau")}</span><strong>{overview.dailyActiveUsers}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.wau")}</span><strong>{overview.weeklyActiveUsers}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.mau")}</span><strong>{overview.monthlyActiveUsers}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.registrations")}</span><strong>{overview.newRegistrations}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.sessions")}</span><strong>{overview.sessionCount}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.pageViews")}</span><strong>{overview.pageViewCount}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.taskRatio")}</span><strong>{overview.taskCompletionRatio === null ? unavail : `${(overview.taskCompletionRatio * 100).toFixed(1)}%`}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.apiErrorRate")}</span><strong>{overview.apiErrorRate === null ? unavail : `${(overview.apiErrorRate * 100).toFixed(2)}%`}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.apiLatency")}</span><strong>{overview.apiLatencyP50Ms} / {overview.apiLatencyP95Ms} / {overview.apiLatencyP99Ms} ms</strong></div>
            </div>
            <div className="analytics-charts-grid">
              <AnalyticsBarChart
                title={ui("admin.topPages")}
                items={overview.topPages.map((p) => ({ label: p.key, count: p.count }))}
                emptyText={ui("admin.analytics.empty")}
              />
              <AnalyticsBarChart
                title={ui("admin.featureAdoption")}
                items={overview.featureAdoption.map((f) => ({ label: f.key, count: f.count }))}
                emptyText={ui("admin.analytics.empty")}
              />
            </div>
          </>
        )
      )}

      {!loading && !loadError && activeTab === "engagement" && engagement && (
        !engagement.configured ? (
          <div className="admin-empty-state"><strong>{ui("admin.storeNotConfigured")}</strong></div>
        ) : (
          <>
            <p className="privacy-meta-line" style={{ marginTop: "0.75rem" }}>{engagement.activeUserDefinition}</p>
            <div className="admin-metrics-grid" style={{ marginTop: "0.75rem" }}>
              <div className="admin-metric-card"><span>{ui("admin.dau")}</span><strong>{engagement.dailyActiveUsers}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.wau")}</span><strong>{engagement.weeklyActiveUsers}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.mau")}</span><strong>{engagement.monthlyActiveUsers}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.analytics.dauMau")}</span><strong>{formatPct(engagement.dauMauRatio)}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.registrations")}</span><strong>{engagement.platformNewRegistrations}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.returningUsers")}</span><strong>{engagement.returningUsers}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.sessions")}</span><strong>{engagement.totalSessions}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.analytics.sessionsPerUser")}</span><strong>{formatNum(engagement.sessionsPerActiveUser)}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.avgSessionDuration")}</span><strong>{engagement.averageSessionDurationSeconds}s</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.analytics.medianSessionDuration")}</span><strong>{engagement.medianSessionDurationSeconds}s</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.pageViews")}</span><strong>{engagement.pageViews}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.analytics.pagesPerSession")}</span><strong>{formatNum(engagement.pagesPerSession)}</strong></div>
            </div>
            <div className="analytics-charts-grid">
              <AnalyticsLineChart title={ui("admin.analytics.activeUserTrend")} points={engagement.activeUserTrend} emptyText={ui("admin.analytics.empty")} />
              <AnalyticsBarChart
                title={ui("admin.analytics.sessionTerminationBreakdown")}
                items={[
                  { label: ui("admin.analytics.explicitEnded"), count: engagement.explicitEndedSessions },
                  { label: ui("admin.analytics.observedActivityOnly"), count: engagement.observedActivityOnlySessions },
                  { label: ui("admin.analytics.inactivityEstimated"), count: engagement.inactivityEstimatedSessions },
                ]}
                emptyText={ui("admin.analytics.empty")}
              />
            </div>
          </>
        )
      )}

      {!loading && !loadError && activeTab === "features" && features && (
        !features.configured ? (
          <div className="admin-empty-state"><strong>{ui("admin.storeNotConfigured")}</strong></div>
        ) : (
          <>
            <div className="admin-metrics-grid" style={{ marginTop: "1rem" }}>
              <div className="admin-metric-card"><span>{ui("admin.searchUsage")}</span><strong>{features.searchCount} ({features.searchNoResultsCount})</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.analytics.searchResultRate")}</span><strong>{formatPct(features.searchResultRate)}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.analytics.searchNoResultRate")}</span><strong>{formatPct(features.searchNoResultRate)}</strong></div>
            </div>
            <div className="analytics-charts-grid">
              <AnalyticsLineChart title={ui("admin.analytics.featureTrend")} points={features.featureTrend} emptyText={ui("admin.analytics.empty")} />
              <div className="analytics-chart-card">
                <h3>{ui("admin.analytics.featureTable")}</h3>
                {features.features.length === 0 ? (
                  <p className="privacy-meta-line">{ui("admin.analytics.empty")}</p>
                ) : (
                  <div className="analytics-table-scroll">
                    <table className="analytics-table">
                      <thead>
                        <tr>
                          <th>{ui("admin.analytics.featureName")}</th>
                          <th>{ui("admin.analytics.usageCount")}</th>
                          <th>{ui("admin.analytics.uniqueUsers")}</th>
                          <th>{ui("admin.analytics.adoptionRate")}</th>
                          <th>{ui("admin.analytics.firstTimeUsers")}</th>
                          <th>{ui("admin.analytics.repeatUsers")}</th>
                        </tr>
                      </thead>
                      <tbody>
                        {features.features.map((f) => (
                          <tr key={f.feature}>
                            <td>{f.feature}</td>
                            <td>{f.usageCount}</td>
                            <td>{f.uniqueUsers}</td>
                            <td>{formatPct(f.adoptionRate)}</td>
                            <td>{f.firstTimeUsers}</td>
                            <td>{f.repeatUsers}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}
              </div>
            </div>
          </>
        )
      )}

      {!loading && !loadError && activeTab === "workflows" && workflows && (
        !workflows.configured ? (
          <div className="admin-empty-state"><strong>{ui("admin.storeNotConfigured")}</strong></div>
        ) : (
          <>
            <div className="admin-metrics-grid" style={{ marginTop: "1rem" }}>
              <div className="admin-metric-card"><span>{ui("admin.taskRatio")}</span><strong>{workflows.taskActivityRatio === null ? unavail : `${(workflows.taskActivityRatio * 100).toFixed(1)}% (${workflows.tasksCompleted}/${workflows.tasksCreated})`}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.analytics.taskCohortCompletion")}</span><strong>{workflows.taskCohortCompletionRate === null ? unavail : `${(workflows.taskCohortCompletionRate * 100).toFixed(1)}% (n=${workflows.taskCohortSampleSize})`}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.analytics.tasksReopenedArchived")}</span><strong>{workflows.tasksReopened} / {workflows.tasksArchived}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.subtaskProgress")}</span><strong>{workflows.subTasksApproved} / {workflows.subTasksCreated}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.analytics.subtaskAssignments")}</span><strong>{workflows.subTasksAssigned} / {workflows.subTasksReassigned}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.analytics.subtaskSubmissionsReviews")}</span><strong>{workflows.subTasksSubmitted} / {workflows.subTaskRevisionRequests} / {workflows.subTasksApproved}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.analytics.revisionFrequency")}</span><strong>{formatNum(workflows.revisionFrequencyPerSubmission)}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.analytics.invitationsBreakdown")}</span><strong>{workflows.invitationsSent} / {workflows.invitationsAccepted} / {workflows.invitationsRejected}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.analytics.workspacesBreakdown")}</span><strong>{workflows.workspacesCreated} / {workflows.workspacesJoined} / {workflows.workspacesLeft}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.collaborationActivity")}</span><strong>{workflows.collaborationFrequency}</strong></div>
            </div>
            <div className="analytics-chart-card" style={{ marginTop: "1rem" }}>
              <h3>{ui("admin.analytics.workflowTimings")}</h3>
              <div className="admin-metrics-grid">
                <div className="admin-metric-card">
                  <span>{ui("admin.analytics.timeToCompletion")}</span>
                  <strong>{workflows.timeToTaskCompletion.available ? `${workflows.timeToTaskCompletion.medianSeconds}s (n=${workflows.timeToTaskCompletion.sampleSize})` : unavail}</strong>
                </div>
                <div className="admin-metric-card">
                  <span>{ui("admin.analytics.timeToFirstSubmission")}</span>
                  <strong>{workflows.timeToFirstSubmission.available ? `${workflows.timeToFirstSubmission.medianSeconds}s (n=${workflows.timeToFirstSubmission.sampleSize})` : unavail}</strong>
                </div>
                <div className="admin-metric-card">
                  <span>{ui("admin.analytics.timeToApproval")}</span>
                  <strong>{workflows.timeToApproval.available ? `${workflows.timeToApproval.medianSeconds}s (n=${workflows.timeToApproval.sampleSize})` : unavail}</strong>
                </div>
              </div>
            </div>
          </>
        )
      )}

      {!loading && !loadError && activeTab === "funnels" && (
        <>
          <div className="analytics-custom-range" style={{ marginTop: "1rem" }}>
            <label htmlFor="funnel-window-select">{ui("admin.analytics.funnelWindow")}:</label>
            <select
              id="funnel-window-select"
              className="analytics-select"
              value={funnelWindowDays}
              onChange={(e) => setFunnelWindowDays(Number(e.target.value))}
            >
              <option value={7}>7</option>
              <option value={14}>14</option>
              <option value={30}>30</option>
            </select>
          </div>
          {funnels && (
            <div className="analytics-charts-grid">
              {funnels.funnels.map((f) => (
                <AnalyticsFunnelChart key={f.funnelKey} funnel={f} unavailableLabel={unavail} />
              ))}
            </div>
          )}
          {retention && (
            <div className="analytics-chart-card" style={{ marginTop: "1rem" }}>
              <div className="analytics-chart-header">
                <h3>{ui("admin.analytics.retentionTitle")}</h3>
                <span className="privacy-meta-line">{ui("admin.returningUsers")}: {retention.returningActiveUsers}</span>
              </div>
              <p className="privacy-meta-line">{retention.populationLabel}</p>
              <AnalyticsRetentionHeatmap
                cohorts={retention.cohorts}
                labels={{
                  cohortDate: ui("admin.analytics.cohortDate"),
                  cohortSize: ui("admin.analytics.cohortSize"),
                  immature: ui("admin.analytics.immatureCohort"),
                  empty: ui("admin.analytics.empty"),
                }}
              />
            </div>
          )}
        </>
      )}

      {!loading && !loadError && activeTab === "performance" && performance && (
        !performance.configured ? (
          <div className="admin-empty-state"><strong>{ui("admin.storeNotConfigured")}</strong></div>
        ) : (
          <>
            <div className="admin-metrics-grid" style={{ marginTop: "1rem" }}>
              <div className="admin-metric-card"><span>{ui("admin.apiErrorRate")}</span><strong>{performance.requestVolume === 0 ? unavail : `${performance.successfulRequests} ok / ${performance.failedRequests} err (${performance.requestVolume})`}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.analytics.httpRates")}</span><strong>{formatPct(performance.http4xxRate)} / {formatPct(performance.http5xxRate)}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.apiLatency")}</span><strong>{performance.apiLatencyP50Ms} / {performance.apiLatencyP95Ms} / {performance.apiLatencyP99Ms} ms</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.validationAndClientErrors")}</span><strong>{performance.frontendErrorCount} / {performance.clientErrorCount}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.workerHealth")}</span><strong>{performance.workerRetryCount} / {performance.workerFailureCount}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.analytics.dependencyFailures")}</span><strong>{performance.dependencyFailureCount}</strong></div>
            </div>
            <div className="analytics-charts-grid">
              <div className="analytics-chart-card">
                <h3>{ui("admin.analytics.endpointLatencies")}</h3>
                {performance.endpointLatencies.length === 0 ? (
                  <p className="privacy-meta-line">{ui("admin.analytics.empty")}</p>
                ) : (
                  <div className="analytics-table-scroll">
                    <table className="analytics-table">
                      <thead>
                        <tr><th>Endpoint</th><th>Req</th><th>Err</th><th>P50</th><th>P95</th><th>P99</th></tr>
                      </thead>
                      <tbody>
                        {performance.endpointLatencies.map((ep) => (
                          <tr key={ep.endpointCategory}>
                            <td>{ep.endpointCategory}</td>
                            <td>{ep.requestCount}</td>
                            <td>{ep.errorCount}</td>
                            <td>{ep.p50Ms}</td>
                            <td>{ep.p95Ms}</td>
                            <td>{ep.p99Ms}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}
              </div>
              <div className="analytics-chart-card">
                <h3>{ui("admin.analytics.pagePerfBreakdown")}</h3>
                {performance.pagePerformance.length === 0 ? (
                  <p className="privacy-meta-line">{ui("admin.analytics.empty")}</p>
                ) : (
                  <div className="analytics-table-scroll">
                    <table className="analytics-table">
                      <thead>
                        <tr><th>Source</th><th>N</th><th>Median (ms)</th><th>P95 (ms)</th><th>Median TTFB (ms)</th></tr>
                      </thead>
                      <tbody>
                        {performance.pagePerformance.map((pp) => (
                          <tr key={pp.navigationSource}>
                            <td>{pp.navigationSource}</td>
                            <td>{pp.sampleCount}</td>
                            <td>{pp.medianMs}</td>
                            <td>{pp.p95Ms}</td>
                            <td>{pp.medianTtfbMs === null ? "—" : pp.medianTtfbMs}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}
              </div>
            </div>
          </>
        )
      )}

      {!loading && !loadError && activeTab === "security" && security && (
        !security.configured ? (
          <div className="admin-empty-state"><strong>{ui("admin.storeNotConfigured")}</strong></div>
        ) : (
          <>
            <div className="admin-metrics-grid" style={{ marginTop: "1rem" }}>
              <div className="admin-metric-card"><span>auth_login_succeeded / failed</span><strong>{security.loginSucceededCount} / {security.loginFailedCount}</strong></div>
              <div className="admin-metric-card"><span>consent_updated</span><strong>{security.consentUpdatedCount}</strong></div>
              <div className="admin-metric-card"><span>{ui("admin.analytics.dsarEvents")}</span><strong>{security.dsarRequestedCount} / {security.dsarDownloadedCount}</strong></div>
            </div>
            <div className="analytics-custom-range" style={{ marginTop: "1rem" }}>
              <label htmlFor="security-filter-select">{ui("admin.analytics.securityFilter")}:</label>
              <select
                id="security-filter-select"
                className="analytics-select"
                value={securityFilter}
                onChange={(e) => { setSecurityFilter(e.target.value); setSecurityPage(1); }}
              >
                <option value="">{ui("admin.analytics.allSecurityEvents")}</option>
                <option value="auth_login_succeeded">auth_login_succeeded</option>
                <option value="auth_login_failed">auth_login_failed</option>
                <option value="consent_updated">consent_updated</option>
                <option value="dsar_export_requested">dsar_export_requested</option>
                <option value="dsar_export_downloaded">dsar_export_downloaded</option>
              </select>
            </div>
            <div className="analytics-table-scroll">
              <table className="analytics-table">
                <thead>
                  <tr><th>Timestamp (UTC)</th><th>Event</th><th>Source</th><th>Outcome</th></tr>
                </thead>
                <tbody>
                  {security.items.map((item) => (
                    <tr key={item.eventId}>
                      <td>{item.occurredAtUtc}</td>
                      <td>{item.eventType}</td>
                      <td>{item.source}</td>
                      <td>{item.outcome ?? "—"}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <div className="analytics-pagination">
              <button type="button" className="secondary-button" disabled={securityPage <= 1} onClick={() => setSecurityPage((p) => Math.max(1, p - 1))}>
                Prev
              </button>
              <span className="privacy-meta-line">
                {security.page} / {Math.max(1, Math.ceil(security.totalItems / security.pageSize))} ({security.totalItems})
              </span>
              <button
                type="button"
                className="secondary-button"
                disabled={securityPage * security.pageSize >= security.totalItems}
                onClick={() => setSecurityPage((p) => p + 1)}
              >
                Next
              </button>
            </div>
          </>
        )
      )}

      {!loading && !loadError && activeTab === "pipeline" && pipeline && (
        <>
          <div className="admin-metrics-grid" style={{ marginTop: "1rem" }}>
            <div className="admin-metric-card"><span>{ui("admin.analytics.dbConnectivity")} (Op / PA)</span><strong>{pipeline.operationalDbConnected ? "OK" : "ERR"} / {pipeline.productAnalyticsDbConnected ? "OK" : "ERR"}</strong></div>
            <div className="admin-metric-card"><span>{ui("admin.analytics.outboxStatus")} (Pend / Pub / Dead / Supp)</span><strong>{pipeline.pendingOutboxCount} / {pipeline.publishedOutboxCount} / {pipeline.failedOutboxCount} / {pipeline.suppressedOutboxCount}</strong></div>
            <div className="admin-metric-card"><span>Oldest pending age</span><strong>{pipeline.oldestPendingAgeSeconds === null ? "—" : `${pipeline.oldestPendingAgeSeconds}s`}</strong></div>
            <div className="admin-metric-card"><span>Receipts (Total / 24h)</span><strong>{pipeline.totalEventReceipts} / {pipeline.last24hIngestedCount}</strong></div>
            <div className="admin-metric-card"><span>Worker status</span><strong>{pipeline.workerHealthyHint ? ui("admin.analytics.healthy") : ui("admin.analytics.degraded")}</strong></div>
            <div className="admin-metric-card"><span>{ui("admin.analytics.lastIngested")}</span><strong>{pipeline.lastIngestedAtUtc ?? "—"}</strong></div>
            <div className="admin-metric-card"><span>Duplicates / DLQ depth</span><strong>{pipeline.duplicateEventCount ?? unavail} / {pipeline.deadLetterQueueCount ?? unavail}</strong></div>
          </div>
          {pipeline.unavailableMetricsNote && (
            <p className="privacy-meta-line" style={{ marginTop: "0.75rem" }}>
              <strong>{ui("admin.analytics.unavailableNote")}:</strong> {pipeline.unavailableMetricsNote}
            </p>
          )}
        </>
      )}
    </section>
  );
}
