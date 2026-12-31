using System.Text.Json.Serialization;

namespace TaskTracker.Entities.DTOs;

public sealed class TaskMlSnapshotRequestDto
{
    [JsonPropertyName("initial_planned_duration_hours")]
    public double InitialPlannedDurationHours { get; init; }

    [JsonPropertyName("initial_priority_level")]
    public int InitialPriorityLevel { get; init; }

    [JsonPropertyName("created_hour_local")]
    public int CreatedHourLocal { get; init; }

    [JsonPropertyName("is_workspace_task")]
    public int IsWorkspaceTask { get; init; }

    [JsonPropertyName("initial_title_length")]
    public int InitialTitleLength { get; init; }

    [JsonPropertyName("initial_description_length")]
    public int InitialDescriptionLength { get; init; }

    [JsonPropertyName("created_day_of_week")]
    public int CreatedDayOfWeek { get; init; }

    [JsonPropertyName("initial_assignment_state")]
    public string InitialAssignmentState { get; init; } = string.Empty;

    [JsonPropertyName("initial_visibility")]
    public string InitialVisibility { get; init; } = string.Empty;

    [JsonPropertyName("elapsed_hours")]
    public int ElapsedHours { get; init; }

    [JsonPropertyName("current_state")]
    public string CurrentState { get; init; } = string.Empty;

    [JsonPropertyName("state_age_hours")]
    public double StateAgeHours { get; init; }

    [JsonPropertyName("in_progress_hours")]
    public double InProgressHours { get; init; }

    [JsonPropertyName("in_review_hours")]
    public double InReviewHours { get; init; }

    [JsonPropertyName("rework_count")]
    public int ReworkCount { get; init; }

    [JsonPropertyName("review_count")]
    public int ReviewCount { get; init; }
}

public sealed class TaskMlDelayRiskDto
{
    [JsonPropertyName("model")]
    public string Model { get; init; } = string.Empty;

    [JsonPropertyName("score")]
    public double Score { get; init; }

    [JsonPropertyName("threshold")]
    public double Threshold { get; init; }

    [JsonPropertyName("predicted_late")]
    public bool PredictedLate { get; init; }

    [JsonPropertyName("model_sha256")]
    public string ModelSha256 { get; init; } = string.Empty;
}

public sealed class TaskMlRemainingTimeDto
{
    [JsonPropertyName("model")]
    public string Model { get; init; } = string.Empty;

    [JsonPropertyName("elapsed_hours")]
    public int ElapsedHours { get; init; }

    [JsonPropertyName("estimated_remaining_hours")]
    public double EstimatedRemainingHours { get; init; }

    [JsonPropertyName("model_sha256")]
    public string ModelSha256 { get; init; } = string.Empty;
}

public sealed class TaskMlPredictionResponseDto
{
    [JsonPropertyName("model_training_data")]
    public string ModelTrainingData { get; init; } = string.Empty;

    [JsonPropertyName("experimental")]
    public bool Experimental { get; init; }

    [JsonPropertyName("real_world_validated")]
    public bool RealWorldValidated { get; init; }

    [JsonPropertyName("delay_risk_at_creation")]
    public TaskMlDelayRiskDto DelayRiskAtCreation { get; init; } = null!;

    [JsonPropertyName("remaining_time")]
    public TaskMlRemainingTimeDto RemainingTime { get; init; } = null!;

    [JsonPropertyName("input_source")]
    public string InputSource { get; init; } = string.Empty;
}

public sealed class MlServiceHealthModelInfoDto
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("sha256")]
    public string Sha256 { get; init; } = string.Empty;
}

public sealed class MlServiceHealthModelsDto
{
    [JsonPropertyName("classification")]
    public MlServiceHealthModelInfoDto Classification { get; init; } = null!;

    [JsonPropertyName("regression")]
    public MlServiceHealthModelInfoDto Regression { get; init; } = null!;
}

public sealed class MlServiceHealthResponseDto
{
    [JsonPropertyName("status")]
    public string Status { get; init; } = string.Empty;

    [JsonPropertyName("model_training_data")]
    public string ModelTrainingData { get; init; } = string.Empty;

    [JsonPropertyName("experimental")]
    public bool Experimental { get; init; }

    [JsonPropertyName("real_world_validated")]
    public bool RealWorldValidated { get; init; }

    [JsonPropertyName("models")]
    public MlServiceHealthModelsDto Models { get; init; } = null!;
}
