using System.ComponentModel.DataAnnotations;

namespace TaskTracker.Entities.DTOs;

public record TaskMlConsentDto(bool Granted, DateTime? GrantedAt, DateTime? RevokedAt, string? PolicyVersion,
    string CurrentPolicyVersion = "1.0");

public record TaskCollaborativeMlConsentDto(bool Granted, string CurrentPolicyVersion);

public class UpdateTaskMlConsentDto
{
    [Required]
    public bool? Granted { get; init; }

    public long? Version { get; init; }

    [StringLength(32)]
    public string? PolicyVersion { get; init; }
}

public sealed class UpdateTaskCollaborativeMlConsentDto
{
    [Required]
    public bool? Granted { get; init; }

    public long? Version { get; init; }

    [StringLength(32)]
    public string? PolicyVersion { get; init; }
}
