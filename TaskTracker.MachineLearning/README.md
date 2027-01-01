# TaskTracker.MachineLearning

Experimental Predictive Process Monitoring (PPM) module for TaskTracker. It trains, evaluates, and serves two complementary models for task delay risk and remaining completion time, backed by synthetic workflow histories and integrated into TaskTracker's ASP.NET Core API, React client, and Docker topology.

> **Experimental & Synthetic Provenance Notice**  
> Both models were trained and evaluated exclusively on synthetic data (`model_training_data: "synthetic"`, `experimental: true`, `real_world_validated: false`). Real-world validation on production user behavior has not yet been performed. Delay-risk scores are uncalibrated model outputs on synthetic distributions and must not be presented as calibrated real-world probabilities.

## 1. Predictive Process Monitoring Framing

TaskTracker models task execution as a temporal process with two distinct prediction targets:

| Model | Target | Feature Scope | Selected Algorithm |
| --- | --- | --- | --- |
| **Model A — Classification** | Creation-time delay risk (`is_late`: completion after original due date) | 9 immutable creation-time planning features (`full` feature set) | `RandomForestClassifier` (`max_depth=10`) |
| **Model B — Regression** | Remaining completion time (`remaining_hours`, non-negative floor `0`) | 9 creation-time features + 7 dynamic workflow-state features (`dynamic` feature set) | `SVR` (`kernel="rbf"`, `C=10.0`, `epsilon=5.0`) |

Model B is trained and evaluated **only** at six fixed elapsed-time checkpoints:

`0, 24, 48, 72, 168, 336` hours

Inference requests outside these checkpoints are rejected. Predictions for past checkpoints reflect the state at that checkpoint timestamp rather than a continuously interpolated live estimate.

## 2. Synthetic Dataset, Validation, and EDA

- **Synthetic generator (`src/generate_synthetic_data.py`)**: Produces `6,000` synthetic tasks (`3,077` late, `51.28%` late rate) and `26,322` workflow events across `task_creation.csv`, `task_outcomes.csv`, and `task_workflow_events.csv` (default `--n 6000 --seed 42`).
- **Dataset integrity validation (`src/validate_dataset.py`)**: Runs `25` automated checks covering synthetic provenance, SHA-256 checksums, 23-column creation schema, task/event counts, unique task IDs, date chronology, target class presence, duration bounds, local calendar fields, priority/assignment encodings, sequential event indices, strict event chronology, and valid workflow state transitions.
- **Exploratory Data Analysis (`src/analyze_dataset.py`)**: Summarizes feature distributions, class balance, and establishes the chronological 70% / 15% / 15% split cutoffs in `eda_summary.json`.

## 3. Chronological Split and Data Leakage Prevention

Random row-level splitting is avoided because overlapping tasks would leak future workload and completion patterns across splits.

1. **Chronological cutoffs (`src/prepare_dataset.py`)**: Tasks are ordered by `created_at_utc` and split at the 70th and 85th percentiles (`train_cutoff_utc`, `validation_cutoff_utc`).
2. **Temporal purging**:
   - Tasks created before `train_cutoff_utc` that complete on or after `train_cutoff_utc` are assigned `purged_train` and excluded from training.
   - Tasks created in `[train_cutoff_utc, validation_cutoff_utc)` that complete on or after `validation_cutoff_utc` are assigned `purged_validation` and excluded from validation.
3. **Resulting split sizes**:
   - **Classification**: `4,113` train / `810` validation / `900` test tasks.
   - **Regression (`src/prepare_regression_dataset.py`)**: `15,124` train snapshots (`4,113` tasks) / `2,876` validation snapshots (`810` tasks) / `3,294` test snapshots (`900` tasks).
4. **Inference-time leakage controls**:
   - Creation-time features are extracted from immutable `TaskPlanningSnapshot` records, never mutated current task fields.
   - Dynamic workflow features (`current_state`, `state_age_hours`, `in_progress_hours`, `in_review_hours`, `rework_count`, `review_count`) are reconstructed strictly from `TaskActivity` events occurring at or before the selected checkpoint timestamp (`<= prediction_at_utc`).

## 4. Model Selection and Test Results

### Classification — Model A (`src/train_classification.py`, `src/evaluate_classification.py`)

Evaluated `31` trials across `DummyClassifier` (`prior`), `LogisticRegression`, `KNeighborsClassifier`, `DecisionTreeClassifier`, `RandomForestClassifier`, and sigmoid-calibrated RBF `SVC` over `full` (9 features) and `planning_only` (1 feature: `initial_planned_duration_hours`) feature sets at decision threshold `0.5`.

- **Selected model**: `random_forest` (`full`, `max_depth=10`)
- **Validation metrics** (`810` tasks): ROC-AUC `0.8094`, Accuracy `0.7222`, F1 `0.7097`, Brier `0.1814`
- **Test metrics** (`900` tasks, `466` late):
  - **ROC-AUC**: `0.7931` (95% bootstrap CI `[0.7642, 0.8222]`, `1,000` samples)
  - **Accuracy**: `0.7300`
  - **Precision / Recall / F1**: `0.7687` / `0.6845` / `0.7242`
  - **Average Precision / Brier**: `0.8043` / `0.1869`
  - **Ablation gain vs. `planning_only`**: `+0.0237` ROC-AUC (95% CI `[0.0102, 0.0376]`)

### Regression — Model B (`src/train_regression.py`, `src/evaluate_regression.py`)

Evaluated `32` trials across `DummyRegressor` (`median`), `Ridge`, `KNeighborsRegressor`, `DecisionTreeRegressor`, `RandomForestRegressor`, and RBF `SVR` over `static` (10 features) and `dynamic` (16 features) sets, plus a planning heuristic baseline (`max(0, initial_planned_duration_hours - elapsed_hours)`).

- **Selected model**: `svr` (`dynamic`, `C=10.0`, `kernel="rbf"`, `epsilon=5.0`)
- **Validation metrics** (`2,876` snapshots / `810` tasks): MAE `49.5685` hours, RMSE `84.5781` hours, R² `0.3129`
- **Test metrics** (`3,294` snapshots / `900` tasks):
  - **MAE**: `61.5738` hours (95% task-level bootstrap CI `[51.7844, 72.5398]`, `1,000` samples)
  - **RMSE**: `138.6847` hours
  - **R²**: `0.2592`
  - **Task-level MAE**: `49.1990` hours
  - **Baseline comparison**: `32.64%` MAE reduction vs. planning baseline (`91.4076` hours); beats `static` ablation by `3.6910` hours (95% CI `[2.8988, 4.5863]`)

## 5. Synthetic Robustness Evaluation (`src/evaluate_robustness.py`)

Frozen `Random Forest` and `SVR` models (no refitting) were evaluated across **12 independent synthetic runs** (`4` workload regimes × `3` seeds × `1,000` tasks each):

| Scenario | Mean Late Rate | Model A ROC-AUC (Mean) | Model A Accuracy (Mean) | Model B Dynamic MAE (Mean, h) | Model B R² (Mean) |
| --- | --- | --- | --- | --- | --- |
| `mixed` | `0.5267` | `0.7738` | `0.7000` | `69.1884` | `0.1861` |
| `normal` | `0.4140` | `0.8051` | `0.7310` | `45.9630` | `0.4242` |
| `busy` | `0.7057` | `0.8432` | `0.7007` | `84.4313` | `0.1514` |
| `variable` | `0.5517` | `0.7719` | `0.7010` | `91.8642` | `0.1112` |

## 6. Python Environment Setup and Experiment Reproduction

Requires **Python 3.14** and the pinned dependencies in [requirements.txt](requirements.txt) (including `numpy==2.6.0`, `pandas==3.1.2`, `scikit-learn==1.10.0`, `joblib==1.6.0`, `fastapi==0.170.8`, `uvicorn==0.58.0`).

```bash
cd TaskTracker.MachineLearning
python -m venv .venv
```

Activate the virtual environment:

- **Windows (PowerShell)**: `.venv\Scripts\Activate.ps1`
- **Linux / macOS**: `source .venv/bin/activate`

Install pinned dependencies:

```bash
pip install -r requirements.txt
```

Reproduce the full synthetic pipeline in order (from `TaskTracker.MachineLearning/`):

```bash
python src/generate_synthetic_data.py
python src/validate_dataset.py
python src/analyze_dataset.py
python src/prepare_dataset.py
python src/train_classification.py
python src/evaluate_classification.py
python src/prepare_regression_dataset.py
python src/train_regression.py
python src/evaluate_regression.py
python src/evaluate_robustness.py
```

Run standalone CLI inference with the built-in synthetic example or a custom JSON snapshot:

```bash
python src/predict_task.py
python src/predict_task.py --input path/to/snapshot.json
```

## 7. FastAPI Inference Service (`src/api.py`)

Start the local REST service:

```bash
python -m uvicorn api:app --app-dir src --host 127.0.0.1 --port 8001
```

### Endpoints

- `GET /health`: Returns service readiness, `model_training_data`, `experimental`, `real_world_validated`, and the verified SHA-256 hashes of both loaded models.
- `POST /predict`: Accepts a strict JSON snapshot (`extra="forbid"`, `allow_inf_nan=False`) containing the `16` features (`9` initial planning features + `elapsed_hours` in `{0, 24, 48, 72, 168, 336}` + `6` dynamic workflow-state features). Validates workflow duration consistency (`state_age_hours`, `in_progress_hours`, `in_review_hours`, `rework_count <= review_count`) and returns both predictions along with provenance and model SHA-256 hashes.

### Startup Integrity Verification (`src/predict_task.py`)

Before serving requests, `load_models` verifies:
- `selection_manifest.json` SHA-256 matches `test_summary.json` (`selection_manifest_sha256`).
- `full__random_forest.joblib` and `dynamic__svr.joblib` SHA-256 hashes match their manifests.
- `data_source == "synthetic"`, decision threshold (`0.5`), regression floor (`0`), feature names/order, and pinned runtime library versions (`scikit-learn`, `numpy`, `pandas`, `joblib`).

Any mismatch raises an error at startup rather than silently falling back to an unverified model.

### Minimal Deployment Artifact Layout

Datasets, `.venv`, and experiment artifacts are excluded from Git (`.gitignore`) and Docker build contexts (`.dockerignore`). Containerized deployments mount only the 6 required files read-only at `/app/artifacts`:

```text
artifacts/
├── classification/
│   ├── test/test_summary.json
│   └── validation/
│       ├── selection_manifest.json
│       └── models/full__random_forest.joblib
└── regression/
    ├── test/test_summary.json
    └── validation/
        ├── selection_manifest.json
        └── models/dynamic__svr.joblib
```

## 8. Application, Docker, and Production Integration

- **ASP.NET Core Backend**:
  - `MlPredictionHttpClient` calls `http://ml:8001` (configurable via `MlPrediction__BaseUrl`, `MlPrediction__Enabled`, `MlPrediction__TimeoutSeconds`), enforcing snake_case contracts, timeouts, cancellation tokens, and provenance validation.
  - `TaskMlFeatureExtractor` extracts initial features from immutable `TaskPlanningSnapshot` records and dynamic features from `TaskActivity` up to the chosen checkpoint.
  - `MlPredictionController` exposes `GET /api/ml-predictions/consent`, `PUT /api/ml-predictions/consent`, and `GET /api/ml-predictions/tasks/{taskId}?checkpointHours=...` across all authorized task types (personal, assigned, shared, collaborative, and workspace tasks).
  - Inference consent is stored separately from dataset-training consent in `UserMlInferenceConsentEvents` (migration `AddMlInferenceConsent`). No user IDs, titles, descriptions, or tokens are sent to the Python service. If the Python service is unavailable, the API returns `503 Service Unavailable` for prediction requests while normal task operations continue unaffected.
- **React Frontend**:
  - `TaskMlPredictionPanel` displays creation-time delay risk, checkpoint-based remaining time, explicit checkpoint timestamp/age, model metadata, and experimental synthetic disclosures, with selector controls for accessible checkpoints.
  - `PrivacySettingsPage` allows users to explicitly grant or revoke experimental ML inference consent independently of training-data consent.
- **Docker, CI, and Production**:
  - [Dockerfile](Dockerfile) runs `python:3.14-slim` as non-root UID/GID `1654` with a `/health` check.
  - Both [compose.yaml](../compose.yaml) and [compose.production.yaml](../compose.production.yaml) gate the `ml` service behind `--profile ml`, using a read-only artifact bind mount, `read_only: true` root filesystem, `cap_drop: [ALL]`, `768m` memory limit in production, no exposed host ports, and an internal `ml_inference` network shared only with `api`.
  - GitHub Actions (`.github/workflows/validate.yml`) validates `--profile ml` Compose configurations and builds the `ml` container image without embedding model artifacts.
