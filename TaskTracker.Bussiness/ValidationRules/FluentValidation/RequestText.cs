using System.Buffers;
using System.Text;
using FluentValidation;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Bussiness.ValidationRules.FluentValidation;

public static class RequestText
{
    public const int TaskTitleMin = 3;
    public const int TaskTitleMax = 100;
    public const int TaskDescriptionMin = 5;
    public const int TaskDescriptionMax = 1000;
    public const int TaskCategoryMax = TaskRequest.MaxCategoryLength;
    public const int NameMax = 100;
    public const int UserNameMax = 50;
    public const int EmailMax = 200;
    public const int AssignmentLimit = 20;
    public const int RemovalReasonMax = 1000;
    public const int SubTaskTitleMax = SubTask.MaxTitleLength;
    public const int SubTaskDescriptionMax = SubTask.MaxDescriptionLength;
    public const int WorkspaceNameMax = Workspace.MaxNameLength;
    public const int InvitationNoteMax = TaskShareInvitation.MaxMessageLength;
    public const int ReopenReasonMax = TaskActivity.MaxReopeningReasonLength;
    public const int SubmissionMax = TaskSubmission.MaxContentLength;
    public const int ReviewFeedbackMax = TaskSubmissionReview.MaxFeedbackLength;
    public const int DiscussionMax = TaskMessage.MaxContentLength;

    public static bool IsStorable(string? value)
    {
        var remaining = value.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out var scalar, out var consumed) != OperationStatus.Done || scalar.Value == 0)
                return false;
            remaining = remaining[consumed..];
        }
        return true;
    }

    public static IRuleBuilderOptions<T, string?> PersistedText<T>(this IRuleBuilderInitial<T, string?> rule,
        int maximum, int minimum = 0)
    {
        return rule.Cascade(CascadeMode.Stop)
            .Must(value => minimum == 0 || !string.IsNullOrWhiteSpace(value)).WithErrorCode("required")
            .Must(value => (value?.Trim().Length ?? 0) >= minimum).WithErrorCode("min_length")
            .Must(value => (value?.Trim().Length ?? 0) <= maximum).WithErrorCode("max_length")
            .Must(IsStorable).WithErrorCode("unsupported_characters");
    }
}
