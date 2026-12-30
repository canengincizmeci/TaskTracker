import argparse
import hashlib
import json
from pathlib import Path

import matplotlib

matplotlib.use("Agg")

import matplotlib.pyplot as plt
import numpy as np
import pandas as pd


def analyze(input_dir, output_dir):
    manifest = json.loads(
        (input_dir / "manifest.json").read_text(encoding="utf-8")
    )

    validation = json.loads(
        (input_dir / "validation_report.json").read_text(encoding="utf-8")
    )

    if validation["status"] != "passed":
        raise ValueError("Dataset validation is required.")

    for name, expected in manifest["file_sha256"].items():
        actual = hashlib.sha256(
            (input_dir / name).read_bytes()
        ).hexdigest()

        if actual != expected or actual != validation["file_sha256"][name]:
            raise ValueError(f"Dataset changed: {name}")

    tasks = pd.read_csv(input_dir / "task_creation.csv")
    outcomes = pd.read_csv(input_dir / "task_outcomes.csv")

    data = tasks.merge(
        outcomes,
        on="task_id",
        validate="one_to_one"
    )

    data["created_at_utc"] = pd.to_datetime(
        data.created_at_utc,
        utc=True
    )

    data["completed_at_utc"] = pd.to_datetime(
        data.completed_at_utc,
        utc=True
    )

    data = data.sort_values("created_at_utc").reset_index(drop=True)

    n = len(data)
    train_cutoff = data.created_at_utc.iloc[int(n * 0.70)]
    validation_cutoff = data.created_at_utc.iloc[int(n * 0.85)]

    candidates = data[data.created_at_utc < train_cutoff]

    train = candidates[
        candidates.completed_at_utc < train_cutoff
    ].copy()

    if len(train) == 0:
        raise ValueError("Training subset is empty.")

    output_dir.mkdir(parents=True, exist_ok=True)
    plt.style.use("seaborn-v0_8-whitegrid")

    def save(fig, name):
        fig.tight_layout()
        fig.savefig(
            output_dir / name,
            dpi=300,
            bbox_inches="tight"
        )
        plt.close(fig)

    counts = train.is_late.value_counts().reindex(
        [0, 1],
        fill_value=0
    )

    fig, ax = plt.subplots(figsize=(6, 4))

    bars = ax.bar(
        ["On time", "Late"],
        counts,
        color=["#2a9d8f", "#e76f51"]
    )

    ax.bar_label(bars)
    ax.set_ylabel("Number of tasks")
    ax.set_title("Synthetic training subset: class distribution")

    save(fig, "01_class_distribution.png")

    durations = train[[
        "initial_planned_duration_hours",
        "total_duration_hours"
    ]]

    values = durations.to_numpy()
    positive = values[values > 0]

    bins = np.geomspace(
        positive.min(),
        positive.max(),
        35
    )

    fig, ax = plt.subplots(figsize=(8, 5))

    ax.hist(
        durations.iloc[:, 0],
        bins=bins,
        alpha=0.65,
        label="Planned",
        color="#457b9d"
    )

    ax.hist(
        durations.iloc[:, 1],
        bins=bins,
        alpha=0.65,
        label="Actual",
        color="#e76f51"
    )

    ax.set_xscale("log")
    ax.set_xlabel("Calendar hours (log scale)")
    ax.set_ylabel("Number of tasks")
    ax.legend()
    ax.set_title("Planned and actual duration")

    save(fig, "02_duration_distribution.png")

    categoricals = {
        "initial_priority": [
            "Low", "Medium", "High", "Critical"
        ],
        "initial_assignment_state": [
            "Unassigned", "SelfAssigned", "Delegated"
        ],
        "scenario": [
            "normal", "busy", "variable"
        ],
    }

    fig, axes = plt.subplots(1, 3, figsize=(15, 4.5))

    for ax, (column, order) in zip(axes, categoricals.items()):
        stats = train.groupby(column).is_late.agg(
            task_count="size",
            late_count="sum",
            late_rate="mean"
        ).reindex(order).dropna()

        stats.to_csv(
            output_dir / f"{column}_summary.csv"
        )

        bars = ax.bar(
            stats.index,
            stats.late_rate * 100,
            color="#457b9d"
        )

        ax.bar_label(bars, fmt="%.1f%%", padding=3)
        ax.set_ylim(0, 110)
        ax.set_ylabel("Late tasks (%)")

        ax.set_title(
            column.replace("initial_", "")
            .replace("_", " ").title()
        )

        ax.tick_params(axis="x", rotation=20)

        print(f"\n{column}:")
        print(stats.round(4).to_string())

    save(fig, "03_delay_by_category.png")

    fig, ax = plt.subplots(figsize=(7, 6))

    for label, color, name in [
        (0, "#2a9d8f", "On time"),
        (1, "#e76f51", "Late")
    ]:
        group = train[train.is_late == label]

        ax.scatter(
            group.initial_planned_duration_hours,
            group.total_duration_hours,
            s=9,
            alpha=0.35,
            c=color,
            label=name
        )

    lower, upper = positive.min(), positive.max()

    ax.plot(
        [lower, upper],
        [lower, upper],
        "--",
        color="black",
        label="Actual = planned"
    )

    ax.set_xscale("log")
    ax.set_yscale("log")
    ax.set_xlabel("Planned duration (hours)")
    ax.set_ylabel("Actual duration (hours)")
    ax.set_title("Planned vs. actual duration")
    ax.legend()

    save(fig, "04_planned_vs_actual.png")

    numeric_features = [
        "created_hour_local",
        "created_day_of_week",
        "initial_planned_duration_hours",
        "initial_priority_level",
        "is_initially_assigned",
        "is_initially_delegated",
        "is_workspace_task",
        "initial_title_length",
        "initial_description_length",
        "is_late",
    ]

    corr = train[numeric_features].corr(method="spearman")

    corr.to_csv(
        output_dir / "spearman_correlation.csv"
    )

    labels = [
        name.replace("initial_", "").replace("_", " ")
        for name in numeric_features
    ]

    fig, ax = plt.subplots(figsize=(10, 8))

    image = ax.imshow(
        corr,
        cmap="coolwarm",
        vmin=-1,
        vmax=1
    )

    ax.set_xticks(
        range(len(labels)),
        labels,
        rotation=45,
        ha="right"
    )

    ax.set_yticks(range(len(labels)), labels)

    for i in range(len(labels)):
        for j in range(len(labels)):
            value = corr.iloc[i, j]

            ax.text(
                j,
                i,
                f"{value:.2f}",
                ha="center",
                va="center",
                fontsize=8,
                color="white" if abs(value) > 0.6 else "black"
            )

    fig.colorbar(image, ax=ax, label="Spearman rho")

    ax.set_title("Training subset: numeric associations")

    save(fig, "05_spearman_correlation.png")

    duration_summary = durations.describe(
        percentiles=[0.25, 0.50, 0.75, 0.90, 0.95]
    )

    duration_summary.to_csv(
        output_dir / "duration_summary.csv"
    )

    summary = {
        "data_source": "synthetic",
        "analysis_scope": "Training candidates completed before train cutoff",
        "all_tasks": n,
        "train_cutoff_utc": train_cutoff.isoformat(),
        "validation_cutoff_utc": validation_cutoff.isoformat(),
        "train_candidates": len(candidates),
        "train_tasks": len(train),
        "excluded_incomplete_at_cutoff": len(candidates) - len(train),
        "on_time": int(counts[0]),
        "late": int(counts[1]),
        "late_rate": float(train.is_late.mean()),
        "planned_median_hours": float(durations.iloc[:, 0].median()),
        "actual_median_hours": float(durations.iloc[:, 1].median()),
        "file_sha256": manifest["file_sha256"],
    }

    (output_dir / "eda_summary.json").write_text(
        json.dumps(summary, indent=2) + "\n",
        encoding="utf-8"
    )

    print("\nDuration statistics:")
    print(duration_summary.round(2).to_string())

    print("\nEDA summary:")

    print(json.dumps({
        k: v for k, v in summary.items()
        if k != "file_sha256"
    }, indent=2))

    print(f"\nOutput: {output_dir.resolve()}")


if __name__ == "__main__":
    root = Path(__file__).resolve().parent.parent

    parser = argparse.ArgumentParser()

    parser.add_argument(
        "--input",
        type=Path,
        default=root / "data" / "synthetic"
    )

    parser.add_argument(
        "--output",
        type=Path,
        default=root / "artifacts" / "eda"
    )

    args = parser.parse_args()
    analyze(args.input, args.output)