using System.ComponentModel.DataAnnotations;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Entities.DTOs;

public sealed record SubTaskParticipationConsentHistoryItemDto(
    int AssignmentId,
    bool IsActivePeriod,
    DateTime? AssignedAtUtc,
    DateTime? RemovedAtUtc,
    bool Granted,
    DateTime? GrantedAtUtc,
    DateTime? RevokedAtUtc,
    string? PolicyVersion,
    int? WorkingAccessEpochId,
    bool CanWithdraw);

public sealed record SubTaskParticipationConsentDto(
    int SubTaskId,
    int? AssignmentId,
    bool HasActiveAssignment,
    bool Granted,
    DateTime? GrantedAtUtc,
    DateTime? RevokedAtUtc,
    string? PolicyVersion,
    string CurrentPolicyVersion,
    int? WorkingAccessEpochId,
    long SubTaskVersion)
{
    public bool CanGrant { get; init; }
    public bool CanWithdraw { get; init; }
    public bool EligibleForMlCollection { get; init; }
    public DateTime? AssignedAtUtc { get; init; }
    public DateTime? RemovedAtUtc { get; init; }
    public IReadOnlyList<SubTaskParticipationConsentHistoryItemDto> History { get; init; } = [];
}

public sealed class UpdateSubTaskParticipationConsentDto
{
    [Required]
    public bool? Granted { get; init; }

    public long? Version { get; init; }

    public int? AssignmentId { get; init; }

    [StringLength(SubTaskParticipationConsentEvent.MaxPolicyVersionLength)]
    public string? PolicyVersion { get; init; }
}
