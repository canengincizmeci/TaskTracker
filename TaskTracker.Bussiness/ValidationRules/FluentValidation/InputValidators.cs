using FluentValidation;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.ValidationRules.FluentValidation;

public static class InputValidators
{
    public static IValidator<CreateWorkspaceDto> CreateWorkspace { get; } = Define<CreateWorkspaceDto>(v =>
        v.RuleFor(x => (string?)x.Name).PersistedText(RequestText.WorkspaceNameMax, 1));

    public static IValidator<RenameWorkspaceDto> RenameWorkspace { get; } = Define<RenameWorkspaceDto>(v =>
        v.RuleFor(x => (string?)x.Name).PersistedText(RequestText.WorkspaceNameMax, 1));

    public static IValidator<CreateWorkspaceInvitationDto> WorkspaceInvitation { get; } = Define<CreateWorkspaceInvitationDto>(v =>
        v.RuleFor(x => (string?)x.Username).PersistedText(RequestText.UserNameMax, 1));

    public static IValidator<InviteUserToTaskDto> TaskInvitation { get; } = Define<InviteUserToTaskDto>(v =>
    {
        v.RuleFor(x => x.Permission).Must(IsSharePermission);
        v.RuleFor(x => (string?)x.Username).PersistedText(RequestText.UserNameMax, 1);
        v.RuleFor(x => x.Message).PersistedText(RequestText.InvitationNoteMax);
    });

    public static IValidator<RespondToTaskInvitationDto> InvitationResponse { get; } = Define<RespondToTaskInvitationDto>(v =>
    {
        v.RuleFor(x => x.Accept).NotNull();
        v.RuleFor(x => x.ResponseMessage).PersistedText(RequestText.InvitationNoteMax);
    });

    public static IValidator<UpdateParticipantPermissionDto> ParticipantPermission { get; } = Define<UpdateParticipantPermissionDto>(v =>
        v.RuleFor(x => x.Permission).Must(IsSharePermission));

    public static IValidator<ChangeWorkspaceMemberRoleDto> WorkspaceRoleChange { get; } = Define<ChangeWorkspaceMemberRoleDto>(v =>
        v.RuleFor(x => x.Role).Must(role => role is WorkspaceRole.Admin or WorkspaceRole.Member));

    public static IValidator<CreateTaskSubmissionDto> TaskSubmission { get; } = Define<CreateTaskSubmissionDto>(v =>
        v.RuleFor(x => x.Content).PersistedText(RequestText.SubmissionMax, 1));

    public static IValidator<AssignTaskDto> AssignTask { get; } = Define<AssignTaskDto>(v =>
        v.RuleFor(x => x.AssigneeUserId).GreaterThan(0));

    public static IValidator<CreateTaskMessageDto> DiscussionMessage { get; } = Define<CreateTaskMessageDto>(v =>
        v.RuleFor(x => x.Content).PersistedText(RequestText.DiscussionMax, 1));

    public static IValidator<ReviewTaskSubmissionDto> TaskReview { get; } = Define<ReviewTaskSubmissionDto>(v =>
    {
        v.RuleFor(x => x.Decision).IsInEnum();
        v.RuleFor(x => x.Feedback).PersistedText(RequestText.ReviewFeedbackMax);
        v.RuleFor(x => x.Feedback).NotEmpty().When(x => x.Decision == TaskReviewDecision.ChangesRequested);
    });

    public static IValidator<ReopenTaskDto> TaskReopen { get; } = Define<ReopenTaskDto>(v =>
        v.RuleFor(x => x.Reason).PersistedText(RequestText.ReopenReasonMax));

    public static IValidator<SetSubTaskAssignmentsDto> SubTaskAssignments { get; } = Define<SetSubTaskAssignmentsDto>(v =>
    {
        v.RuleFor(x => x.UserIds).Must(ValidParticipantIds);
        v.RuleFor(x => x.RemovalReason).PersistedText(RequestText.RemovalReasonMax);
    });

    public static IValidator<WorkTaskQueryDto> WorkQuery { get; } = Define<WorkTaskQueryDto>(v =>
    {
        v.RuleFor(x => x.Scope).IsInEnum();
        v.RuleFor(x => x.Due).IsInEnum();
        v.RuleFor(x => x.Sort).IsInEnum();
        v.RuleFor(x => x.Status).IsInEnum();
        v.RuleFor(x => x.Priority).IsInEnum();
        v.RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        v.RuleFor(x => x.PageSize).InclusiveBetween(1, WorkTaskQueryDto.MaxPageSize);
        v.RuleFor(x => x.Page).Must((query, page) => query.TryGetOffset(out _))
            .WithErrorCode("page_out_of_range")
            .When(query => query.Page >= 1 && query.PageSize is >= 1 and <= WorkTaskQueryDto.MaxPageSize);
        v.RuleFor(x => x.Search).PersistedText(WorkTaskQueryDto.MaxSearchLength);
    });

    public static bool ValidParticipantIds(IReadOnlyList<int>? ids) => ids is { Count: <= RequestText.AssignmentLimit }
        && ids.All(id => id > 0) && ids.Distinct().Count() == ids.Count;

    private static bool IsSharePermission(TaskPermission permission) => permission is TaskPermission.View or TaskPermission.Edit;

    private static IValidator<T> Define<T>(Action<InlineValidator<T>> configure)
    {
        var validator = new InlineValidator<T>();
        configure(validator);
        return validator;
    }
}
