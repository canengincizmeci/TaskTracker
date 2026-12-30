import argparse
import hashlib
import json
import platform
from datetime import datetime, timedelta, timezone, time
from pathlib import Path

import numpy as np
import pandas as pd


VERSION = "0.1"
LOCAL_TZ = timezone(timedelta(hours=3))
START = datetime(2025, 1, 1, tzinfo=timezone.utc)

SCENARIOS = {
    "normal": (1.0, 1.0, 0.40, 0.15),
    "busy": (2.5, 1.30, 0.55, 0.30),
    "variable": (1.5, 1.10, 0.85, 0.25),
}


def utc_string(value):
    return value.astimezone(timezone.utc).isoformat(
        timespec="microseconds"
    ).replace("+00:00", "Z")


def generate(n, seed, scenario, output):
    rng = np.random.default_rng(seed)

    creation_hours = np.sort(rng.uniform(0, 365 * 24, n))
    creation_rows, outcome_rows, event_rows = [], [], []

    for task_id, hour in enumerate(creation_hours, start=1):
        created = START + timedelta(hours=float(hour))
        local = created.astimezone(LOCAL_TZ)

        case = scenario if scenario != "mixed" else str(
            rng.choice(
                ["normal", "busy", "variable"],
                p=[0.60, 0.25, 0.15]
            )
        )

        wait_factor, work_factor, work_noise, rework_p = SCENARIOS[case]

        effort = float(np.clip(
            rng.lognormal(np.log(45), 0.95), 2, 720
        ))

        priority = int(rng.choice(
            4, p=[0.15, 0.45, 0.30, 0.10]
        ))

        workspace = int(rng.random() < 0.40)

        assignment = str(rng.choice(
            ["Unassigned", "SelfAssigned", "Delegated"],
            p=[0.20, 0.35, 0.45] if workspace
            else [0.35, 0.55, 0.10],
        ))

        visibility = str(rng.choice(
            ["Private", "Shared", "Public"],
            p=[0.20, 0.65, 0.15] if workspace
            else [0.80, 0.17, 0.03],
        ))

        planned_hours = (
            1.6 * effort + 12
        ) * rng.lognormal(0, 0.50)

        planned_days = int(np.clip(
            round(planned_hours / 24 - 0.5), 0, 90
        ))

        due_date = local.date() + timedelta(days=planned_days)

        due = datetime.combine(
            due_date, time.max, tzinfo=LOCAL_TZ
        )

        planned_duration = (due - created).total_seconds() / 3600

        title_length = int(np.clip(
            rng.normal(22 + 7 * np.log1p(effort / 18), 9),
            4,
            140
        ))

        description_length = int(np.clip(
            rng.lognormal(np.log(55 + 2 * effort), 0.85),
            0,
            3000
        ))

        if rng.random() < 0.10:
            description_length = 0

        assignment_wait = {
            "Unassigned": 1.8,
            "SelfAssigned": 0.8,
            "Delegated": 1.2
        }

        urgency = [1.3, 1.0, 0.8, 0.65][priority]

        wait = max(0.25, float(
            rng.lognormal(np.log(10), 0.70)
            * wait_factor
            * assignment_wait[assignment]
            * urgency
        ))

        work = max(0.25, float(
            effort
            * work_factor
            * rng.lognormal(0, work_noise)
            * (1 + 0.12 * workspace)
        ))

        review = max(0.25, float(
            rng.lognormal(np.log(5 + 4 * workspace), 0.65)
            * wait_factor
        ))

        now = created
        events = []

        def transition(event, state, hours=0):
            nonlocal now

            now += timedelta(hours=float(hours))

            events.append({
                "task_id": task_id,
                "event_index": len(events),
                "event_at_utc": utc_string(now),
                "event": event,
                "state": state,
            })

        transition("Created", "Pending")
        transition("Started", "InProgress", wait)
        transition("SubmittedForReview", "InReview", work)

        if rng.random() < rework_p:
            transition("ChangesRequested", "InProgress", review)

            extra_work = max(0.25, float(
                effort * rng.lognormal(np.log(0.25), 0.60)
            ))

            transition(
                "ResubmittedForReview",
                "InReview",
                extra_work
            )

            review = max(0.25, float(
                rng.lognormal(np.log(4), 0.60) * wait_factor
            ))

        transition("Completed", "Completed", review)

        completed = now
        is_late = int(completed > due)

        creation_rows.append({
            "dataset_schema_version": "1.0",
            "task_id": task_id,
            "created_at_utc": utc_string(created),
            "initial_utc_offset_minutes": 180,
            "created_day_of_week": (local.weekday() + 1) % 7,
            "created_hour_local": local.hour,
            "has_initial_due_date": 1,
            "initial_due_date": due_date.isoformat(),
            "original_due_at_utc": utc_string(due),
            "initial_planned_calendar_days": planned_days,
            "initial_planned_duration_hours": round(planned_duration, 4),
            "initial_priority": ["Low", "Medium", "High", "Critical"][priority],
            "initial_priority_level": priority,
            "initial_assignment_state": assignment,
            "is_initially_assigned": int(assignment != "Unassigned"),
            "is_initially_delegated": int(assignment == "Delegated"),
            "is_workspace_task": workspace,
            "initial_visibility": visibility,
            "initial_title_length": title_length,
            "initial_description_length": description_length,
            "is_eligible": 1,
            "exclusion_reason": "",
            "is_late": is_late,
        })

        outcome_rows.append({
            "task_id": task_id,
            "completed_at_utc": utc_string(completed),
            "total_duration_hours": round(
                (completed - created).total_seconds() / 3600,
                6
            ),
            "scenario": case,
            "data_source": "synthetic",
        })

        event_rows.extend(events)

    output.mkdir(parents=True, exist_ok=True)

    tasks = pd.DataFrame(creation_rows)

    tables = {
        "task_creation.csv": tasks,
        "task_outcomes.csv": pd.DataFrame(outcome_rows),
        "task_workflow_events.csv": pd.DataFrame(event_rows),
    }

    hashes = {}

    for filename, frame in tables.items():
        path = output / filename

        frame.to_csv(
            path,
            index=False,
            encoding="utf-8",
            lineterminator="\n"
        )

        hashes[filename] = hashlib.sha256(
            path.read_bytes()
        ).hexdigest()

    manifest = {
        "data_source": "synthetic",
        "generator_version": VERSION,
        "generator_sha256": hashlib.sha256(
            Path(__file__).read_bytes()
        ).hexdigest(),
        "seed": seed,
        "task_count": n,
        "event_count": len(event_rows),
        "scenario": scenario,
        "scenario_parameters": {
            name: dict(zip(
                [
                    "waiting_multiplier",
                    "work_multiplier",
                    "work_noise",
                    "rework_probability"
                ],
                values,
            ))
            for name, values in SCENARIOS.items()
        },
        "creation_start_utc": utc_string(START),
        "creation_window_days": 365,
        "initial_utc_offset_minutes": 180,
        "scope": "Completed single-episode tasks only; all have an initial due date.",
        "python_version": platform.python_version(),
        "numpy_version": np.__version__,
        "pandas_version": pd.__version__,
        "file_sha256": hashes,
    }

    (output / "manifest.json").write_text(
        json.dumps(manifest, indent=2) + "\n",
        encoding="utf-8"
    )

    print(f"Synthetic tasks: {len(tasks)}")
    print(f"Workflow events: {len(event_rows)}")
    print(f"On-time: {int((tasks.is_late == 0).sum())}")
    print(f"Late: {int(tasks.is_late.sum())}")
    print(f"Late rate: {tasks.is_late.mean():.2%}")
    print(f"Output: {output.resolve()}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)

    parser.add_argument("--n", type=int, default=6000)
    parser.add_argument("--seed", type=int, default=42)

    parser.add_argument(
        "--scenario",
        choices=["mixed", *SCENARIOS],
        default="mixed"
    )

    parser.add_argument(
        "--output",
        type=Path,
        default=Path(__file__).resolve().parent.parent / "data" / "synthetic",
    )

    args = parser.parse_args()

    if args.n < 1:
        parser.error("--n must be positive")

    if args.seed < 0:
        parser.error("--seed must be non-negative")

    generate(args.n, args.seed, args.scenario, args.output)