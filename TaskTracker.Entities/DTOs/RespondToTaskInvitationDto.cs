using System.ComponentModel.DataAnnotations;

namespace TaskTracker.Entities.DTOs;

public sealed class RespondToTaskInvitationDto
{
    [Required(ErrorMessage = "required")]
    public bool? Accept { get; set; }
    public string? ResponseMessage { get; set; }
    [StringLength(32)]
    public string? CollaborativeMlConsentPolicyVersion { get; set; }
}
