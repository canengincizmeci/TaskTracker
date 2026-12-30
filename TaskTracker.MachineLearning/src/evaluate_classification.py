import hashlib
import json
from pathlib import Path

import joblib
import matplotlib

matplotlib.use("Agg")

import matplotlib.pyplot as plt
import numpy as np
import pandas as pd
import sklearn

from sklearn.calibration import calibration_curve
from sklearn.metrics import (
    accuracy_score,
    average_precision_score,
    brier_score_loss,
    confusion_matrix,
    ConfusionMatrixDisplay,
    f1_score,
    precision_recall_curve,
    precision_score,
    recall_score,
    roc_auc_score,
    roc_curve,
)

from prepare_dataset import FEATURES, TARGET


ROOT = Path(__file__).resolve().parent.parent
SEED = 42


def sha256(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def metrics(y, p):
    pred = (p >= 0.5).astype(int)

    return {
        "accuracy": float(accuracy_score(y, pred)),
        "precision": float(
            precision_score(y, pred, zero_division=0)
        ),
        "recall": float(
            recall_score(y, pred, zero_division=0)
        ),
        "f1": float(
            f1_score(y, pred, zero_division=0)
        ),
        "roc_auc": float(roc_auc_score(y, p)),
        "average_precision": float(
            average_precision_score(y, p)
        ),
        "brier": float(brier_score_loss(y, p)),
    }


def bootstrap_auc(y, p, comparison, repeats=1000):
    rng = np.random.default_rng(SEED)

    aucs = []
    differences = []

    for _ in range(repeats):
        idx = rng.integers(0, len(y), len(y))

        if np.unique(y[idx]).size < 2:
            continue

        auc = roc_auc_score(y[idx], p[idx])
        aucs.append(auc)

        if comparison is not None:
            differences.append(
                auc - roc_auc_score(y[idx], comparison[idx])
            )

    result = {
        "bootstrap_samples": len(aucs),
        "winner_roc_auc_ci95": np.quantile(
            aucs, [0.025, 0.975]
        ).tolist(),
    }

    if differences:
        result["winner_minus_planning_auc_ci95"] = np.quantile(
            differences, [0.025, 0.975]
        ).tolist()

    return result


def evaluate_test(data_dir, selection_dir, output_dir):
    split_path = data_dir / "split_manifest.json"

    selection_path = (
        selection_dir / "selection_manifest.json"
    )

    split = json.loads(
        split_path.read_text(encoding="utf-8")
    )

    selection = json.loads(
        selection_path.read_text(encoding="utf-8")
    )

    if sha256(split_path) != selection["source_split_manifest_sha256"]:
        raise ValueError("Split manifest mismatch.")

    if (
        selection["data_source"] != "synthetic"
        or selection["threshold"] != 0.5
        or selection["sklearn_version"] != sklearn.__version__
        or selection["prepared_hashes"] != split["prepared_hashes"]
    ):
        raise ValueError("Training contract mismatch.")

    for filename in ["test.csv", "task_splits.csv"]:
        if sha256(data_dir / filename) != split["prepared_hashes"][filename]:
            raise ValueError(f"File changed: {filename}")

    selected = selection["selected_models"]
    winner = selection["winner"]

    if len(selected) != 11 or winner != selected[0]:
        raise ValueError("Invalid model selection.")

    for item in selected:
        if item["features"] != split["feature_sets"][item["feature_set"]]:
            raise ValueError("Feature contract mismatch.")

        if sha256(selection_dir / item["model_file"]) != item["model_sha256"]:
            raise ValueError(
                f"Model changed: {item['model_file']}"
            )

    test = pd.read_csv(data_dir / "test.csv")

    assignments = pd.read_csv(
        data_dir / "task_splits.csv"
    )

    if (
        list(test.columns) != ["task_id"] + FEATURES + [TARGET]
        or test.task_id.duplicated().any()
        or len(test) != split["counts"]["test"]
        or set(test[TARGET]) != {0, 1}
        or set(test.task_id) != set(
            assignments.loc[
                assignments.split == "test",
                "task_id"
            ]
        )
    ):
        raise ValueError("Invalid test dataset.")

    output_dir.mkdir(parents=True, exist_ok=True)

    y = test[TARGET].to_numpy()

    rows = []
    predictions = []
    probabilities = {}

    for item in selected:
        name = item["model"]
        feature_set = item["feature_set"]

        model = joblib.load(
            selection_dir / item["model_file"]
        )

        if list(model.classes_) != [0, 1]:
            raise ValueError("Unexpected class order.")

        p = model.predict_proba(
            test[item["features"]]
        )[:, 1]

        pred = (p >= 0.5).astype(int)

        probabilities[(name, feature_set)] = p

        rows.append({
            "model": name,
            "feature_set": feature_set,
            "params": json.dumps(item["params"]),
            "validation_roc_auc": item["roc_auc"],
            **metrics(y, p),
        })

        predictions.append(pd.DataFrame({
            "task_id": test.task_id,
            "model": name,
            "feature_set": feature_set,
            "actual": y,
            "prediction": pred,
            "probability_late": p,
        }))

    results = pd.DataFrame(rows)

    results.to_csv(
        output_dir / "test_results.csv",
        index=False
    )

    pd.concat(
        predictions,
        ignore_index=True
    ).to_csv(
        output_dir / "test_predictions.csv",
        index=False
    )

    key = (
        winner["model"],
        winner["feature_set"]
    )

    winner_p = probabilities[key]
    winner_pred = (winner_p >= 0.5).astype(int)

    cm = confusion_matrix(
        y,
        winner_pred,
        labels=[0, 1]
    )

    comparison = None

    if winner["feature_set"] == "full":
        comparison = probabilities.get(
            (winner["model"], "planning_only")
        )

    confidence = bootstrap_auc(
        y,
        winner_p,
        comparison
    )

    plt.style.use("seaborn-v0_8-whitegrid")

    def save(fig, filename):
        fig.tight_layout()

        fig.savefig(
            output_dir / filename,
            dpi=300,
            bbox_inches="tight"
        )

        plt.close(fig)

    fig, ax = plt.subplots(figsize=(6, 5))

    ConfusionMatrixDisplay(
        confusion_matrix=cm,
        display_labels=["On time", "Late"]
    ).plot(
        ax=ax,
        cmap="Blues",
        colorbar=False
    )

    ax.set_title(
        f"Test confusion matrix: {winner['model']}"
    )

    save(fig, "01_confusion_matrix.png")

    fig, ax = plt.subplots(figsize=(8, 6))

    for item in rows:
        if item["feature_set"] == "full":
            name = item["model"]

            fpr, tpr, _ = roc_curve(
                y,
                probabilities[(name, "full")]
            )

            ax.plot(
                fpr,
                tpr,
                label=f"{name} ({item['roc_auc']:.3f})"
            )

    ax.plot(
        [0, 1],
        [0, 1],
        "--",
        color="gray"
    )

    ax.set(
        xlabel="False positive rate",
        ylabel="True positive rate",
        title="Test ROC curves: full features"
    )

    ax.legend(loc="lower right")

    save(fig, "02_roc_curves.png")

    fig, ax = plt.subplots(figsize=(8, 6))

    for item in rows:
        if item["feature_set"] == "full":
            name = item["model"]

            precision, recall, _ = precision_recall_curve(
                y,
                probabilities[(name, "full")]
            )

            ax.plot(
                recall,
                precision,
                label=f"{name} ({item['average_precision']:.3f})"
            )

    ax.axhline(
        y.mean(),
        linestyle="--",
        color="gray",
        label="Class prevalence"
    )

    ax.set(
        xlabel="Recall",
        ylabel="Precision",
        title="Test precision-recall curves: full features"
    )

    ax.legend(loc="lower left")

    save(fig, "03_precision_recall_curves.png")

    fig, ax = plt.subplots(figsize=(6, 5))

    fraction_positive, mean_predicted = calibration_curve(
        y,
        winner_p,
        n_bins=10,
        strategy="quantile"
    )

    ax.plot(
        mean_predicted,
        fraction_positive,
        "o-",
        label=winner["model"]
    )

    ax.plot(
        [0, 1],
        [0, 1],
        "--",
        color="gray",
        label="Perfect calibration"
    )

    ax.set(
        xlabel="Mean predicted probability",
        ylabel="Observed late fraction",
        title="Test calibration: validation-selected model"
    )

    ax.legend()

    save(fig, "04_calibration_curve.png")

    comparison_table = results[
        results.model != "dummy"
    ].pivot(
        index="model",
        columns="feature_set",
        values="roc_auc"
    ).reindex(
        columns=["planning_only", "full"]
    )

    fig, ax = plt.subplots(figsize=(9, 5))

    comparison_table.plot.bar(
        ax=ax,
        color=["#457b9d", "#2a9d8f"],
        rot=20
    )

    ax.axhline(
        0.5,
        linestyle="--",
        color="gray"
    )

    ax.set_ylim(0, 1)
    ax.set_ylabel("ROC-AUC")
    ax.set_title("Test ROC-AUC by feature set")

    save(fig, "05_feature_comparison.png")

    summary = {
        "data_source": "synthetic",
        "test_count": len(test),
        "test_late_count": int(y.sum()),
        "selection_manifest_sha256": sha256(selection_path),
        "test_sha256": sha256(data_dir / "test.csv"),
        "selected_model": winner["model"],
        "selected_feature_set": winner["feature_set"],
        "selected_params": winner["params"],
        "threshold": 0.5,
        "winner_test_metrics": metrics(y, winner_p),
        "confusion_matrix": cm.tolist(),
        **confidence,
    }

    if comparison is not None:
        summary["winner_minus_planning_auc"] = float(
            roc_auc_score(y, winner_p)
            - roc_auc_score(y, comparison)
        )

    (output_dir / "test_summary.json").write_text(
        json.dumps(summary, indent=2) + "\n",
        encoding="utf-8"
    )

    print("\nTest results (validation selection order):")

    print(
        results.drop(columns="params")
        .round(4)
        .to_string(index=False)
    )

    print("\nPreselected model test summary:")
    print(json.dumps(summary, indent=2))

    print(f"\nOutput: {output_dir.resolve()}")


if __name__ == "__main__":
    evaluate_test(
        ROOT / "data" / "processed" / "classification",
        ROOT / "artifacts" / "classification" / "validation",
        ROOT / "artifacts" / "classification" / "test"
    )