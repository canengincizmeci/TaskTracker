export type PrivacyPolicyType = "terms_of_service" | "privacy_notice" | "ml_data_usage";

export type PrivacyConsentHistoryItem = {
  eventId: string;
  eventType: string;
  scope: string;
  status: string;
  policyVersion: string | null;
  occurredAtUtc: string;
  taskId: number | null;
  taskTitle: string | null;
  subTaskId: number | null;
  subTaskTitle: string | null;
  subTaskAssignmentId: number | null;
  details: string;
};

export type PrivacyMlConsentSummary = {
  activeOwnedTaskConsentsCount: number;
  activeCollaborativeConsentsCount: number;
  activeParticipationPeriodConsentsCount: number;
  awaitingParticipationConsentsCount: number;
  withdrawnConsentsCount: number;
  hasAnyActiveMlConsent: boolean;
};

export type PrivacyOverview = {
  currentPrivacyPolicyVersion: string;
  currentTermsVersion: string;
  currentMlPolicyVersion: string;
  lastPolicyAcknowledgmentAtUtc: string | null;
  requiresPolicyAcknowledgment: boolean;
  pendingPolicies: PrivacyPolicyType[];
  mlConsentSummary: PrivacyMlConsentSummary;
  mostRecentActivity: PrivacyConsentHistoryItem | null;
};

export type PrivacyTaskConsentItem = {
  taskId: number;
  taskTitle: string;
  taskVersion: number;
  currentStatus: "granted" | "withdrawn" | "not_granted";
  policyVersion: string | null;
  currentPolicyVersion: string;
  lastChangedAtUtc: string | null;
  canGrant: boolean;
  canWithdraw: boolean;
  isHistorical: boolean;
};

export type PrivacyCollaborativeConsentItem = {
  taskId: number;
  taskTitle: string;
  taskVersion: number;
  accessLevel: string;
  currentStatus: "granted" | "withdrawn" | "not_granted";
  policyVersion: string | null;
  currentPolicyVersion: string;
  accessStartedAtUtc: string;
  lastChangedAtUtc: string | null;
  canGrant: boolean;
  canWithdraw: boolean;
  isHistorical: boolean;
};

export type PrivacyParticipationConsentItem = {
  taskId: number;
  taskTitle: string;
  subTaskId: number;
  subTaskTitle: string;
  subTaskVersion: number;
  subTaskAssignmentId: number;
  status:
    | "active_granted"
    | "active_withdrawn"
    | "awaiting_consent"
    | "historical_granted"
    | "historical_withdrawn"
    | "historical_not_granted";
  assignedAtUtc: string | null;
  removedAtUtc: string | null;
  policyVersion: string | null;
  currentPolicyVersion: string;
  lastChangedAtUtc: string | null;
  canGrant: boolean;
  canWithdraw: boolean;
  eligibleForMlCollection: boolean;
};

export type PrivacyConsentOverview = {
  ownedTasks: PrivacyTaskConsentItem[];
  collaborativeTasks: PrivacyCollaborativeConsentItem[];
  participationPeriods: PrivacyParticipationConsentItem[];
};

export type PrivacyConsentHistoryPage = {
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
  items: PrivacyConsentHistoryItem[];
};

export type PrivacyPolicySection = {
  heading: string;
  body: string;
};

export type PolicyAcknowledgmentRecord = {
  policyType: PrivacyPolicyType;
  policyVersion: string;
  acknowledgedAtUtc: string;
  source: string;
};

export type PrivacyPolicyDocument = {
  policyType: PrivacyPolicyType;
  version: string;
  publishedAtUtc: string;
  requiresLegalReview: boolean;
  legalReviewNotice: string;
  title: string;
  summary: string;
  sections: PrivacyPolicySection[];
  acknowledgedCurrentVersion: boolean;
  currentVersionAcknowledgedAtUtc: string | null;
  acknowledgmentHistory: PolicyAcknowledgmentRecord[];
};

export type PrivacyDataProcessingCategory = {
  categoryKey: string;
  title: string;
  description: string;
  purpose: string;
  optional: boolean;
  retentionDisclosure: string;
  withdrawalGuidance: string;
};

export type AcknowledgePolicyRequest = {
  policyType: PrivacyPolicyType;
  policyVersion: string;
};

export type PolicyAcknowledgmentResult = {
  policyType: PrivacyPolicyType;
  policyVersion: string;
  acknowledgedAtUtc: string;
  source: string;
  alreadyAcknowledged: boolean;
};

export type PersonalDataExportStatus =
  | "Pending"
  | "Processing"
  | "Ready"
  | "Failed"
  | "Expired"
  | "Cancelled";

export type PersonalDataExportRequest = {
  id: string;
  status: PersonalDataExportStatus;
  schemaVersion: string;
  requestedAtUtc: string;
  startedAtUtc: string | null;
  completedAtUtc: string | null;
  expiresAtUtc: string | null;
  cancelledAtUtc: string | null;
  attemptCount: number;
  failureCode: string | null;
  archiveSizeBytes: number | null;
  archiveSha256: string | null;
  canDownload: boolean;
  canCancel: boolean;
};

export type PersonalDataExportHistoryPage = {
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
  items: PersonalDataExportRequest[];
};
