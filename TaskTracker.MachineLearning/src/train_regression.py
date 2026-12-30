import json
import platform
from pathlib import Path
from time import perf_counter

import joblib
import numpy as np
import pandas as pd
import sklearn

from sklearn.compose import ColumnTransformer
from sklearn.dummy import DummyRegressor
from sklearn.ensemble import RandomForestRegressor
from sklearn.linear_model import Ridge
from sklearn.metrics import mean_absolute_error, mean_squared_error, r2_score
from sklearn.model_selection import ParameterGrid
from sklearn.neighbors import KNeighborsRegressor
from sklearn.pipeline import Pipeline
from sklearn.preprocessing import OneHotEncoder, StandardScaler
from sklearn.svm import SVR
from sklearn.tree import DecisionTreeRegressor

from prepare_dataset import ROOT, sha256
from prepare_regression_dataset import (
    STATIC, DYNAMIC, TARGET, CHECKPOINTS, STATES,
    NUMERIC_FEATURES, CATEGORICAL_FEATURES
)


SEED = 42
FEATURE_SETS = {"static": STATIC, "dynamic": DYNAMIC}

NUMERIC = NUMERIC_FEATURES + [
    "elapsed_hours", "state_age_hours", "in_progress_hours",
    "in_review_hours", "rework_count", "review_count"
]
CATEGORICAL = CATEGORICAL_FEATURES + ["current_state"]


def build_pipeline(name, params, features):
    preprocess = ColumnTransformer([
        ("numeric", StandardScaler(), [c for c in NUMERIC if c in features]),
        ("categorical", OneHotEncoder(handle_unknown="ignore"),
         [c for c in CATEGORICAL if c in features]),
    ])

    models = {
        "dummy": DummyRegressor(strategy="median"),
        "ridge": Ridge(),
        "knn": KNeighborsRegressor(weights="distance"),
        "decision_tree": DecisionTreeRegressor(
            min_samples_leaf=10, random_state=SEED
        ),
        "random_forest": RandomForestRegressor(
            n_estimators=150, min_samples_leaf=5, random_state=SEED, n_jobs=2
        ),
        "svr": SVR(kernel="rbf", gamma="scale", epsilon=5.0, cache_size=512),
    }

    return Pipeline([
        ("preprocess", preprocess),
        ("model", models[name].set_params(**params)),
    ])


def predict(model, frame, features):
    if model is None:
        values = frame.initial_planned_duration_hours - frame.elapsed_hours
    else:
        values = model.predict(frame[features])

    return np.maximum(np.asarray(values, dtype=float), 0.0)


def evaluate(frame, prediction):
    y = frame[TARGET].to_numpy()
    prediction = np.asarray(prediction)

    if prediction.shape != y.shape or not np.isfinite(prediction).all():
        raise ValueError("Invalid predictions.")

    errors = pd.DataFrame({
        "task_id": frame.task_id.to_numpy(),
        "absolute_error": np.abs(y - prediction),
    })

    return {
        "mae": float(mean_absolute_error(y, prediction)),
        "rmse": float(np.sqrt(mean_squared_error(y, prediction))),
        "r2": float(r2_score(y, prediction)) if len(y) > 1 else None,
        "task_mae": float(errors.groupby("task_id").absolute_error.mean().mean()),
    }


def rank(row):
    return row["mae"], row["rmse"]


def read_split(data_dir, manifest, name):
    path = data_dir / f"{name}.csv"
    if sha256(path) != manifest["prepared_hashes"][path.name]:
        raise ValueError(f"File changed: {path.name}")

    frame = pd.read_csv(path)
    expected = ["task_id", "prediction_at_utc", *DYNAMIC, TARGET]

    if list(frame.columns) != expected:
        raise ValueError(f"Unexpected columns: {name}")

    counts = manifest["counts"][name]

    if (
        len(frame) != counts["snapshots"]
        or frame.task_id.nunique() != counts["tasks"]
        or frame.duplicated(["task_id", "elapsed_hours"]).any()
        or frame[expected].isna().any().any()
        or not np.isfinite(frame[NUMERIC + [TARGET]]).all().all()
        or not frame[TARGET].gt(0).all()
        or not frame.elapsed_hours.isin(CHECKPOINTS).all()
        or not frame.current_state.isin(STATES).all()
        or frame.loc[frame.elapsed_hours == 0, "task_id"].nunique() != counts["tasks"]
    ):
        raise ValueError(f"Invalid split: {name}")

    return frame


def train_models(data_dir, output):
    manifest_path = data_dir / "regression_manifest.json"
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))

    if (
        manifest["data_source"] != "synthetic"
        or manifest["target"] != TARGET
        or manifest["feature_sets"] != FEATURE_SETS
        or manifest["checkpoint_hours"] != CHECKPOINTS
        or manifest["numeric_features"] != NUMERIC
        or manifest["categorical_features"] != CATEGORICAL
    ):
        raise ValueError("Dataset contract mismatch.")

    train = read_split(data_dir, manifest, "train")
    validation = read_split(data_dir, manifest, "validation")

    if set(train.task_id) & set(validation.task_id):
        raise ValueError("Task overlap.")

    grids = {
        "ridge": {"alpha": [0.1, 1.0, 10.0]},
        "knn": {"n_neighbors": [5, 15, 31]},
        "decision_tree": {"max_depth": [3, 6, 10]},
        "random_forest": {"max_depth": [5, 10, None]},
        "svr": {"C": [10.0, 100.0, 500.0]},
    }

    output.mkdir(parents=True, exist_ok=True)
    model_dir = output / "models"
    model_dir.mkdir(exist_ok=True)

    trials, selected, checkpoints = [], [], []

    for feature_set, features in FEATURE_SETS.items():
        candidates = dict(grids)

        if feature_set == "static":
            candidates = {"planning_baseline": {}, "dummy": {}, **candidates}

        for name, grid in candidates.items():
            best_row, best_model, best_prediction = None, None, None

            for params in ParameterGrid(grid):
                start = perf_counter()

                if name == "planning_baseline":
                    model = None
                else:
                    model = build_pipeline(name, params, features)
                    model.fit(train[features], train[TARGET])

                fit_seconds = perf_counter() - start
                prediction = predict(model, validation, features)

                row = {
                    "model": name,
                    "feature_set": feature_set,
                    "params": params,
                    "fit_seconds": fit_seconds,
                    **evaluate(validation, prediction),
                }
                trials.append(row)

                print(
                    f"{feature_set:8} {name:20} {str(params):25} "
                    f"MAE={row['mae']:.2f} RMSE={row['rmse']:.2f} "
                    f"R2={row['r2']:.4f}", flush=True
                )

                if best_row is None or rank(row) < rank(best_row):
                    best_row = row
                    best_model = model
                    best_prediction = prediction

            filename, model_hash = None, None

            if best_model is not None:
                filename = f"models/{feature_set}__{name}.joblib"
                joblib.dump(best_model, output / filename, compress=3)
                model_hash = sha256(output / filename)

            selected.append({
                **best_row,
                "features": features,
                "model_file": filename,
                "model_sha256": model_hash,
            })

            for hour in CHECKPOINTS:
                mask = validation.elapsed_hours.eq(hour).to_numpy()

                if mask.any():
                    checkpoints.append({
                        "model": name,
                        "feature_set": feature_set,
                        "elapsed_hours": hour,
                        "snapshot_count": int(mask.sum()),
                        **evaluate(validation.loc[mask], best_prediction[mask]),
                    })

    selected.sort(key=rank)
    winner = selected[0]

    pd.DataFrame(trials).to_csv(output / "validation_trials.csv", index=False)
    pd.DataFrame(selected).to_csv(output / "validation_results.csv", index=False)
    pd.DataFrame(checkpoints).to_csv(
        output / "validation_checkpoint_results.csv", index=False
    )

    selection = {
        "data_source": "synthetic",
        "seed": SEED,
        "target": TARGET,
        "selection_rule": "Min pooled validation MAE, then RMSE",
        "prediction_floor_hours": 0,
        "train_count": len(train),
        "validation_count": len(validation),
        "train_tasks": int(train.task_id.nunique()),
        "validation_tasks": int(validation.task_id.nunique()),
        "trial_count": len(trials),
        "source_regression_manifest_sha256": sha256(manifest_path),
        "prepared_hashes": manifest["prepared_hashes"],
        "python_version": platform.python_version(),
        "numpy_version": np.__version__,
        "pandas_version": pd.__version__,
        "sklearn_version": sklearn.__version__,
        "joblib_version": joblib.__version__,
        "winner": winner,
        "selected_models": selected,
        "test_evaluated": False,
    }

    (output / "selection_manifest.json").write_text(
        json.dumps(selection, indent=2) + "\n", encoding="utf-8"
    )

    columns = ["model", "feature_set", "mae", "rmse", "r2", "task_mae"]
    print("\nValidation results (MAE, RMSE and task MAE in hours):")
    print(pd.DataFrame(selected)[columns].round(4).to_string(index=False))
    print(f"\nTotal trials: {len(trials)}")
    print(f"Selected model: {winner['model']} / {winner['feature_set']}")
    print(f"Selected parameters: {winner['params']}")
    print(f"Validation MAE: {winner['mae']:.4f} hours")
    print("Test dataset was not evaluated.")
    print(f"Output: {output.resolve()}")


if __name__ == "__main__":
    train_models(
        ROOT / "data" / "processed" / "regression",
        ROOT / "artifacts" / "regression" / "validation"
    )