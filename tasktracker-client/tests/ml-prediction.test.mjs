import assert from "node:assert/strict";
import { after, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";

let vite, client, mlService;
const sessionStorageDescriptor = Object.getOwnPropertyDescriptor(globalThis, "sessionStorage");

before(async () => {
  Object.defineProperty(globalThis, "sessionStorage", {
    configurable: true,
    value: { getItem: () => null },
  });
  vite = await createServer({
    root: fileURLToPath(new URL("..", import.meta.url)),
    configFile: false,
    appType: "custom",
    optimizeDeps: { noDiscovery: true },
    server: { middlewareMode: true, hmr: false, ws: false, watch: null },
  });
  ({ default: client } = await vite.ssrLoadModule("/src/api/axiosClient.ts"));
  mlService = await vite.ssrLoadModule("/src/api/mlPredictionService.ts");
});

after(async () => {
  await vite?.close();
  if (sessionStorageDescriptor) {
    Object.defineProperty(globalThis, "sessionStorage", sessionStorageDescriptor);
  } else {
    delete globalThis.sessionStorage;
  }
});

test("getMlInferenceConsent and updateMlInferenceConsent call the expected endpoints and payloads", async () => {
  const calls = [];
  client.defaults.adapter = async (config) => {
    calls.push({ method: config.method, url: config.url, data: config.data });
    return {
      data: {
        scope: "experimental_task_prediction",
        granted: true,
        policyVersion: "ml-inference-1.0",
        currentPolicyVersion: "ml-inference-1.0",
        updatedAtUtc: "2026-12-31T12:00:00Z",
        experimentalModelNotice: "Synthetic only.",
      },
    };
  };

  const current = await mlService.getMlInferenceConsent();
  assert.equal(current.granted, true);
  assert.equal(calls[0].method, "get");
  assert.equal(calls[0].url, "/ml-predictions/consent");

  const updated = await mlService.updateMlInferenceConsent({
    granted: false,
    policyVersion: "ml-inference-1.0",
    source: "privacy_center",
  });
  assert.equal(updated.scope, "experimental_task_prediction");
  assert.equal(calls[1].method, "put");
  assert.equal(calls[1].url, "/ml-predictions/consent");
  assert.deepEqual(JSON.parse(calls[1].data), {
    granted: false,
    policyVersion: "ml-inference-1.0",
    source: "privacy_center",
  });
});

test("getTaskExperimentalPrediction supports default and explicit checkpointHours and preserves mixed DTO casing", async () => {
  const requests = [];
  client.defaults.adapter = async (config) => {
    requests.push({ url: config.url, params: config.params });
    return {
      data: {
        taskId: 42,
        modelTrainingData: "synthetic",
        experimental: true,
        realWorldValidated: false,
        inputSource: "provided_snapshot",
        consentPolicyVersion: "ml-inference-1.0",
        experimentalNotice: "Experimental synthetic notice.",
        checkpoint: {
          taskCreatedAtUtc: "2026-12-29T10:00:00Z",
          evaluatedAtUtc: "2026-12-30T16:00:00Z",
          actualElapsedHours: 30,
          checkpointElapsedHours: 24,
          checkpointAtUtc: "2026-12-30T10:00:00Z",
          isHistoricalCheckpoint: true,
          checkpointLagHours: 6,
        },
        delayRiskAtCreation: {
          model: "random_forest",
          score: 0.5319096467332711,
          threshold: 0.5,
          predicted_late: true,
          model_sha256: "abc123",
        },
        remainingTime: {
          model: "svr",
          elapsed_hours: 24,
          estimated_remaining_hours: 49.886650600782204,
          model_sha256: "def456",
        },
      },
    };
  };

  const defaultResult = await mlService.getTaskExperimentalPrediction(42);
  assert.equal(requests[0].url, "/ml-predictions/tasks/42");
  assert.equal(requests[0].params, undefined);
  assert.equal(defaultResult.checkpoint.isHistoricalCheckpoint, true);
  assert.equal(defaultResult.delayRiskAtCreation.predicted_late, true);
  assert.equal(defaultResult.remainingTime.elapsed_hours, 24);

  await mlService.getTaskExperimentalPrediction(42, 24);
  assert.equal(requests[1].url, "/ml-predictions/tasks/42");
  assert.deepEqual(requests[1].params, { checkpointHours: 24 });
});

test("classifyMlPredictionError distinguishes all backend error states cleanly", () => {
  const axiosErr = (status, data) => ({ isAxiosError: true, response: { status, data } });

  assert.equal(mlService.classifyMlPredictionError(axiosErr(401, {})).kind, "unauthorized");

  const consentErr = mlService.classifyMlPredictionError(
    axiosErr(403, { code: "ml_inference_consent_required", policyVersion: "ml-inference-1.0" })
  );
  assert.equal(consentErr.kind, "consent_required");
  assert.equal(consentErr.policyVersion, "ml-inference-1.0");

  assert.equal(
    mlService.classifyMlPredictionError(axiosErr(403, { code: "authorization_denied" })).kind,
    "forbidden"
  );
  assert.equal(mlService.classifyMlPredictionError(axiosErr(404, {})).kind, "not_found");

  assert.equal(
    mlService.classifyMlPredictionError(
      axiosErr(422, { code: "unsupported_checkpoint", failureReason: "UnsupportedCheckpoint" })
    ).kind,
    "unsupported_checkpoint"
  );

  const ineligibleErr = mlService.classifyMlPredictionError(
    axiosErr(422, { code: "missing_initial_snapshot", failureReason: "MissingInitialSnapshot" })
  );
  assert.equal(ineligibleErr.kind, "ineligible_task");
  assert.equal(ineligibleErr.failureReason, "MissingInitialSnapshot");

  assert.equal(mlService.classifyMlPredictionError(axiosErr(502, {})).kind, "invalid_response");
  assert.equal(
    mlService.classifyMlPredictionError(axiosErr(503, { failureKind: "ConnectionError" })).kind,
    "service_unavailable"
  );
  assert.equal(mlService.classifyMlPredictionError(new Error("Network down")).kind, "network_error");
});

test("getEligibleCheckpoints filters strictly to checkpoints <= actualElapsedHours", () => {
  assert.deepEqual(mlService.getEligibleCheckpoints(-1), []);
  assert.deepEqual(mlService.getEligibleCheckpoints(0), [0]);
  assert.deepEqual(mlService.getEligibleCheckpoints(23.9), [0]);
  assert.deepEqual(mlService.getEligibleCheckpoints(24), [0, 24]);
  assert.deepEqual(mlService.getEligibleCheckpoints(72.5), [0, 24, 48, 72]);
  assert.deepEqual(mlService.getEligibleCheckpoints(400), [0, 24, 48, 72, 168, 336]);
});
