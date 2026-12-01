namespace TaskTracker.Analytics.Worker;

public static class DatasetLineageVersions
{
    public const string Contract = "dataset_lineage_v1";
    public const int SchemaVersion = 1;
    public const string HashSpec = "dataset_canonical_sha256_v1";
    public const int EventSchemaVersion = 1;
    public const int ProjectionSchemaVersion = 1;
    public const string CreationDelayFeatureContract = "creation_delay_features_v1";
    public const int CreationDelayFeatureSchemaVersion = 1;
    public const int CreationDelayLabelSchemaVersion = 1;
    public const string CreationDelayBuilderPrefix = "creation_delay_builder_v1+";

    public static string CreationDelayBuilderVersion(string gitSha) =>
        CreationDelayBuilderPrefix + gitSha.ToLowerInvariant();
}

public static class DatasetVerificationStatus
{
    public const string Verified = "verified";
    public const string Invalidated = "invalidated";
    public const string SourceUnavailable = "source_unavailable";
    public const string VersionUnsupported = "version_unsupported";
    public const string ContentMismatch = "content_mismatch";
}

public sealed record DatasetSourceScope(
    string ScopeKind,
    string? WorkspaceKey,
    string? TaskKey,
    string ScopeHash);

public sealed record DatasetCheckpointProvenance(
    Guid KnowledgeCheckpointId,
    string TaskKey,
    DateTime KnowledgeCutoffUtc,
    string ConsentEpoch,
    int EventCount,
    string EventMembershipHash,
    string PayloadHash);

public sealed record DatasetRowAnchorEvents(
    Guid? SnapshotEventId,
    Guid? CreationEventId,
    Guid? CompletionEventId);

public sealed record DatasetRowEligibility(
    string PolicyVersion,
    bool Eligible,
    string Reason);

public sealed record DatasetRowProvenance(
    int RowIndex,
    string SubjectType,
    string SubjectKey,
    Guid KnowledgeCheckpointId,
    string EventMembershipHash,
    DatasetRowAnchorEvents AnchorEvents,
    DateTime PredictionAtUtc,
    string FeatureContract,
    int FeatureSchemaVersion,
    string? LabelContract,
    int? LabelSchemaVersion,
    IReadOnlyList<string> QualityFlags,
    string MissingnessStatus,
    DatasetRowEligibility Eligibility,
    string RowContentHash);

public sealed record DatasetQualitySummary(
    int EvaluatedSubjectCount,
    int CompleteRowCount,
    int MissingEvidenceExcludeCount,
    IReadOnlyDictionary<string, int> MissingEvidenceCounts,
    IReadOnlyDictionary<string, int> RowQualityFlagCounts);

public sealed record DatasetEligibilitySummary(
    string EligibilityPolicy,
    int EvaluatedCount,
    int EligibleCount,
    int ExcludedCount,
    IReadOnlyDictionary<string, int> OutcomeCounts,
    IReadOnlyDictionary<string, int> ExclusionCounts);

public sealed record DatasetLineageManifest(
    string LineageContract,
    int LineageSchemaVersion,
    string HashSpecVersion,
    Guid DatasetBuildId,
    string DatasetContractVersion,
    DateTime CreatedAtUtc,
    Guid? KnowledgeCheckpointId,
    DateTime? PredictionAtUtc,
    DateTime? LabelCutoffAtUtc,
    DatasetSourceScope SourceScope,
    string ConsentEpoch,
    int EventSchemaVersion,
    int? ProjectionSchemaVersion,
    string FeatureContract,
    int FeatureSchemaVersion,
    string? LabelContract,
    int? LabelSchemaVersion,
    string BuilderVersion,
    int SourceEventCount,
    string SourceEventMembershipHash,
    string SourcePayloadHash,
    int RowCount,
    string DatasetContentHash,
    DatasetQualitySummary QualitySummary,
    DatasetEligibilitySummary EligibilitySummary,
    IReadOnlyList<DatasetCheckpointProvenance> Checkpoints,
    IReadOnlyList<DatasetRowProvenance> RowProvenance);

public sealed record DatasetLineageEnvelope(
    Guid DatasetBuildId,
    string DatasetContractVersion,
    int LineageSchemaVersion,
    Guid? KnowledgeCheckpointId,
    string DatasetContentHash,
    int RowCount,
    string VerificationStatus,
    string? InvalidationReason,
    DatasetLineageManifest Manifest,
    string Signature);

public sealed record DatasetVerificationChecks(
    bool? ManifestVersionsValid,
    bool? CheckpointValid,
    bool? ConsentAndScopeValid,
    bool? SourceEventMembershipValid,
    bool? EventMembershipHashValid,
    bool? SourcePayloadHashValid,
    bool? BuilderAndFeatureVersionsValid,
    bool? DatasetContentHashValid,
    bool? RowCountValid,
    bool? SummariesValid);

public sealed record DatasetLineageVerificationResult(
    string LineageContract,
    int LineageSchemaVersion,
    Guid? DatasetBuildId,
    string? DatasetContractVersion,
    Guid? KnowledgeCheckpointId,
    string? DatasetContentHash,
    string? RecomputedContentHash,
    int? RowCount,
    int? RecomputedRowCount,
    string VerificationStatus,
    string? InvalidationReason,
    DatasetVerificationChecks Checks)
{
    public bool IsVerified => VerificationStatus == DatasetVerificationStatus.Verified;
}

public sealed record DatasetLineageReadResult<TRow>(
    Guid DatasetBuildId,
    string DatasetContractVersion,
    int LineageSchemaVersion,
    Guid? KnowledgeCheckpointId,
    string DatasetContentHash,
    int RowCount,
    string VerificationStatus,
    string? InvalidationReason,
    DatasetLineageManifest Manifest,
    IReadOnlyList<TRow> Rows);

public sealed record DatasetLineageErrorOutput(
    Guid? DatasetBuildId,
    string? DatasetContractVersion,
    Guid? KnowledgeCheckpointId,
    string? VerificationStatus,
    string InvalidationReason,
    string Error);

public sealed class DatasetLineageException(DatasetLineageVerificationResult verification, string message)
    : InvalidOperationException(message)
{
    public DatasetLineageVerificationResult Verification { get; } = verification;
}
