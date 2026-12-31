namespace TaskTracker.API.Services;

public sealed class MlPredictionOptions
{
    public const string SectionName = "MlPrediction";

    public bool Enabled { get; set; }
    public string BaseUrl { get; set; } = "http://127.0.0.1:8001";
    public int TimeoutSeconds { get; set; } = 5;
}
