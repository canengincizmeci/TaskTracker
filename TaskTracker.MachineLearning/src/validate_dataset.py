import argparse
import hashlib
import json
from pathlib import Path

import numpy as np
import pandas as pd


def validate(path):
    checks = []

    def check(condition, name):
        if not bool(condition):
            raise ValueError(f"FAILED: {name}")
        checks.append(name)
        print(f"PASS: {name}")

    manifest = json.loads(
        (path / "manifest.json").read_text(encoding="utf-8")
    )

    filenames = [
        "task_creation.csv",
        "task_outcomes.csv",
        "task_workflow_events.csv"
    ]

    check(
        manifest["data_source"] == "synthetic",
        "Synthetic data provenance"
    )

    for name in filenames:
        actual_hash = hashlib.sha256(
            (path / name).read_bytes()
        ).hexdigest()

        check(
            actual_hash == manifest["file_sha256"][name],
            f"SHA-256: {name}"
        )

    generator = Path(__file__).with_name(
        "generate_synthetic_data.py"
    )

    check(
        hashlib.sha256(generator.read_bytes()).hexdigest()
        == manifest["generator_sha256"],
        "Generator version hash"
    )

    tasks = pd.read_csv(
        path / filenames[0],
        keep_default_na=False
    )

    outcomes = pd.read_csv(
        path / filenames[1],
        keep_default_na=False
    )

    events = pd.read_csv(
        path / filenames[2],
        keep_default_na=False
    )

    columns = (
        "dataset_schema_version,task_id,created_at_utc,initial_utc_offset_minutes,"
        "created_day_of_week,created_hour_local,has_initial_due_date,initial_due_date,"
        "original_due_at_utc,initial_planned_calendar_days,initial_planned_duration_hours,"
        "initial_priority,initial_priority_level,initial_assignment_state,"
        "is_initially_assigned,is_initially_delegated,is_workspace_task,initial_visibility,"
        "initial_title_length,initial_description_length,is_eligible,exclusion_reason,is_late"
    ).split(",")

    check(
        list(tasks.columns) == columns,
        "Creation schema: 23 columns"
    )

    check(
        len(tasks) == len(outcomes) == manifest["task_count"],
        "Task count"
    )

    check(
        len(events) == manifest["event_count"],
        "Event count"
    )

    check(
        tasks.task_id.is_unique and outcomes.task_id.is_unique,
        "Unique task IDs"
    )

    check(
        set(tasks.task_id) == set(outcomes.task_id) == set(events.task_id),
        "Matching task IDs across files"
    )

    check(
        outcomes.data_source.eq("synthetic").all(),
        "Outcome provenance"
    )

    check(
        tasks.is_eligible.eq(1).all()
        and tasks.has_initial_due_date.eq(1).all()
        and tasks.exclusion_reason.eq("").all(),
        "Eligibility fields"
    )

    data = tasks.merge(
        outcomes,
        on="task_id",
        validate="one_to_one"
    )

    created = pd.to_datetime(data.created_at_utc, utc=True)
    due = pd.to_datetime(data.original_due_at_utc, utc=True)
    completed = pd.to_datetime(data.completed_at_utc, utc=True)

    check(
        (completed > created).all()
        and (due >= created).all(),
        "Date chronology"
    )

    check(
        set(data.is_late) == {0, 1},
        "Both target classes present"
    )

    check(
        data.is_late.eq((completed > due).astype(int)).all(),
        "Delay labels"
    )

    check(
        np.allclose(
            data.total_duration_hours,
            (completed - created).dt.total_seconds() / 3600,
            rtol=0,
            atol=1e-6
        ),
        "Completion durations"
    )

    check(
        np.allclose(
            data.initial_planned_duration_hours,
            (due - created).dt.total_seconds() / 3600,
            rtol=0,
            atol=0.000051
        ),
        "Planned durations"
    )

    local_created = created + pd.to_timedelta(
        data.initial_utc_offset_minutes,
        unit="m"
    )

    local_due = due + pd.to_timedelta(
        data.initial_utc_offset_minutes,
        unit="m"
    )

    check(
        data.created_hour_local.eq(local_created.dt.hour).all()
        and data.created_day_of_week.eq(
            (local_created.dt.day_of_week + 1) % 7
        ).all(),
        "Local creation fields"
    )

    check(
        data.initial_due_date.eq(
            local_due.dt.strftime("%Y-%m-%d")
        ).all()
        and data.initial_planned_calendar_days.eq(
            (
                local_due.dt.normalize()
                - local_created.dt.normalize()
            ).dt.days
        ).all()
        and (local_due - local_due.dt.normalize()).eq(
            pd.Timedelta(days=1)
            - pd.Timedelta(microseconds=1)
        ).all(),
        "Local due date and calendar days"
    )

    check(
        data.initial_priority.map({
            "Low": 0,
            "Medium": 1,
            "High": 2,
            "Critical": 3
        }).eq(data.initial_priority_level).all(),
        "Priority encoding"
    )

    check(
        data.initial_assignment_state.isin([
            "Unassigned",
            "SelfAssigned",
            "Delegated"
        ]).all()
        and data.is_initially_assigned.eq(
            data.initial_assignment_state.ne("Unassigned")
        ).all()
        and data.is_initially_delegated.eq(
            data.initial_assignment_state.eq("Delegated")
        ).all(),
        "Assignment encoding"
    )

    events["event_at_utc"] = pd.to_datetime(
        events.event_at_utc,
        utc=True
    )

    events = events.sort_values([
        "task_id",
        "event_index"
    ])

    groups = events.groupby("task_id", sort=False)

    check(
        events.event_index.eq(groups.cumcount()).all(),
        "Sequential event indices"
    )

    check(
        (
            groups.event_at_utc.diff().dropna()
            > pd.Timedelta(0)
        ).all(),
        "Strict event chronology"
    )

    normal = [
        ("Created", "Pending"),
        ("Started", "InProgress"),
        ("SubmittedForReview", "InReview"),
        ("Completed", "Completed"),
    ]

    rework = normal[:3] + [
        ("ChangesRequested", "InProgress"),
        ("ResubmittedForReview", "InReview"),
    ] + normal[3:]

    check(
        all(
            list(zip(group.event, group.state)) in (normal, rework)
            for _, group in groups
        ),
        "Valid workflow transitions"
    )

    indexed = data.set_index("task_id")

    check(
        groups.event_at_utc.first().eq(
            pd.to_datetime(indexed.created_at_utc, utc=True)
        ).all()
        and groups.event_at_utc.last().eq(
            pd.to_datetime(indexed.completed_at_utc, utc=True)
        ).all(),
        "Workflow endpoints match task dates"
    )

    report = {
        "status": "passed",
        "task_count": len(tasks),
        "event_count": len(events),
        "late_count": int(tasks.is_late.sum()),
        "late_rate": float(tasks.is_late.mean()),
        "checks": checks,
        "file_sha256": manifest["file_sha256"],
    }

    (path / "validation_report.json").write_text(
        json.dumps(report, indent=2) + "\n",
        encoding="utf-8"
    )

    print(f"\nAll {len(checks)} checks passed.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()

    parser.add_argument(
        "--input",
        type=Path,
        default=Path(__file__).resolve().parent.parent / "data" / "synthetic",
    )

    args = parser.parse_args()
    validate(args.input)