export const subTaskPriorities = ["Low", "Medium", "High", "Critical"] as const;
type SubTaskPriority = typeof subTaskPriorities[number];

export type SubTaskStatus = "Pending" | "InProgress" | "InReview" | "Completed" | "Cancelled";

export type SubTaskFields = {
  title: string;
  description: string;
  priority: SubTaskPriority;
  dueDate: string | null;
};

export type SubTaskCapabilities = {
  canEdit: boolean;
  canDelete: boolean;
  canAssign: boolean;
  canStart: boolean;
  canComplete: boolean;
  canSubmit: boolean;
  canReview: boolean;
  canCancel: boolean;
  canReopen: boolean;
};

export type SubTask = SubTaskFields & {
  id: number;
  taskRequestId: number;
  createdByUserId: number;
  assigneeUserId: number | null;
  assigneeUserName: string | null;
  participants?: SubTaskParticipant[];
  version: number;
  status: SubTaskStatus;
  createdAt: string;
  currentSubmissionId: number | null;
  capabilities: SubTaskCapabilities | null;
};

export type SubTaskParticipant = {
  assignmentId: number;
  userId: number;
  userName: string;
  status: SubTaskStatus;
  latestSubmissionId: number | null;
  needsRevision: boolean;
};

export type SubTaskDecision = "Approved" | "ChangesRequested";

export type SubTaskSubmission = {
  id: number;
  revisionNumber: number;
  assignmentId?: number | null;
  participantRevision?: number | null;
  submittedByUserId: number;
  submittedByUserName: string | null;
  content: string;
  deliveryFileCount?: number;
  createdAt: string;
  review: {
    id: number;
    reviewerUserId: number;
    reviewerUserName: string | null;
    isSelfReview?: boolean;
    decision: SubTaskDecision;
    feedback: string | null;
    createdAt: string;
  } | null;
};

export type SubTaskActivity = {
  id: number;
  actorUserName: string | null;
  targetUserName: string | null;
  activityType: string;
  createdAt: string;
  submissionId: number | null;
  fromStatus: SubTaskStatus | null;
  toStatus: SubTaskStatus | null;
};

export type SubTaskParticipationConsentHistoryItem = {
  assignmentId: number;
  isActivePeriod: boolean;
  assignedAtUtc: string | null;
  removedAtUtc: string | null;
  granted: boolean;
  grantedAtUtc: string | null;
  revokedAtUtc: string | null;
  policyVersion: string | null;
  workingAccessEpochId: number | null;
  canWithdraw: boolean;
};

export type SubTaskParticipationConsent = {
  subTaskId: number;
  assignmentId: number | null;
  hasActiveAssignment: boolean;
  granted: boolean;
  grantedAtUtc: string | null;
  revokedAtUtc: string | null;
  policyVersion: string | null;
  currentPolicyVersion: string;
  workingAccessEpochId: number | null;
  subTaskVersion: number;
  canGrant?: boolean;
  canWithdraw?: boolean;
  eligibleForMlCollection?: boolean;
  assignedAtUtc?: string | null;
  removedAtUtc?: string | null;
  history?: SubTaskParticipationConsentHistoryItem[];
};

export type UpdateSubTaskParticipationConsentRequest = {
  granted: boolean;
  version: number;
  assignmentId?: number | null;
  policyVersion?: string | null;
};

