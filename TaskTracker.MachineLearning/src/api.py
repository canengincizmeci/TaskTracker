from contextlib import asynccontextmanager
from pathlib import Path
from typing import Literal, Self

from fastapi import FastAPI, Request
from pydantic import BaseModel, ConfigDict, Field, model_validator

from predict_task import EXAMPLE, ROOT, load_models, predict_with_models, validate_input


class TaskSnapshot(BaseModel):
    model_config = ConfigDict(
        strict=True,
        extra="forbid",
        allow_inf_nan=False,
        json_schema_extra={"examples": [EXAMPLE]},
    )

    initial_planned_duration_hours: float = Field(gt=0)
    initial_priority_level: int = Field(ge=0, le=3)
    created_hour_local: int = Field(ge=0, le=23)
    is_workspace_task: int = Field(ge=0, le=1)
    initial_title_length: int = Field(ge=1, le=2147483647)
    initial_description_length: int = Field(ge=0, le=2147483647)
    created_day_of_week: int = Field(ge=0, le=6)
    initial_assignment_state: Literal["Unassigned", "SelfAssigned", "Delegated"]
    initial_visibility: Literal["Private", "Shared", "Public"]
    elapsed_hours: Literal[0, 24, 48, 72, 168, 336]
    current_state: Literal["Pending", "InProgress", "InReview"]
    state_age_hours: float = Field(ge=0)
    in_progress_hours: float = Field(ge=0)
    in_review_hours: float = Field(ge=0)
    rework_count: int = Field(ge=0, le=2147483647)
    review_count: int = Field(ge=0, le=2147483647)

    @model_validator(mode="after")
    def validate_snapshot(self) -> Self:
        validate_input(self.model_dump())
        return self


class DelayRisk(BaseModel):
    model: Literal["random_forest"]
    score: float = Field(ge=0, le=1)
    threshold: Literal[0.5]
    predicted_late: bool
    model_sha256: str


class RemainingTime(BaseModel):
    model: Literal["svr"]
    elapsed_hours: int
    estimated_remaining_hours: float = Field(ge=0)
    model_sha256: str


class PredictionResponse(BaseModel):
    model_training_data: Literal["synthetic"]
    experimental: Literal[True]
    real_world_validated: Literal[False]
    delay_risk_at_creation: DelayRisk
    remaining_time: RemainingTime
    input_source: Literal["provided_snapshot"]


def create_app(artifacts: Path = ROOT / "artifacts") -> FastAPI:
    @asynccontextmanager
    async def lifespan(app: FastAPI):
        app.state.models = load_models(artifacts)
        yield

    app = FastAPI(
        title="TaskTracker Machine Learning",
        version="0.1.0",
        lifespan=lifespan,
    )

    @app.get("/health")
    def health(request: Request):
        return {
            "status": "ready",
            "model_training_data": "synthetic",
            "experimental": True,
            "real_world_validated": False,
            "models": {
                "classification": {
                    "name": "random_forest",
                    "sha256": request.app.state.models[1],
                },
                "regression": {
                    "name": "svr",
                    "sha256": request.app.state.models[3],
                },
            },
        }

    @app.post("/predict", response_model=PredictionResponse)
    def predict(snapshot: TaskSnapshot, request: Request):
        result = predict_with_models(
            snapshot.model_dump(), request.app.state.models
        )
        result["input_source"] = "provided_snapshot"
        return result

    return app


app = create_app()
