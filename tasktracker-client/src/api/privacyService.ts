import axiosClient from "./axiosClient";
import type {
  AcknowledgePolicyRequest,
  PolicyAcknowledgmentResult,
  PrivacyConsentHistoryPage,
  PrivacyConsentOverview,
  PrivacyDataProcessingCategory,
  PrivacyOverview,
  PrivacyPolicyDocument,
  PrivacyPolicyType,
} from "../types/privacy";

type ApiResult<T> = {
  data: T;
  success: boolean;
  message: string;
};

export async function getPrivacyOverview(signal?: AbortSignal): Promise<PrivacyOverview> {
  const response = await axiosClient.get<PrivacyOverview>("/Privacy/overview", { signal });
  return response.data;
}

export async function getPrivacyConsents(signal?: AbortSignal): Promise<PrivacyConsentOverview> {
  const response = await axiosClient.get<PrivacyConsentOverview>("/Privacy/consents", { signal });
  return response.data;
}

export async function getPrivacyConsentHistory(
  page = 1,
  pageSize = 20,
  signal?: AbortSignal
): Promise<PrivacyConsentHistoryPage> {
  const response = await axiosClient.get<PrivacyConsentHistoryPage>("/Privacy/consent-history", {
    params: { page, pageSize },
    signal,
  });
  return response.data;
}

export async function getPrivacyPolicies(signal?: AbortSignal): Promise<PrivacyPolicyDocument[]> {
  const response = await axiosClient.get<PrivacyPolicyDocument[]>("/Privacy/policies", { signal });
  return response.data;
}

export async function getPrivacyPolicy(
  policyType: PrivacyPolicyType,
  signal?: AbortSignal
): Promise<PrivacyPolicyDocument> {
  const response = await axiosClient.get<PrivacyPolicyDocument>(`/Privacy/policies/${policyType}`, {
    signal,
  });
  return response.data;
}

export async function getDataProcessingCategories(
  signal?: AbortSignal
): Promise<PrivacyDataProcessingCategory[]> {
  const response = await axiosClient.get<PrivacyDataProcessingCategory[]>("/Privacy/data-processing", {
    signal,
  });
  return response.data;
}

export async function acknowledgePrivacyPolicy(
  payload: AcknowledgePolicyRequest
): Promise<ApiResult<PolicyAcknowledgmentResult>> {
  const response = await axiosClient.post<ApiResult<PolicyAcknowledgmentResult>>(
    "/Privacy/policies/acknowledge",
    payload
  );
  return response.data;
}

export async function requestPersonalDataExport(): Promise<
  import("../types/privacy").PersonalDataExportRequest
> {
  const response = await axiosClient.post<
    import("../types/privacy").PersonalDataExportRequest
  >("/Privacy/data-export");
  return response.data;
}

export async function getPersonalDataExports(
  page = 1,
  pageSize = 10,
  signal?: AbortSignal
): Promise<import("../types/privacy").PersonalDataExportHistoryPage> {
  const response = await axiosClient.get<
    import("../types/privacy").PersonalDataExportHistoryPage
  >("/Privacy/data-export", {
    params: { page, pageSize },
    signal,
  });
  return response.data;
}

export async function cancelPersonalDataExport(
  requestId: string
): Promise<import("../types/privacy").PersonalDataExportRequest> {
  const response = await axiosClient.post<
    import("../types/privacy").PersonalDataExportRequest
  >(`/Privacy/data-export/${requestId}/cancel`);
  return response.data;
}

export async function downloadPersonalDataExport(requestId: string): Promise<{
  blob: Blob;
  fileName: string;
  sha256: string | null;
}> {
  const response = await axiosClient.get<Blob>(`/Privacy/data-export/${requestId}/download`, {
    responseType: "blob",
  });
  const sha256 =
    (response.headers?.["x-export-sha256"] as string | undefined) ?? null;
  return {
    blob: response.data,
    fileName: "tasktracker-personal-data-export.zip",
    sha256,
  };
}

export type ProductAnalyticsConsent = {
  scope: string;
  granted: boolean;
  currentPolicyVersion: string;
  policyVersion: string | null;
  lastChangedAtUtc: string | null;
};

export type ProductAnalyticsCountItem = {
  key: string;
  count: number;
};

export type ProductAnalyticsAdminSummary = {
  fromUtc: string;
  toUtc: string;
  productAnalyticsStoreConfigured: boolean;
  dailyActiveUsers: number;
  weeklyActiveUsers: number;
  monthlyActiveUsers: number;
  newRegistrations: number;
  returningUsers: number;
  sessionCount: number;
  averageSessionDurationSeconds: number;
  pageViewCount: number;
  topPages: ProductAnalyticsCountItem[];
  featureAdoption: ProductAnalyticsCountItem[];
  tasksCreated: number;
  tasksCompleted: number;
  taskCompletionRatio: number | null;
  subTasksCreated: number;
  subTasksApproved: number;
  subTaskCompletionRate: number | null;
  invitationsSent: number;
  invitationsAccepted: number;
  collaborationActivityCount: number;
  searchCount: number;
  searchNoResultsCount: number;
  apiRequestCount: number;
  apiErrorCount: number;
  apiErrorRate: number | null;
  validationFailureCount: number;
  clientErrorCount: number;
  apiLatencyP50Ms: number;
  apiLatencyP95Ms: number;
  apiLatencyP99Ms: number;
  workerRetryCount: number;
  workerFailureCount: number;
};

export async function getProductAnalyticsConsentStatus(
  signal?: AbortSignal
): Promise<ProductAnalyticsConsent> {
  const response = await axiosClient.get<ProductAnalyticsConsent>(
    "/ProductAnalytics/consent",
    { signal }
  );
  return response.data;
}

export async function updateProductAnalyticsConsentStatus(
  granted: boolean,
  policyVersion: string
): Promise<ProductAnalyticsConsent> {
  const response = await axiosClient.put<ProductAnalyticsConsent>(
    "/ProductAnalytics/consent",
    { granted, policyVersion }
  );
  return response.data;
}

export async function getProductAnalyticsAdminSummary(
  fromUtc?: string,
  toUtc?: string,
  signal?: AbortSignal
): Promise<ProductAnalyticsAdminSummary> {
  const response = await axiosClient.get<ProductAnalyticsAdminSummary>(
    "/ProductAnalytics/admin/summary",
    { params: { from: fromUtc, to: toUtc }, signal }
  );
  return response.data;
}

export type AnalyticsTimeSeriesPoint = { date: string; count: number; value?: number | null };

export type AdminEngagementAnalytics = {
  fromUtc: string;
  toUtc: string;
  configured: boolean;
  activeUserDefinition: string;
  platformNewRegistrations: number;
  consentedActiveUsers: number;
  dailyActiveUsers: number;
  weeklyActiveUsers: number;
  monthlyActiveUsers: number;
  returningUsers: number;
  dauMauRatio: number | null;
  totalSessions: number;
  sessionsPerActiveUser: number | null;
  averageSessionDurationSeconds: number;
  medianSessionDurationSeconds: number;
  explicitEndedSessions: number;
  observedActivityOnlySessions: number;
  inactivityEstimatedSessions: number;
  pageViews: number;
  pagesPerSession: number | null;
  topPages: ProductAnalyticsCountItem[];
  activeUserTrend: AnalyticsTimeSeriesPoint[];
};

export type FeatureUsageRow = {
  feature: string;
  usageCount: number;
  uniqueUsers: number;
  adoptionRate: number | null;
  firstTimeUsers: number;
  repeatUsers: number;
};

export type AdminFeatureAdoption = {
  fromUtc: string;
  toUtc: string;
  configured: boolean;
  consentedActiveUsers: number;
  features: FeatureUsageRow[];
  featureTrend: AnalyticsTimeSeriesPoint[];
  searchCount: number;
  searchResultsReturnedCount: number;
  searchNoResultsCount: number;
  searchResultRate: number | null;
  searchNoResultRate: number | null;
};

export type WorkflowTimingMetric = {
  name: string;
  available: boolean;
  medianSeconds: number | null;
  sampleSize: number;
  unavailableReason: string | null;
};

export type AdminWorkflowAnalytics = {
  fromUtc: string;
  toUtc: string;
  configured: boolean;
  tasksCreated: number;
  tasksCompleted: number;
  tasksReopened: number;
  tasksArchived: number;
  subTasksCreated: number;
  subTasksAssigned: number;
  subTasksReassigned: number;
  subTasksSubmitted: number;
  subTasksApproved: number;
  subTaskRevisionRequests: number;
  invitationsSent: number;
  invitationsAccepted: number;
  invitationsRejected: number;
  workspacesCreated: number;
  workspacesJoined: number;
  workspacesLeft: number;
  collaborationFrequency: number;
  taskActivityRatio: number | null;
  taskCohortCompletionRate: number | null;
  taskCohortSampleSize: number;
  revisionFrequencyPerSubmission: number | null;
  timeToTaskCompletion: WorkflowTimingMetric;
  timeToFirstSubmission: WorkflowTimingMetric;
  timeToApproval: WorkflowTimingMetric;
};

export type FunnelStep = {
  stepKey: string;
  eventType: string;
  uniqueUsers: number;
  conversionFromPrevious: number | null;
  conversionFromStart: number | null;
};

export type AnalyticsFunnel = {
  funnelKey: string;
  populationLabel: string;
  windowDays: number;
  available: boolean;
  unavailableReason: string | null;
  steps: FunnelStep[];
};

export type AdminFunnels = {
  fromUtc: string;
  toUtc: string;
  configured: boolean;
  windowDays: number;
  funnels: AnalyticsFunnel[];
};

export type RetentionCohortRow = {
  cohortDate: string;
  cohortSize: number;
  day1Retention: number | null;
  day7Retention: number | null;
  day30Retention: number | null;
  week1Retention: number | null;
  week2Retention: number | null;
  day1Mature: boolean;
  day7Mature: boolean;
  day30Mature: boolean;
};

export type AdminRetention = {
  fromUtc: string;
  toUtc: string;
  configured: boolean;
  populationLabel: string;
  returningActiveUsers: number;
  cohorts: RetentionCohortRow[];
};

export type EndpointLatencyRow = {
  endpointCategory: string;
  requestCount: number;
  errorCount: number;
  p50Ms: number;
  p95Ms: number;
  p99Ms: number;
};

export type PagePerfBreakdown = {
  navigationSource: string;
  sampleCount: number;
  medianMs: number;
  p95Ms: number;
  medianTtfbMs: number | null;
};

export type AdminSystemPerformance = {
  fromUtc: string;
  toUtc: string;
  configured: boolean;
  requestVolume: number;
  successfulRequests: number;
  failedRequests: number;
  http4xxCount: number;
  http5xxCount: number;
  http4xxRate: number | null;
  http5xxRate: number | null;
  apiLatencyP50Ms: number;
  apiLatencyP95Ms: number;
  apiLatencyP99Ms: number;
  endpointLatencies: EndpointLatencyRow[];
  frontendErrorCount: number;
  clientErrorCount: number;
  pagePerformance: PagePerfBreakdown[];
  workerRetryCount: number;
  workerFailureCount: number;
  dependencyFailureCount: number;
};

export type SecurityAuditItem = {
  eventId: string;
  eventType: string;
  occurredAtUtc: string;
  source: string;
  outcome: string | null;
};

export type AdminSecurityAudit = {
  fromUtc: string;
  toUtc: string;
  configured: boolean;
  loginSucceededCount: number;
  loginFailedCount: number;
  consentUpdatedCount: number;
  dsarRequestedCount: number;
  dsarDownloadedCount: number;
  totalItems: number;
  page: number;
  pageSize: number;
  items: SecurityAuditItem[];
};

export type AdminPipelineHealth = {
  operationalDbConnected: boolean;
  productAnalyticsDbConnected: boolean;
  pendingOutboxCount: number;
  publishedOutboxCount: number;
  failedOutboxCount: number;
  suppressedOutboxCount: number;
  oldestPendingAgeSeconds: number | null;
  totalEventReceipts: number;
  lastIngestedAtUtc: string | null;
  last24hIngestedCount: number;
  workerHealthyHint: boolean;
  duplicateEventCount: number | null;
  deadLetterQueueCount: number | null;
  unavailableMetricsNote: string | null;
};

export async function getAdminEngagementAnalytics(fromUtc?: string, toUtc?: string, signal?: AbortSignal): Promise<AdminEngagementAnalytics> {
  return (await axiosClient.get<AdminEngagementAnalytics>("/ProductAnalytics/admin/engagement", { params: { from: fromUtc, to: toUtc }, signal })).data;
}

export async function getAdminFeatureAdoption(fromUtc?: string, toUtc?: string, signal?: AbortSignal): Promise<AdminFeatureAdoption> {
  return (await axiosClient.get<AdminFeatureAdoption>("/ProductAnalytics/admin/features", { params: { from: fromUtc, to: toUtc }, signal })).data;
}

export async function getAdminWorkflowAnalytics(fromUtc?: string, toUtc?: string, signal?: AbortSignal): Promise<AdminWorkflowAnalytics> {
  return (await axiosClient.get<AdminWorkflowAnalytics>("/ProductAnalytics/admin/workflows", { params: { from: fromUtc, to: toUtc }, signal })).data;
}

export async function getAdminFunnels(fromUtc?: string, toUtc?: string, windowDays = 14, signal?: AbortSignal): Promise<AdminFunnels> {
  return (await axiosClient.get<AdminFunnels>("/ProductAnalytics/admin/funnels", { params: { from: fromUtc, to: toUtc, windowDays }, signal })).data;
}

export async function getAdminRetention(fromUtc?: string, toUtc?: string, signal?: AbortSignal): Promise<AdminRetention> {
  return (await axiosClient.get<AdminRetention>("/ProductAnalytics/admin/retention", { params: { from: fromUtc, to: toUtc }, signal })).data;
}

export async function getAdminSystemPerformance(fromUtc?: string, toUtc?: string, signal?: AbortSignal): Promise<AdminSystemPerformance> {
  return (await axiosClient.get<AdminSystemPerformance>("/ProductAnalytics/admin/performance", { params: { from: fromUtc, to: toUtc }, signal })).data;
}

export async function getAdminSecurityAudit(fromUtc?: string, toUtc?: string, eventType?: string, page = 1, pageSize = 20, signal?: AbortSignal): Promise<AdminSecurityAudit> {
  return (await axiosClient.get<AdminSecurityAudit>("/ProductAnalytics/admin/security-audit", { params: { from: fromUtc, to: toUtc, eventType: eventType || undefined, page, pageSize }, signal })).data;
}

export async function getAdminPipelineHealth(signal?: AbortSignal): Promise<AdminPipelineHealth> {
  return (await axiosClient.get<AdminPipelineHealth>("/ProductAnalytics/admin/pipeline-health", { signal })).data;
}
