import hashlib
import json
import platform
from pathlib import Path
from time import perf_counter

import joblib
import numpy as np
import pandas as pd
import sklearn

from sklearn.calibration import CalibratedClassifierCV
from sklearn.compose import ColumnTransformer
from sklearn.dummy import DummyClassifier
from sklearn.ensemble import RandomForestClassifier
from sklearn.linear_model import LogisticRegression
from sklearn.metrics import (
    accuracy_score, average_precision_score, brier_score_loss,
    f1_score, precision_score, recall_score, roc_auc_score,
)
from sklearn.model_selection import ParameterGrid, StratifiedKFold
from sklearn.neighbors import KNeighborsClassifier
from sklearn.pipeline import Pipeline
from sklearn.preprocessing import OneHotEncoder, StandardScaler
from sklearn.svm import SVC
from sklearn.tree import DecisionTreeClassifier

from prepare_dataset import (
    NUMERIC_FEATURES,
    CATEGORICAL_FEATURES,
    FEATURES,
    TARGET
)


ROOT = Path(__file__).resolve().parent.parent
SEED = 42


def sha256(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def build_pipeline(name, params, features):
    numeric = [
        c for c in NUMERIC_FEATURES if c in features
    ]

    categorical = [
        c for c in CATEGORICAL_FEATURES if c in features
    ]

    preprocess = ColumnTransformer([
        ("numeric", StandardScaler(), numeric),
        (
            "categorical",
            OneHotEncoder(handle_unknown="ignore"),
            categorical
        ),
    ], remainder="drop")

    models = {
        "dummy": DummyClassifier(strategy="prior"),

        "logistic_regression": LogisticRegression(
            max_iter=2000,
            random_state=SEED
        ),

        "knn": KNeighborsClassifier(
            weights="distance"
        ),

        "decision_tree": DecisionTreeClassifier(
            min_samples_leaf=10,
            random_state=SEED
        ),

        "random_forest": RandomForestClassifier(
            n_estimators=150,
            min_samples_leaf=5,
            random_state=SEED,
            n_jobs=2
        ),

        "svm": SVC(
            kernel="rbf",
            gamma="scale",
            random_state=SEED
        ),
    }

    model = models[name].set_params(**params)

    pipeline = Pipeline([
        ("preprocess", preprocess),
        ("model", model),
    ])

    if name == "svm":
        cv = StratifiedKFold(
            n_splits=3,
            shuffle=True,
            random_state=SEED
        )

        return CalibratedClassifierCV(
            pipeline,
            method="sigmoid",
            cv=cv
        )

    return pipeline


def evaluate(model, X, y):
    probability = model.predict_proba(X)[:, 1]
    prediction = (probability >= 0.5).astype(int)

    return {
        "accuracy": float(
            accuracy_score(y, prediction)
        ),
        "precision": float(
            precision_score(y, prediction, zero_division=0)
        ),
        "recall": float(
            recall_score(y, prediction, zero_division=0)
        ),
        "f1": float(
            f1_score(y, prediction, zero_division=0)
        ),
        "roc_auc": float(
            roc_auc_score(y, probability)
        ),
        "average_precision": float(
            average_precision_score(y, probability)
        ),
        "brier": float(
            brier_score_loss(y, probability)
        ),
    }


def rank(row):
    return (
        row["roc_auc"],
        row["f1"],
        -row["brier"]
    )


def train_models(data_dir, output_dir):
    manifest = json.loads(
        (data_dir / "split_manifest.json").read_text(
            encoding="utf-8"
        )
    )

    feature_sets = {
        "planning_only": [
            "initial_planned_duration_hours"
        ],
        "full": FEATURES,
    }

    if (
        manifest["data_source"] != "synthetic"
        or manifest["target"] != TARGET
        or manifest["feature_sets"] != feature_sets
    ):
        raise ValueError("Dataset contract mismatch.")

    frames = {}

    for name in ["train", "validation"]:
        filename = f"{name}.csv"
        path = data_dir / filename

        if sha256(path) != manifest["prepared_hashes"][filename]:
            raise ValueError(f"File changed: {filename}")

        frame = pd.read_csv(path)

        if list(frame.columns) != ["task_id"] + FEATURES + [TARGET]:
            raise ValueError(f"Unexpected columns: {filename}")

        if (
            frame.task_id.duplicated().any()
            or frame[FEATURES].isna().any().any()
            or set(frame[TARGET]) != {0, 1}
            or len(frame) != manifest["counts"][name]
        ):
            raise ValueError(f"Invalid data: {filename}")

        frames[name] = frame

    train = frames["train"]
    validation = frames["validation"]

    if set(train.task_id) & set(validation.task_id):
        raise ValueError("Task overlap.")

    grids = {
        "dummy": {},
        "logistic_regression": {
            "C": [0.1, 1.0, 10.0]
        },
        "knn": {
            "n_neighbors": [5, 15, 31]
        },
        "decision_tree": {
            "max_depth": [3, 6, 10]
        },
        "random_forest": {
            "max_depth": [5, 10, None]
        },
        "svm": {
            "C": [0.1, 1.0, 10.0]
        },
    }

    output_dir.mkdir(parents=True, exist_ok=True)

    model_dir = output_dir / "models"
    model_dir.mkdir(exist_ok=True)

    trials = []
    selected = []

    for feature_set, features in feature_sets.items():
        X_train = train[features]
        y_train = train[TARGET]

        X_val = validation[features]
        y_val = validation[TARGET]

        for name, grid in grids.items():
            if name == "dummy" and feature_set == "planning_only":
                continue

            best_row = None
            best_model = None

            for params in ParameterGrid(grid):
                start = perf_counter()

                model = build_pipeline(
                    name,
                    params,
                    features
                )

                model.fit(X_train, y_train)

                fit_seconds = perf_counter() - start

                metrics = evaluate(
                    model,
                    X_val,
                    y_val
                )

                row = {
                    "model": name,
                    "feature_set": feature_set,
                    "params": params,
                    "fit_seconds": fit_seconds,
                    **metrics,
                }

                trials.append(row)

                print(
                    f"{feature_set:13} "
                    f"{name:20} "
                    f"{str(params):25} "
                    f"AUC={row['roc_auc']:.4f} "
                    f"F1={row['f1']:.4f}",
                    flush=True
                )

                if best_row is None or rank(row) > rank(best_row):
                    best_row = row
                    best_model = model

            filename = f"{feature_set}__{name}.joblib"
            path = model_dir / filename

            joblib.dump(
                best_model,
                path,
                compress=3
            )

            selected.append({
                **best_row,
                "features": features,
                "model_file": f"models/{filename}",
                "model_sha256": sha256(path),
            })

    selected.sort(key=rank, reverse=True)

    winner = selected[0]

    pd.DataFrame(trials).to_csv(
        output_dir / "validation_trials.csv",
        index=False
    )

    pd.DataFrame(selected).to_csv(
        output_dir / "validation_results.csv",
        index=False
    )

    selection = {
        "data_source": "synthetic",
        "seed": SEED,
        "selection_rule": "Max validation ROC-AUC, then F1, then min Brier",
        "threshold": 0.5,
        "train_count": len(train),
        "validation_count": len(validation),
        "trial_count": len(trials),
        "source_split_manifest_sha256": sha256(
            data_dir / "split_manifest.json"
        ),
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

    (output_dir / "selection_manifest.json").write_text(
        json.dumps(selection, indent=2) + "\n",
        encoding="utf-8"
    )

    columns = [
        "model",
        "feature_set",
        "accuracy",
        "precision",
        "recall",
        "f1",
        "roc_auc",
        "average_precision",
        "brier",
    ]

    print("\nValidation results:")

    print(
        pd.DataFrame(selected)[columns]
        .round(4)
        .to_string(index=False)
    )

    print(f"\nTotal trials: {len(trials)}")

    print(
        f"Selected model: "
        f"{winner['model']} / {winner['feature_set']}"
    )

    print(f"Selected parameters: {winner['params']}")
    print(f"Validation ROC-AUC: {winner['roc_auc']:.4f}")
    print("Test dataset was not evaluated.")
    print(f"Output: {output_dir.resolve()}")


if __name__ == "__main__":
    train_models(
        ROOT / "data" / "processed" / "classification",
        ROOT / "artifacts" / "classification" / "validation"
    )