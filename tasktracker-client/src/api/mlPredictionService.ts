import { isAxiosError } from "axios";
import axiosClient from "./axiosClient";
import {
  SUPPORTED_ML_CHECKPOINTS,
  type MlInferenceConsentStatus,
  type MlPredictionError,
  type SupportedMlCheckpoint,
  type TaskExperimentalPredictionResponse,
  type UpdateMlInferenceConsentRequest,
} from "../types/mlPrediction";

type ApiErrorBody = {
  code?: string;
  message?: string;
  failureReason?: string;
  failureKind?: string;
  policyVersion?: string;
};

export async function getMlInferenceConsent(
  signal?: AbortSignal
): Promise<MlInferenceConsentStatus> {
  const response = await axiosClient.get<MlInferenceConsentStatus>(
    "/ml-predictions/consent",
    { signal }
  );
  return response.data;
}

export async function updateMlInferenceConsent(
  payload: UpdateMlInferenceConsentRequest
): Promise<MlInferenceConsentStatus> {
  const response = await axiosClient.put<MlInferenceConsentStatus>(
    "/ml-predictions/consent",
    payload
  );
  return response.data;
}

export async function getTaskExperimentalPrediction(
  taskId: number,
  checkpointHours?: number | null,
  signal?: AbortSignal
): Promise<TaskExperimentalPredictionResponse> {
  const params =
    checkpointHours !== undefined && checkpointHours !== null
      ? { checkpointHours }
      : undefined;

  const response = await axiosClient.get<TaskExperimentalPredictionResponse>(
    `/ml-predictions/tasks/${taskId}`,
    { params, signal }
  );
  return response.data;
}

export function getEligibleCheckpoints(actualElapsedHours: number): SupportedMlCheckpoint[] {
  if (!Number.isFinite(actualElapsedHours) || actualElapsedHours < 0) {
    return [];
  }
  return SUPPORTED_ML_CHECKPOINTS.filter((checkpoint) => checkpoint <= actualElapsedHours);
}

export function classifyMlPredictionError(error: unknown): MlPredictionError {
  if (!isAxiosError(error) || !error.response) {
    return {
      kind: "network_error",
      message: error instanceof Error ? error.message : undefined,
    };
  }

  const { status, data } = error.response;
  const body: ApiErrorBody =
    data && typeof data === "object" ? (data as ApiErrorBody) : {};

  if (status === 401) {
    return {
      kind: "unauthorized",
      statusCode: status,
      code: body.code,
      message: body.message,
    };
  }

  if (status === 403) {
    if (body.code === "ml_inference_consent_required") {
      return {
        kind: "consent_required",
        statusCode: status,
        code: body.code,
        policyVersion: body.policyVersion,
        message: body.message,
      };
    }

    return {
      kind: "forbidden",
      statusCode: status,
      code: body.code,
      message: body.message,
    };
  }

  if (status === 404) {
    return {
      kind: "not_found",
      statusCode: status,
      code: body.code,
      message: body.message,
    };
  }

  if (status === 422) {
    if (body.code === "unsupported_checkpoint") {
      return {
        kind: "unsupported_checkpoint",
        statusCode: status,
        code: body.code,
        failureReason: body.failureReason,
        message: body.message,
      };
    }

    return {
      kind: "ineligible_task",
      statusCode: status,
      code: body.code,
      failureReason: body.failureReason,
      message: body.message,
    };
  }

  if (status === 502) {
    return {
      kind: "invalid_response",
      statusCode: status,
      code: body.code,
      message: body.message,
    };
  }

  if (status === 503) {
    return {
      kind: "service_unavailable",
      statusCode: status,
      code: body.code,
      failureKind: body.failureKind,
      message: body.message,
    };
  }

  return {
    kind: "network_error",
    statusCode: status,
    code: body.code,
    message: body.message,
  };
}
