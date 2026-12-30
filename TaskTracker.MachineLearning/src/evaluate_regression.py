import json

import joblib
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import numpy as np
import pandas as pd
import sklearn

from prepare_dataset import ROOT, sha256
from prepare_regression_dataset import TARGET, CHECKPOINTS
from train_regression import (
    FEATURE_SETS, SEED, read_split, predict, evaluate, rank
)


def bootstrap(test, winner, static=None, dynamic=None, repeats=1000):
    _, groups = np.unique(test.task_id.to_numpy(), return_inverse=True)
    counts = np.bincount(groups)
    actual = test[TARGET].to_numpy()

    errors = np.bincount(groups, weights=np.abs(actual - winner))

    rng = np.random.default_rng(SEED)
    indices = rng.integers(0, len(counts), size=(repeats, len(counts)))
    denominators = counts[indices].sum(axis=1)
    mae = errors[indices].sum(axis=1) / denominators

    result = {
        "bootstrap_samples": repeats,
        "bootstrap_unit": "task",
        "winner_mae_ci95": np.quantile(mae, [0.025, 0.975]).tolist(),
    }

    if static is not None and dynamic is not None:
        delta = np.abs(actual - static) - np.abs(actual - dynamic)
        task_delta = np.bincount(groups, weights=delta)
        differences = task_delta[indices].sum(axis=1) / denominators
        result["static_minus_dynamic_mae"] = float(delta.mean())
        result["static_minus_dynamic_mae_ci95"] = np.quantile(
            differences, [0.025, 0.975]
        ).tolist()

    return result


def evaluate_test(data_dir, classification_dir, selection_dir, output):
    manifest_path = data_dir / "regression_manifest.json"
    selection_path = selection_dir / "selection_manifest.json"
    split_path = classification_dir / "split_manifest.json"

    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    selection = json.loads(selection_path.read_text(encoding="utf-8"))
    split = json.loads(split_path.read_text(encoding="utf-8"))

    if (
        sha256(manifest_path) != selection["source_regression_manifest_sha256"]
        or sha256(split_path) != manifest["classification_split_manifest_sha256"]
        or manifest["data_source"] != "synthetic"
        or selection["data_source"] != "synthetic"
        or manifest["feature_sets"] != FEATURE_SETS
        or manifest["target"] != TARGET
        or selection["target"] != TARGET
        or selection["prediction_floor_hours"] != 0
        or selection["sklearn_version"] != sklearn.__version__
        or selection["prepared_hashes"] != manifest["prepared_hashes"]
        or selection["test_evaluated"] is not False
    ):
        raise ValueError("Training contract mismatch.")

    selected = selection["selected_models"]
    winner = selection["winner"]
    names = ["ridge", "knn", "decision_tree", "random_forest", "svr"]
    expected = {(name, group) for name in names for group in FEATURE_SETS}
    expected |= {("dummy", "static"), ("planning_baseline", "static")}

    if (
        len(selected) != 12
        or {(r["model"], r["feature_set"]) for r in selected} != expected
        or winner != selected[0]
        or selected != sorted(selected, key=rank)
    ):
        raise ValueError("Invalid frozen model selection.")

    for item in selected:
        name, group = item["model"], item["feature_set"]

        if item["features"] != FEATURE_SETS[group]:
            raise ValueError("Feature contract mismatch.")

        if name == "planning_baseline":
            if item["model_file"] is not None or item["model_sha256"] is not None:
                raise ValueError("Invalid planning baseline.")
        else:
            filename = f"models/{group}__{name}.joblib"
            if (
                item["model_file"] != filename
                or sha256(selection_dir / filename) != item["model_sha256"]
            ):
                raise ValueError(f"Model changed: {filename}")

    assignments_path = classification_dir / "task_splits.csv"
    if sha256(assignments_path) != split["prepared_hashes"]["task_splits.csv"]:
        raise ValueError("Task assignment file changed.")

    assignments = pd.read_csv(assignments_path)
    test = read_split(data_dir, manifest, "test")

    expected_ids = set(assignments.loc[assignments.split == "test", "task_id"])
    if set(test.task_id) != expected_ids:
        raise ValueError("Unexpected test task IDs.")

    output.mkdir(parents=True, exist_ok=True)
    rows, checkpoints, predictions = [], [], []
    predicted = {}

    for item in selected:
        name, group = item["model"], item["feature_set"]

        model = None
        if item["model_file"] is not None:
            model = joblib.load(selection_dir / item["model_file"])
            if list(model.feature_names_in_) != item["features"]:
                raise ValueError("Unexpected model features.")

        values = predict(model, test, item["features"])
        predicted[(name, group)] = values

        rows.append({
            "model": name,
            "feature_set": group,
            "params": json.dumps(item["params"]),
            "validation_mae": item["mae"],
            **evaluate(test, values),
        })

        predictions.append(pd.DataFrame({
            "task_id": test.task_id,
            "prediction_at_utc": test.prediction_at_utc,
            "elapsed_hours": test.elapsed_hours,
            "model": name,
            "feature_set": group,
            "actual_hours": test[TARGET],
            "predicted_hours": values,
            "absolute_error": np.abs(test[TARGET] - values),
        }))

        for hour in CHECKPOINTS:
            mask = test.elapsed_hours.eq(hour).to_numpy()
            if mask.any():
                checkpoints.append({
                    "model": name,
                    "feature_set": group,
                    "elapsed_hours": hour,
                    "snapshot_count": int(mask.sum()),
                    **evaluate(test.loc[mask], values[mask]),
                })

    results = pd.DataFrame(rows)
    checkpoint_results = pd.DataFrame(checkpoints)

    results.to_csv(output / "test_results.csv", index=False)
    checkpoint_results.to_csv(output / "test_checkpoint_results.csv", index=False)
    pd.concat(predictions, ignore_index=True).to_csv(
        output / "test_predictions.csv", index=False
    )

    name, group = winner["model"], winner["feature_set"]
    chosen = predicted[(name, group)]
    actual = test[TARGET].to_numpy()
    metrics = evaluate(test, chosen)

    confidence = bootstrap(
        test, chosen, predicted.get((name, "static")),
        predicted.get((name, "dynamic"))
    )

    baseline = evaluate(test, predicted[("planning_baseline", "static")])
    dummy = evaluate(test, predicted[("dummy", "static")])

    summary = {
        "data_source": "synthetic",
        "test_tasks": int(test.task_id.nunique()),
        "test_snapshots": len(test),
        "selection_manifest_sha256": sha256(selection_path),
        "test_sha256": sha256(data_dir / "test.csv"),
        "selected_model": name,
        "selected_feature_set": group,
        "selected_params": winner["params"],
        "validation_mae": winner["mae"],
        "winner_test_metrics": metrics,
        "planning_baseline_test_mae": baseline["mae"],
        "dummy_test_mae": dummy["mae"],
        "mae_reduction_vs_planning_pct": (
            100 * (1 - metrics["mae"] / baseline["mae"])
            if baseline["mae"] > 0 else None
        ),
        **confidence,
    }

    (output / "test_summary.json").write_text(
        json.dumps(summary, indent=2) + "\n", encoding="utf-8"
    )

    plt.style.use("seaborn-v0_8-whitegrid")

    def save(fig, filename):
        fig.tight_layout()
        fig.savefig(output / filename, dpi=300, bbox_inches="tight")
        plt.close(fig)

    fig, ax = plt.subplots(figsize=(7, 6))
    limit = max(float(actual.max()), float(chosen.max()), 1.0)
    ax.scatter(actual, chosen, alpha=0.25, s=12, color="#258575")
    ax.plot([0, limit], [0, limit], "--", color="gray")
    ax.set(xlabel="Actual remaining hours", ylabel="Predicted remaining hours",
           title=f"Test predictions: {name} / {group}")
    ax.set_xscale("symlog", linthresh=24)
    ax.set_yscale("symlog", linthresh=24)
    ax.set_xlim(0, limit * 1.05)
    ax.set_ylim(0, limit * 1.05)
    save(fig, "01_actual_vs_predicted.png")

    fig, ax = plt.subplots(figsize=(8, 5))
    ax.scatter(chosen, actual - chosen, alpha=0.25, s=12, color="#457b9d")
    ax.axhline(0, linestyle="--", color="gray")
    ax.set(xlabel="Predicted remaining hours", ylabel="Actual - predicted (hours)",
           title="Test residuals: validation-selected model")
    save(fig, "02_residuals.png")

    fig, ax = plt.subplots(figsize=(9, 5))
    pairs = list(dict.fromkeys([
        (name, group), (name, "static"), (name, "dynamic"),
        ("planning_baseline", "static")
    ]))
    for model_name, feature_set in pairs:
        part = checkpoint_results[
            (checkpoint_results.model == model_name)
            & (checkpoint_results.feature_set == feature_set)
        ].sort_values("elapsed_hours")
        if not part.empty:
            ax.plot(part.elapsed_hours, part.mae, "o-",
                    label=f"{model_name} / {feature_set}")

    ax.set_xticks(CHECKPOINTS)
    ax.set(xlabel="Elapsed hours (open tasks only)", ylabel="MAE (hours)",
           title="Test error by prediction checkpoint")
    ax.legend()
    save(fig, "03_mae_by_checkpoint.png")

    comparison = results[results.model.isin(names)].pivot(
        index="model", columns="feature_set", values="mae"
    ).reindex(columns=["static", "dynamic"])
    fig, ax = plt.subplots(figsize=(9, 5))
    comparison.plot.bar(ax=ax, color=["#91a6bb", "#258575"], rot=20)
    ax.set(ylabel="MAE (hours)", title="Test MAE by feature group")
    save(fig, "04_feature_comparison.png")

    fig, ax = plt.subplots(figsize=(9, 6))
    labels = results.model + " / " + results.feature_set
    colors = ["#258575" if i == 0 else "#91a6bb" for i in range(len(results))]
    ax.barh(labels, results.mae, color=colors)
    ax.invert_yaxis()
    ax.set(xlabel="MAE (hours)", title="Test MAE: validation selection order")
    save(fig, "05_model_comparison.png")

    columns = ["model", "feature_set", "validation_mae", "mae", "rmse", "r2", "task_mae"]
    print("\nTest results (validation selection order):")
    print(results[columns].round(4).to_string(index=False))
    print("\nSelected model test results by checkpoint:")
    print(checkpoint_results.loc[
        (checkpoint_results.model == name)
        & (checkpoint_results.feature_set == group),
        ["elapsed_hours", "snapshot_count", "mae", "rmse", "r2"]
    ].round(4).to_string(index=False))
    print("\nPreselected model test summary:")
    print(json.dumps(summary, indent=2))
    print(f"\nOutput: {output.resolve()}")


if __name__ == "__main__":
    evaluate_test(
        ROOT / "data" / "processed" / "regression",
        ROOT / "data" / "processed" / "classification",
        ROOT / "artifacts" / "regression" / "validation",
        ROOT / "artifacts" / "regression" / "test"
    )