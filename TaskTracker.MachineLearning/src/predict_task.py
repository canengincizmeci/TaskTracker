import argparse
import json
import math
from pathlib import Path

import joblib
import numpy as np
import pandas as pd
import sklearn

from prepare_dataset import FEATURES, ROOT, sha256
from prepare_regression_dataset import CHECKPOINTS, DYNAMIC, STATES


EXAMPLE = {
    "initial_planned_duration_hours": 72.0,
    "initial_priority_level": 2,
    "created_hour_local": 10,
    "is_workspace_task": 1,
    "initial_title_length": 34,
    "initial_description_length": 180,
    "created_day_of_week": 1,
    "initial_assignment_state": "SelfAssigned",
    "initial_visibility": "Shared",
    "elapsed_hours": 24,
    "current_state": "InProgress",
    "state_age_hours": 18,
    "in_progress_hours": 18,
    "in_review_hours": 0,
    "rework_count": 0,
    "review_count": 0,
}


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8"))


def validate_input(values):
    if not isinstance(values, dict) or set(values) != set(DYNAMIC):
        raise ValueError("Input must contain exactly the 16 snapshot features.")

    categories = {
        "initial_assignment_state": {"Unassigned", "SelfAssigned", "Delegated"},
        "initial_visibility": {"Private", "Shared", "Public"},
        "current_state": set(STATES),
    }
    for name, allowed in categories.items():
        if not isinstance(values[name], str) or values[name] not in allowed:
            raise ValueError(f"Invalid category: {name}")

    integers = {
        "initial_priority_level": (0, 3),
        "created_hour_local": (0, 23),
        "created_day_of_week": (0, 6),
        "is_workspace_task": (0, 1),
        "initial_title_length": (1, None),
        "initial_description_length": (0, None),
        "rework_count": (0, None),
        "review_count": (0, None),
    }
    for name, (lower, upper) in integers.items():
        v = values[name]
        if type(v) is not int or v < lower or (upper is not None and v > upper):
            raise ValueError(f"Invalid integer: {name}")

    for name in ["initial_planned_duration_hours", "elapsed_hours",
                 "state_age_hours", "in_progress_hours", "in_review_hours"]:
        v = values[name]
        if type(v) not in (int, float) or not math.isfinite(v) or v < 0:
            raise ValueError(f"Invalid duration: {name}")

    elapsed = values["elapsed_hours"]
    age = values["state_age_hours"]
    progress = values["in_progress_hours"]
    review = values["in_review_hours"]
    state = values["current_state"]
    tolerance = 1e-6

    if values["initial_planned_duration_hours"] <= 0:
        raise ValueError("Initial planned duration must be positive.")
    if elapsed not in CHECKPOINTS:
        raise ValueError(f"Supported elapsed hours: {CHECKPOINTS}")
    if age > elapsed + tolerance or progress + review > elapsed + tolerance:
        raise ValueError("Inconsistent workflow durations.")

    state_hours = {
        "Pending": elapsed - progress - review,
        "InProgress": progress,
        "InReview": review,
    }
    if age > state_hours[state] + tolerance:
        raise ValueError("State age exceeds time spent in current state.")
    if values["rework_count"] > values["review_count"]:
        raise ValueError("Rework count exceeds review count.")
    if state == "InReview" and values["review_count"] == 0:
        raise ValueError("Missing review event.")
    if elapsed == 0 and (state != "Pending" or values["review_count"] != 0
                         or values["rework_count"] != 0):
        raise ValueError("A new task must have an initial pending snapshot.")


def load_winner(artifacts, problem, model_name, feature_set, features, params):
    validation = artifacts / problem / "validation"
    manifest_path = validation / "selection_manifest.json"
    manifest = read_json(manifest_path)
    summary = read_json(artifacts / problem / "test" / "test_summary.json")
    winner = manifest["winner"]

    expected_file = f"models/{feature_set}__{model_name}.joblib"
    model_path = validation / expected_file

    if (
        manifest["data_source"] != "synthetic"
        or summary["data_source"] != "synthetic"
        or summary["selection_manifest_sha256"] != sha256(manifest_path)
        or winner["model"] != model_name
        or winner["feature_set"] != feature_set
        or winner["params"] != params
        or winner["features"] != features
        or winner["model_file"] != expected_file
        or summary["selected_model"] != model_name
        or summary["selected_feature_set"] != feature_set
        or summary["selected_params"] != params
        or sha256(model_path) != winner["model_sha256"]
    ):
        raise ValueError(f"Model selection mismatch: {problem}")

    versions = {
        "sklearn_version": sklearn.__version__,
        "numpy_version": np.__version__,
        "pandas_version": pd.__version__,
        "joblib_version": joblib.__version__,
    }
    for key, version in versions.items():
        if manifest[key] != version:
            raise ValueError(f"Version mismatch: {problem}, {key}")

    if problem == "classification" and (
        manifest["threshold"] != 0.5 or summary["threshold"] != 0.5
    ):
        raise ValueError("Classification threshold mismatch.")
    if problem == "regression" and manifest["prediction_floor_hours"] != 0:
        raise ValueError("Regression prediction floor mismatch.")

    model = joblib.load(model_path)
    if list(model.feature_names_in_) != features:
        raise ValueError(f"Unexpected model features: {problem}")

    return model, winner["model_sha256"]


def load_models(artifacts):
    classifier, classifier_hash = load_winner(
        artifacts, "classification", "random_forest", "full", FEATURES,
        {"max_depth": 10}
    )
    regressor, regressor_hash = load_winner(
        artifacts, "regression", "svr", "dynamic", DYNAMIC, {"C": 10.0}
    )

    if list(classifier.classes_) != [0, 1]:
        raise ValueError("Unexpected classifier labels.")

    return classifier, classifier_hash, regressor, regressor_hash


def predict_with_models(values, models):
    validate_input(values)
    classifier, classifier_hash, regressor, regressor_hash = models

    frame = pd.DataFrame([values], columns=DYNAMIC)
    probability = float(classifier.predict_proba(frame[FEATURES])[0, 1])
    remaining = float(regressor.predict(frame[DYNAMIC])[0])

    if not math.isfinite(probability) or not 0 <= probability <= 1:
        raise ValueError("Invalid delay-risk score.")
    if not math.isfinite(remaining):
        raise ValueError("Invalid remaining-time estimate.")

    return {
        "model_training_data": "synthetic",
        "experimental": True,
        "real_world_validated": False,
        "delay_risk_at_creation": {
            "model": "random_forest",
            "score": probability,
            "threshold": 0.5,
            "predicted_late": probability >= 0.5,
            "model_sha256": classifier_hash,
        },
        "remaining_time": {
            "model": "svr",
            "elapsed_hours": values["elapsed_hours"],
            "estimated_remaining_hours": max(0.0, remaining),
            "model_sha256": regressor_hash,
        },
    }


def predict_task(values, artifacts):
    validate_input(values)
    return predict_with_models(values, load_models(artifacts))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--input", type=Path)
    args = parser.parse_args()

    values = read_json(args.input) if args.input else EXAMPLE
    result = predict_task(values, ROOT / "artifacts")
    result["input_source"] = "provided_snapshot" if args.input else "synthetic_example"
    print(json.dumps(result, indent=2, allow_nan=False))
