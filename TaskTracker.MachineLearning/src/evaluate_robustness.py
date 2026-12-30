import json
from contextlib import redirect_stdout
from io import StringIO

import joblib
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import numpy as np
import pandas as pd
import sklearn

from generate_synthetic_data import generate
from validate_dataset import validate
from prepare_dataset import ROOT, FEATURES, sha256
from prepare_regression_dataset import (
    CHECKPOINTS, STATIC, DYNAMIC, TARGET, snapshot
)
from evaluate_classification import metrics as classification_metrics
from train_regression import predict, evaluate


SCENARIOS = ["mixed", "normal", "busy", "variable"]
RUNS = 3
TASKS_PER_RUN = 1000


def load_pair(validation_dir, test_dir, groups):
    path = validation_dir / "selection_manifest.json"
    selection = json.loads(path.read_text(encoding="utf-8"))
    summary = json.loads((test_dir / "test_summary.json").read_text(encoding="utf-8"))
    winner = selection["winner"]

    if (
        selection["data_source"] != "synthetic"
        or summary["selection_manifest_sha256"] != sha256(path)
        or summary["selected_model"] != winner["model"]
        or summary["selected_feature_set"] != winner["feature_set"]
        or summary["selected_params"] != winner["params"]
        or selection["sklearn_version"] != sklearn.__version__
    ):
        raise ValueError("Original model selection mismatch.")

    models = {}
    items = {}

    for group, features in groups.items():
        matches = [
            item for item in selection["selected_models"]
            if item["model"] == winner["model"] and item["feature_set"] == group
        ]
        if len(matches) != 1:
            raise ValueError(f"Missing model for {group}")

        item = matches[0]
        model_path = validation_dir / item["model_file"]

        if item["features"] != features or sha256(model_path) != item["model_sha256"]:
            raise ValueError(f"Model contract mismatch: {group}")

        model = joblib.load(model_path)

        if list(model.feature_names_in_) != features:
            raise ValueError("Unexpected model features.")

        models[group] = model
        items[group] = item

    return models, {
        "selection_manifest_sha256": sha256(path),
        "original_test_summary_sha256": sha256(test_dir / "test_summary.json"),
        "winner": winner,
        "models": items,
    }


def make_snapshots(tasks, data_dir):
    outcomes = pd.read_csv(data_dir / "task_outcomes.csv")
    events = pd.read_csv(data_dir / "task_workflow_events.csv")
    data = tasks.merge(
        outcomes[["task_id", "completed_at_utc"]],
        on="task_id", validate="one_to_one"
    )

    data["created_at_utc"] = pd.to_datetime(data.created_at_utc, utc=True)
    data["completed_at_utc"] = pd.to_datetime(data.completed_at_utc, utc=True)
    events["event_at_utc"] = pd.to_datetime(events.event_at_utc, utc=True)

    histories = {
        task_id: list(group.itertuples(index=False))
        for task_id, group in events.sort_values(
            ["task_id", "event_index"]
        ).groupby("task_id")
    }

    rows = []

    for task in data.itertuples(index=False):
        for hour in CHECKPOINTS:
            at = task.created_at_utc + pd.Timedelta(hours=hour)
            if at >= task.completed_at_utc:
                break

            row = {"task_id": task.task_id}
            row.update({feature: getattr(task, feature) for feature in FEATURES})
            row["elapsed_hours"] = hour
            row.update(snapshot(histories[task.task_id], at))
            row[TARGET] = (task.completed_at_utc - at).total_seconds() / 3600
            rows.append(row)

    frame = pd.DataFrame(rows)

    if (
        frame.task_id.nunique() != len(tasks)
        or frame.duplicated(["task_id", "elapsed_hours"]).any()
        or frame[DYNAMIC + [TARGET]].isna().any().any()
        or not frame[TARGET].gt(0).all()
    ):
        raise ValueError("Invalid scenario snapshots.")

    return frame


def run_robustness(classification_dir, regression_dir, source_dir,
                   case_root, output, n=TASKS_PER_RUN, runs=RUNS):
    a_features = {
        "planning_only": ["initial_planned_duration_hours"],
        "full": FEATURES,
    }
    b_features = {"static": STATIC, "dynamic": DYNAMIC}

    a, a_info = load_pair(
        classification_dir / "validation", classification_dir / "test", a_features
    )
    b, b_info = load_pair(
        regression_dir / "validation", regression_dir / "test", b_features
    )

    source_manifest = json.loads(
        (source_dir / "manifest.json").read_text(encoding="utf-8")
    )
    from pathlib import Path
    generator_hash = sha256(Path(generate.__code__.co_filename))

    if (
        source_manifest["data_source"] != "synthetic"
        or generator_hash != source_manifest["generator_sha256"]
    ):
        raise ValueError("Generator changed since main experiment.")

    for models in a.values():
        if list(models.classes_) != [0, 1]:
            raise ValueError("Unexpected classification classes.")

    output.mkdir(parents=True, exist_ok=True)
    rows, manifests = [], []

    for i, scenario in enumerate(SCENARIOS):
        for repeat in range(runs):
            seed = 1001 + i * runs + repeat
            case_dir = case_root / f"{scenario}_{seed}"

            with redirect_stdout(StringIO()):
                generate(n, seed, scenario, case_dir)
                validate(case_dir)

            tasks = pd.read_csv(case_dir / "task_creation.csv")
            frame = make_snapshots(tasks, case_dir)

            row = {
                "scenario": scenario,
                "seed": seed,
                "tasks": len(tasks),
                "snapshots": len(frame),
                "late_rate": float(tasks.is_late.mean()),
            }

            for group, model in a.items():
                p = model.predict_proba(tasks[a_features[group]])[:, 1]
                row.update({
                    f"a_{group}_{key}": value
                    for key, value in classification_metrics(tasks.is_late.to_numpy(), p).items()
                })

            for group, model in b.items():
                values = predict(model, frame, b_features[group])
                row.update({
                    f"b_{group}_{key}": value
                    for key, value in evaluate(frame, values).items()
                })

            planned = predict(None, frame, STATIC)
            row["b_planning_mae"] = evaluate(frame, planned)["mae"]
            row["a_auc_gain"] = row["a_full_roc_auc"] - row["a_planning_only_roc_auc"]
            row["b_mae_gain"] = row["b_static_mae"] - row["b_dynamic_mae"]

            rows.append(row)
            manifests.append({
                "scenario": scenario,
                "seed": seed,
                "manifest_sha256": sha256(case_dir / "manifest.json"),
                "validation_report_sha256": sha256(case_dir / "validation_report.json"),
            })

            print(
                f"{scenario:8} seed={seed} tasks={len(tasks)} snapshots={len(frame)} "
                f"AUC={row['a_full_roc_auc']:.4f} "
                f"MAE={row['b_dynamic_mae']:.2f}", flush=True
            )

    results = pd.DataFrame(rows)
    results.to_csv(output / "scenario_runs.csv", index=False)

    columns = [
        "late_rate", "a_full_roc_auc", "a_planning_only_roc_auc", "a_auc_gain",
        "a_full_accuracy", "a_full_recall", "a_full_brier",
        "b_dynamic_mae", "b_static_mae", "b_mae_gain", "b_planning_mae",
        "b_dynamic_rmse", "b_dynamic_r2", "b_dynamic_task_mae"
    ]

    summary = results.groupby("scenario")[columns].agg(["mean", "std"])
    summary = summary.reindex(SCENARIOS)
    summary.columns = [f"{metric}_{stat}" for metric, stat in summary.columns]
    summary.to_csv(output / "scenario_summary.csv")

    manifest = {
        "data_source": "synthetic",
        "protocol": "Frozen-model evaluation on new simulated tasks",
        "models_refitted": False,
        "tasks_per_run": n,
        "runs_per_scenario": runs,
        "scenarios": SCENARIOS,
        "generator_sha256": generator_hash,
        "classification": a_info,
        "regression": b_info,
        "cases": manifests,
    }

    (output / "robustness_manifest.json").write_text(
        json.dumps(manifest, indent=2) + "\n", encoding="utf-8"
    )

    plt.style.use("seaborn-v0_8-whitegrid")

    def plot(groups, ylabel, filename):
        x = np.arange(len(SCENARIOS))
        fig, ax = plt.subplots(figsize=(9, 5))
        width = 0.8 / len(groups)

        for j, (metric, label, color) in enumerate(groups):
            ax.bar(
                x + (j - (len(groups) - 1) / 2) * width,
                summary[f"{metric}_mean"], width,
                yerr=summary[f"{metric}_std"].fillna(0),
                capsize=4, label=label, color=color
            )

        ax.set_xticks(x, SCENARIOS)
        ax.set_ylabel(ylabel)
        ax.set_title("Scenario robustness: mean and standard deviation")
        ax.legend()
        fig.tight_layout()
        fig.savefig(output / filename, dpi=300, bbox_inches="tight")
        plt.close(fig)

    plot([
        ("a_planning_only_roc_auc", "Planning only", "#91a6bb"),
        ("a_full_roc_auc", "Full", "#258575"),
    ], "ROC-AUC", "01_classification_scenarios.png")

    plot([
        ("b_planning_mae", "Planning baseline", "#b4b4b4"),
        ("b_static_mae", "Static", "#91a6bb"),
        ("b_dynamic_mae", "Dynamic", "#258575"),
    ], "MAE (hours)", "02_regression_scenarios.png")

    print("\nScenario means and standard deviations:")
    display = [
        "a_full_roc_auc_mean", "a_full_roc_auc_std", "a_auc_gain_mean",
        "b_dynamic_mae_mean", "b_dynamic_mae_std", "b_mae_gain_mean",
        "b_planning_mae_mean"
    ]
    print(summary[display].round(4).to_string())
    print(f"\nTotal independent generated runs: {len(results)}")
    print("Models refitted: False")
    print(f"Output: {output.resolve()}")


if __name__ == "__main__":
    run_robustness(
        ROOT / "artifacts" / "classification",
        ROOT / "artifacts" / "regression",
        ROOT / "data" / "synthetic",
        ROOT / "data" / "synthetic" / "robustness",
        ROOT / "artifacts" / "robustness"
    )