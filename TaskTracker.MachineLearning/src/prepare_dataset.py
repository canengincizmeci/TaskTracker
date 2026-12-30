import hashlib
import json
from pathlib import Path

import numpy as np
import pandas as pd


ROOT = Path(__file__).resolve().parent.parent

NUMERIC_FEATURES = [
    "initial_planned_duration_hours",
    "initial_priority_level",
    "created_hour_local",
    "is_workspace_task",
    "initial_title_length",
    "initial_description_length",
]

CATEGORICAL_FEATURES = [
    "created_day_of_week",
    "initial_assignment_state",
    "initial_visibility",
]

FEATURES = NUMERIC_FEATURES + CATEGORICAL_FEATURES
TARGET = "is_late"


def sha256(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def prepare(input_dir, eda_dir, output_dir):
    manifest = json.loads(
        (input_dir / "manifest.json").read_text(encoding="utf-8")
    )

    eda = json.loads(
        (eda_dir / "eda_summary.json").read_text(encoding="utf-8")
    )

    if manifest["data_source"] != "synthetic":
        raise ValueError("Unexpected data source.")

    for name, expected in manifest["file_sha256"].items():
        if sha256(input_dir / name) != expected:
            raise ValueError(f"Source file changed: {name}")

        if eda["file_sha256"][name] != expected:
            raise ValueError(f"EDA source mismatch: {name}")

    tasks = pd.read_csv(input_dir / "task_creation.csv")
    outcomes = pd.read_csv(input_dir / "task_outcomes.csv")

    data = tasks.merge(
        outcomes[["task_id", "completed_at_utc"]],
        on="task_id",
        validate="one_to_one"
    )

    created = pd.to_datetime(
        data.created_at_utc,
        utc=True
    )

    completed = pd.to_datetime(
        data.completed_at_utc,
        utc=True
    )

    c1 = pd.Timestamp(eda["train_cutoff_utc"])
    c2 = pd.Timestamp(eda["validation_cutoff_utc"])

    ordered = created.sort_values().reset_index(drop=True)

    if c1 != ordered.iloc[int(len(data) * 0.70)]:
        raise ValueError("Training cutoff mismatch.")

    if c2 != ordered.iloc[int(len(data) * 0.85)]:
        raise ValueError("Validation cutoff mismatch.")

    train_candidates = created < c1

    validation_candidates = (
        (created >= c1) & (created < c2)
    )

    test_candidates = created >= c2

    train_mask = train_candidates & (completed < c1)

    validation_mask = (
        validation_candidates & (completed < c2)
    )

    test_mask = test_candidates

    data["split"] = np.select(
        [
            train_mask,
            validation_mask,
            test_mask,
            train_candidates,
            validation_candidates,
        ],
        [
            "train",
            "validation",
            "test",
            "purged_train",
            "purged_validation",
        ],
        default="invalid"
    )

    if data.split.eq("invalid").any():
        raise ValueError("Unassigned task.")

    if len(data[train_mask]) != eda["train_tasks"]:
        raise ValueError("Training set does not match EDA.")

    columns = ["task_id"] + FEATURES + [TARGET]

    output_dir.mkdir(parents=True, exist_ok=True)

    files = {}
    ids = {}

    for name in ["train", "validation", "test"]:
        frame = data.loc[
            data.split == name,
            columns
        ].copy()

        if frame.empty:
            raise ValueError(f"Empty split: {name}")

        if frame[FEATURES].isna().any().any():
            raise ValueError(f"Missing feature value: {name}")

        ids[name] = set(frame.task_id)

        if len(ids[name]) != len(frame):
            raise ValueError(f"Duplicate task ID: {name}")

        filename = f"{name}.csv"

        frame.to_csv(
            output_dir / filename,
            index=False,
            lineterminator="\n"
        )

        files[filename] = sha256(output_dir / filename)

        print(f"{name}: {len(frame)} tasks")

    if (
        ids["train"] & ids["validation"]
        or ids["train"] & ids["test"]
        or ids["validation"] & ids["test"]
    ):
        raise ValueError("Task overlap between splits.")

    data[["task_id", "split"]].to_csv(
        output_dir / "task_splits.csv",
        index=False,
        lineterminator="\n"
    )

    files["task_splits.csv"] = sha256(
        output_dir / "task_splits.csv"
    )

    counts = {
        name: int(data.split.eq(name).sum())
        for name in [
            "train",
            "validation",
            "test",
            "purged_train",
            "purged_validation"
        ]
    }

    report = {
        "data_source": "synthetic",
        "target": TARGET,
        "id_column": "task_id",
        "numeric_features": NUMERIC_FEATURES,
        "categorical_features": CATEGORICAL_FEATURES,
        "feature_sets": {
            "planning_only": [
                "initial_planned_duration_hours"
            ],
            "full": FEATURES,
        },
        "train_cutoff_utc": c1.isoformat(),
        "validation_cutoff_utc": c2.isoformat(),
        "test_outcome_observation_end_utc": completed.max().isoformat(),
        "counts": counts,
        "source_hashes": manifest["file_sha256"],
        "prepared_hashes": files,
    }

    (output_dir / "split_manifest.json").write_text(
        json.dumps(report, indent=2) + "\n",
        encoding="utf-8"
    )

    print(f"Purged train: {counts['purged_train']}")
    print(f"Purged validation: {counts['purged_validation']}")
    print(f"Model features: {len(FEATURES)}")
    print("PASS: Temporal cutoffs")
    print("PASS: No task overlap")
    print("PASS: Creation-time feature allowlist")
    print(f"Output: {output_dir.resolve()}")


if __name__ == "__main__":
    prepare(
        ROOT / "data" / "synthetic",
        ROOT / "artifacts" / "eda",
        ROOT / "data" / "processed" / "classification"
    )