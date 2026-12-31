export const SUPPORTED_ML_CHECKPOINTS = [0, 24, 48, 72, 168, 336] as const;

export type SupportedMlCheckpoint = (typeof SUPPORTED_ML_CHECKPOINTS)[number];

export interface MlInferenceConsentStatus {
  scope: string;
  granted: boolean;
  policyVersion: string | null;
  currentPolicyVersion: string;
  updatedAtUtc: string | null;
  experimentalModelNotice: string;
}

export interface UpdateMlInferenceConsentRequest {
  granted: boolean;
  policyVersion: string;
  source: "privacy_center" | "api";
}

export interface TaskMlCheckpointMetadata {
  taskCreatedAtUtc: string;
  evaluatedAtUtc: string;
  actualElapsedHours: number;
  checkpointElapsedHours: number;
  checkpointAtUtc: string;
  isHistoricalCheckpoint: boolean;
  checkpointLagHours: number;
}

export interface TaskMlDelayRisk {
  model: string;
  score: number;
  threshold: number;
  predicted_late: boolean;
  model_sha256: string;
}

export interface TaskMlRemainingTime {
  model: string;
  elapsed_hours: number;
  estimated_remaining_hours: number;
  model_sha256: string;
}

export interface TaskExperimentalPredictionResponse {
  taskId: number;
  modelTrainingData: string;
  experimental: boolean;
  realWorldValidated: boolean;
  inputSource: string;
  consentPolicyVersion: string;
  experimentalNotice: string;
  checkpoint: TaskMlCheckpointMetadata;
  delayRiskAtCreation: TaskMlDelayRisk;
  remainingTime: TaskMlRemainingTime;
}

export type MlPredictionErrorKind =
  | "unauthorized"
  | "consent_required"
  | "forbidden"
  | "not_found"
  | "unsupported_checkpoint"
  | "ineligible_task"
  | "invalid_response"
  | "service_unavailable"
  | "network_error";

export interface MlPredictionError {
  kind: MlPredictionErrorKind;
  statusCode?: number;
  code?: string;
  failureReason?: string;
  failureKind?: string;
  policyVersion?: string;
  message?: string;
}
