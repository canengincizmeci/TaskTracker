import json
import math

import pandas as pd

from prepare_dataset import (
    ROOT, FEATURES, NUMERIC_FEATURES, CATEGORICAL_FEATURES, sha256
)


CHECKPOINTS = [0, 24, 48, 72, 168, 336]
SPLITS = ["train", "validation", "test"]
STATES = ["Pending", "InProgress", "InReview"]

STATIC = FEATURES + ["elapsed_hours"]
DYNAMIC = STATIC + [
    "current_state", "state_age_hours", "in_progress_hours",
    "in_review_hours", "rework_count", "review_count"
]
TARGET = "remaining_hours"


def snapshot(history, at):
    prefix = [event for event in history if event.event_at_utc <= at]
    if not prefix or prefix[-1].state not in STATES:
        raise ValueError("Invalid open task history.")

    hours = dict.fromkeys(STATES, 0.0)

    for i, event in enumerate(prefix):
        end = prefix[i + 1].event_at_utc if i + 1 < len(prefix) else at
        hours[event.state] += (end - event.event_at_utc).total_seconds() / 3600

    elapsed = (at - prefix[0].event_at_utc).total_seconds() / 3600
    if not math.isclose(sum(hours.values()), elapsed, abs_tol=1e-6):
        raise ValueError("Workflow duration mismatch.")

    return {
        "current_state": prefix[-1].state,
        "state_age_hours": (at - prefix[-1].event_at_utc).total_seconds() / 3600,
        "in_progress_hours": hours["InProgress"],
        "in_review_hours": hours["InReview"],
        "rework_count": sum(e.event == "ChangesRequested" for e in prefix),
        "review_count": sum(
            e.event in {"SubmittedForReview", "ResubmittedForReview"}
            for e in prefix
        ),
    }


def prepare(source, classification, output):
    manifest = json.loads((source / "manifest.json").read_text(encoding="utf-8"))
    split_path = classification / "split_manifest.json"
    split = json.loads(split_path.read_text(encoding="utf-8"))

    if manifest["data_source"] != "synthetic" or split["data_source"] != "synthetic":
        raise ValueError("Unexpected data source.")
    if manifest["file_sha256"] != split["source_hashes"]:
        raise ValueError("Source mismatch.")

    for name, expected in manifest["file_sha256"].items():
        if sha256(source / name) != expected:
            raise ValueError(f"Source file changed: {name}")

    assignment_path = classification / "task_splits.csv"
    if sha256(assignment_path) != split["prepared_hashes"]["task_splits.csv"]:
        raise ValueError("Task split file changed.")

    tasks = pd.read_csv(source / "task_creation.csv")
    outcomes = pd.read_csv(source / "task_outcomes.csv")
    events = pd.read_csv(source / "task_workflow_events.csv")
    assignments = pd.read_csv(assignment_path)

    for frame, column in [
        (tasks, "created_at_utc"),
        (outcomes, "completed_at_utc"),
        (events, "event_at_utc"),
    ]:
        frame[column] = pd.to_datetime(frame[column], utc=True)

    if not (set(tasks.task_id) == set(outcomes.task_id)
            == set(events.task_id) == set(assignments.task_id)):
        raise ValueError("Task IDs do not match.")

    data = tasks.merge(
        outcomes[["task_id", "completed_at_utc"]],
        on="task_id", validate="one_to_one"
    ).merge(assignments, on="task_id", validate="one_to_one")

    if data.split.value_counts().to_dict() != split["counts"]:
        raise ValueError("Split counts do not match.")

    c1 = pd.Timestamp(split["train_cutoff_utc"])
    c2 = pd.Timestamp(split["validation_cutoff_utc"])

    histories = {
        task_id: list(group.itertuples(index=False))
        for task_id, group in events.sort_values(
            ["task_id", "event_index"]
        ).groupby("task_id")
    }

    output.mkdir(parents=True, exist_ok=True)
    hashes, counts, ids = {}, {}, {}

    for name in SPLITS:
        subset = data.loc[data.split == name]
        rows = []

        for task in subset.itertuples(index=False):
            created = task.created_at_utc
            completed = task.completed_at_utc
            history = histories[task.task_id]

            if completed <= created:
                raise ValueError("Invalid completion time.")
            if name == "train" and not (created < completed < c1):
                raise ValueError("Training cutoff violation.")
            if name == "validation" and not (c1 <= created < completed < c2):
                raise ValueError("Validation cutoff violation.")
            if name == "test" and created < c2:
                raise ValueError("Test cutoff violation.")

            if (history[0].event_at_utc != created
                    or history[-1].event_at_utc != completed
                    or history[0].state != "Pending"
                    or history[-1].state != "Completed"
                    or any(a.event_at_utc >= b.event_at_utc
                           for a, b in zip(history, history[1:]))):
                raise ValueError("Invalid event chronology.")

            for elapsed in CHECKPOINTS:
                at = created + pd.Timedelta(hours=elapsed)
                if at >= completed:
                    break

                row = {"task_id": task.task_id, "prediction_at_utc": at.isoformat()}
                row.update({feature: getattr(task, feature) for feature in FEATURES})
                row["elapsed_hours"] = elapsed
                row.update(snapshot(history, at))
                row[TARGET] = (completed - at).total_seconds() / 3600
                rows.append(row)

        frame = pd.DataFrame(rows, columns=[
            "task_id", "prediction_at_utc", *DYNAMIC, TARGET
        ])

        ids[name] = set(frame.task_id)
        if ids[name] != set(subset.task_id):
            raise ValueError("Missing task snapshots.")
        if frame.duplicated(["task_id", "prediction_at_utc"]).any():
            raise ValueError("Duplicate snapshots.")
        if frame[DYNAMIC + [TARGET]].isna().any().any():
            raise ValueError("Missing values.")
        if not frame[TARGET].gt(0).all():
            raise ValueError("Invalid remaining time.")

        path = output / f"{name}.csv"
        frame.to_csv(path, index=False, lineterminator="\n")
        hashes[path.name] = sha256(path)
        counts[name] = {"tasks": len(ids[name]), "snapshots": len(frame)}

        print(f"{name}: {len(ids[name])} tasks, {len(frame)} snapshots")
        print(frame.elapsed_hours.value_counts().sort_index().to_string())

    if any(ids[a] & ids[b] for i, a in enumerate(SPLITS) for b in SPLITS[i + 1:]):
        raise ValueError("Task overlap.")

    report = {
        "data_source": "synthetic",
        "target": TARGET,
        "checkpoint_hours": CHECKPOINTS,
        "numeric_features": NUMERIC_FEATURES + [
            "elapsed_hours", "state_age_hours", "in_progress_hours",
            "in_review_hours", "rework_count", "review_count"
        ],
        "categorical_features": CATEGORICAL_FEATURES + ["current_state"],
        "feature_sets": {"static": STATIC, "dynamic": DYNAMIC},
        "counts": counts,
        "train_cutoff_utc": c1.isoformat(),
        "validation_cutoff_utc": c2.isoformat(),
        "source_hashes": manifest["file_sha256"],
        "classification_split_manifest_sha256": sha256(split_path),
        "prepared_hashes": hashes,
    }

    (output / "regression_manifest.json").write_text(
        json.dumps(report, indent=2) + "\n", encoding="utf-8"
    )

    print(f"Static features: {len(STATIC)}")
    print(f"Dynamic features: {len(DYNAMIC)}")
    print("PASS: Original task splits preserved")
    print("PASS: Temporal cutoffs")
    print("PASS: Open-task snapshots and observed event prefixes")
    print("PASS: Positive remaining time")
    print(f"Output: {output.resolve()}")


if __name__ == "__main__":
    prepare(
        ROOT / "data" / "synthetic",
        ROOT / "data" / "processed" / "classification",
        ROOT / "data" / "processed" / "regression"
    )