using System.ComponentModel.DataAnnotations;

namespace TaskTracker.Entities.DTOs;

public record TaskMlConsentDto(bool Granted, DateTime? GrantedAt, DateTime? RevokedAt, string? PolicyVersion);

public record TaskCollaborativeMlConsentDto(bool Granted, string CurrentPolicyVersion);

public class UpdateTaskMlConsentDto
{
    [Required]
    public bool? Granted { get; init; }

    [Required]
    public long? Version { get; init; }
}

public sealed class UpdateTaskCollaborativeMlConsentDto
{
    [Required]
    public bool? Granted { get; init; }

    [Required]
    public long? Version { get; init; }

    [StringLength(32)]
    public string? PolicyVersion { get; init; }
}
