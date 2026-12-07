using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.Concrete;

public sealed class PersonalDataExportArchiveBuilder(TaskTrackerDbContext db)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    public async Task BuildZipAsync(
        int userId,
        Guid exportRequestId,
        Stream destination,
        CancellationToken cancellationToken)
    {
        var user = await db.Users
            .AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new InvalidOperationException("Subject user not found.");

        var roles = await db.UserOperationClaims
            .AsNoTracking()
            .Include(x => x.OperationClaim)
            .Where(x => x.UserId == userId)
            .OrderBy(x => x.OperationClaimId)
            .Select(x => x.OperationClaim.Name)
            .ToListAsync(cancellationToken);

        var profile = new DsarProfileDto(
            user.Id,
            user.FirstName,
            user.LastName,
            user.UserName,
            user.Email,
            user.PhoneNumber,
            user.IsVerified,
            user.UserVerifiedAt,
            user.IsPhoneVerified,
            user.PhoneVerifiedAt,
            user.Status,
            roles);

        var preferences = new DsarPreferencesDto(user.PreferredLanguage);

        var policyAcknowledgments = await db.UserPolicyAcknowledgments
            .AsNoTracking()
            .Where(x => x.UserId == userId)
            .OrderBy(x => x.AcknowledgedAtUtc)
            .ThenBy(x => x.Id)
            .Select(x => new DsarPolicyAcknowledgmentDto(
                x.PolicyType,
                x.PolicyVersion,
                x.AcknowledgedAtUtc,
                x.Source))
            .ToListAsync(cancellationToken);

        var ownedConsents = await db.TaskMlConsentEvents
            .AsNoTracking()
            .Where(x => x.ActorUserId == userId)
            .OrderBy(x => x.OccurredAtUtc).ThenBy(x => x.Id)
            .Select(x => new DsarTaskConsentEventDto(x.Id, x.TaskRequestId, x.Granted, x.PolicyVersion, x.OccurredAtUtc))
            .ToListAsync(cancellationToken);

        var collabConsents = await db.TaskCollaborativeMlConsentEvents
            .AsNoTracking()
            .Where(x => x.ActorUserId == userId)
            .OrderBy(x => x.OccurredAtUtc).ThenBy(x => x.Id)
            .Select(x => new DsarCollaborativeConsentEventDto(
                x.Id, x.TaskRequestId, x.Granted, x.PolicyVersion, x.AccessStartedAtUtc, x.OccurredAtUtc))
            .ToListAsync(cancellationToken);

        var participationConsents = await db.SubTaskParticipationConsentEvents
            .AsNoTracking()
            .Where(x => x.ActorUserId == userId)
            .OrderBy(x => x.OccurredAtUtc).ThenBy(x => x.Id)
            .Select(x => new DsarParticipationConsentEventDto(
                x.Id, x.TaskRequestId, x.SubTaskId, x.SubTaskAssignmentId,
                x.WorkingAccessEpochId, x.Granted, x.EventType, x.PolicyVersion, x.OccurredAtUtc))
            .ToListAsync(cancellationToken);

        var epochs = await db.TaskWorkingAccessEpochs
            .AsNoTracking()
            .Where(x => x.UserId == userId)
            .OrderBy(x => x.AccessStartedAtUtc).ThenBy(x => x.Id)
            .Select(x => new DsarWorkingAccessEpochDto(
                x.Id, x.TaskRequestId, x.WorkspaceId, x.EpochSequence,
                x.AccessStartedAtUtc, x.AccessEndedAtUtc, x.TransitionType, x.SourceTransitionType))
            .ToListAsync(cancellationToken);

        var consentBundle = new DsarConsentHistoryBundleDto(
            ownedConsents,
            collabConsents,
            participationConsents,
            epochs);

        // Tasks: include user-created tasks and tasks currently assigned directly to the user (without exposing unrelated collaborators' private fields)
        var tasks = await db.TaskRequests
            .AsNoTracking()
            .Where(t => t.OwnerId == userId || t.AssigneeUserId == userId)
            .OrderBy(t => t.Id)
            .Select(t => new DsarTaskDto(
                t.Id,
                t.OwnerId == userId ? "owner" : "assignee",
                t.Title,
                t.Description,
                t.Category,
                t.Priority.ToString(),
                t.Status.ToString(),
                t.WorkspaceId,
                t.CreatedAt,
                t.DueDate,
                t.Activity,
                t.DeletedAt))
            .ToListAsync(cancellationToken);

        var assignments = await db.SubTaskAssignments
            .AsNoTracking()
            .Where(a => a.UserId == userId)
            .OrderBy(a => a.Id)
            .Select(a => new DsarSubTaskAssignmentDto(
                a.Id,
                a.SubTaskId,
                a.Status.ToString(),
                a.AssignedAtUtc,
                a.RemovedAtUtc,
                a.RemovalReason))
            .ToListAsync(cancellationToken);

        var assignedSubTaskIds = assignments.Select(a => a.SubTaskId).Distinct().ToArray();

        var subTasks = await db.SubTasks
            .AsNoTracking()
            .Where(st => st.CreatedByUserId == userId || st.AssigneeUserId == userId || assignedSubTaskIds.Contains(st.Id))
            .OrderBy(st => st.Id)
            .Select(st => new DsarSubTaskItemDto(
                st.Id,
                st.TaskRequestId,
                st.CreatedByUserId == userId ? "creator" : "assignee",
                st.Title,
                st.Description,
                st.Priority.ToString(),
                st.Status.ToString(),
                st.CreatedAt,
                st.DueDate,
                st.Activity,
                st.DeletedAt))
            .ToListAsync(cancellationToken);

        var subTaskBundle = new DsarSubTaskBundleDto(subTasks, assignments);

        // User-authored submissions only
        var taskSubmissions = await db.TaskSubmissions
            .AsNoTracking()
            .Where(s => s.SubmittedByUserId == userId)
            .OrderBy(s => s.Id)
            .Select(s => new DsarSubmissionDto(
                "task", s.Id, s.TaskRequestId, null, null, s.RevisionNumber, s.Content, s.CreatedAt))
            .ToListAsync(cancellationToken);

        var subTaskSubmissions = await db.SubTaskSubmissions
            .AsNoTracking()
            .Where(s => s.SubmittedByUserId == userId)
            .OrderBy(s => s.Id)
            .Select(s => new DsarSubmissionDto(
                "subtask", s.Id, s.TaskRequestId, s.SubTaskId, s.AssignmentId, s.RevisionNumber, s.Content, s.CreatedAt))
            .ToListAsync(cancellationToken);

        var submissions = taskSubmissions.Concat(subTaskSubmissions)
            .OrderBy(s => s.SubmittedAtUtc).ThenBy(s => s.SubmissionId)
            .ToList();

        // User-authored reviews only
        var taskReviews = await db.TaskSubmissionReviews
            .AsNoTracking()
            .Where(r => r.ReviewerUserId == userId)
            .OrderBy(r => r.Id)
            .Select(r => new DsarReviewDto(
                "task", r.Id, r.TaskSubmissionId, r.Decision.ToString(), r.Feedback, r.CreatedAt))
            .ToListAsync(cancellationToken);

        var subTaskReviews = await db.SubTaskSubmissionReviews
            .AsNoTracking()
            .Where(r => r.ReviewerUserId == userId)
            .OrderBy(r => r.Id)
            .Select(r => new DsarReviewDto(
                "subtask", r.Id, r.SubTaskSubmissionId, r.Decision.ToString(), r.Feedback, r.CreatedAt))
            .ToListAsync(cancellationToken);

        var reviews = taskReviews.Concat(subTaskReviews)
            .OrderBy(r => r.ReviewedAtUtc).ThenBy(r => r.ReviewId)
            .ToList();

        // User-authored discussion messages only (other participants' messages excluded)
        var discussions = await db.TaskMessages
            .AsNoTracking()
            .Where(m => m.SenderUserId == userId)
            .OrderBy(m => m.CreatedAt).ThenBy(m => m.Id)
            .Select(m => new DsarDiscussionMessageDto(
                m.Id, m.TaskRequestId, m.Content, m.DeliveryFileCount, m.CreatedAt))
            .ToListAsync(cancellationToken);

        var workspaceMemberships = await db.WorkspaceMembers
            .AsNoTracking()
            .Include(m => m.Workspace)
            .Where(m => m.UserId == userId)
            .OrderBy(m => m.Id)
            .Select(m => new DsarWorkspaceMembershipDto(
                m.Id, m.WorkspaceId, m.Workspace.Name, m.Role.ToString(), m.IsActive, m.JoinedAt, m.RemovedAt))
            .ToListAsync(cancellationToken);

        // Invitations: protect counterparty identity by excluding counterparty userId/email/username and counterparty response messages on inbound invites
        var taskInvitations = await db.TaskShareInvitations
            .AsNoTracking()
            .Where(i => i.InvitedByUserId == userId || i.InvitedUserId == userId)
            .OrderBy(i => i.CreatedAt).ThenBy(i => i.Id)
            .Select(i => new DsarInvitationDto(
                "task_share",
                i.Id,
                i.TaskRequestId,
                i.InvitedByUserId == userId ? "outbound" : "inbound",
                i.Status.ToString(),
                i.InvitedByUserId == userId ? i.Message : i.ResponseMessage,
                i.CreatedAt,
                i.RespondedAt,
                i.ExpiresAt))
            .ToListAsync(cancellationToken);

        var workspaceInvitations = await db.WorkspaceInvitations
            .AsNoTracking()
            .Where(i => i.InvitedByUserId == userId || i.InvitedUserId == userId)
            .OrderBy(i => i.CreatedAt).ThenBy(i => i.Id)
            .Select(i => new DsarInvitationDto(
                "workspace",
                i.Id,
                i.WorkspaceId,
                i.InvitedByUserId == userId ? "outbound" : "inbound",
                i.Status.ToString(),
                null,
                i.CreatedAt,
                i.RespondedAt,
                i.ExpiresAt))
            .ToListAsync(cancellationToken);

        var invitations = taskInvitations.Concat(workspaceInvitations)
            .OrderBy(i => i.CreatedAtUtc).ThenBy(i => i.InvitationId)
            .ToList();

        var notifications = await db.Notifications
            .AsNoTracking()
            .Where(n => n.UserId == userId)
            .OrderBy(n => n.CreatedAt).ThenBy(n => n.Id)
            .Select(n => new DsarNotificationDto(
                n.Id, n.Type.ToString(), n.Title, n.Message, n.IsRead, n.CreatedAt, n.ReadAt))
            .ToListAsync(cancellationToken);

        var taskActivities = await db.TaskActivities
            .AsNoTracking()
            .Where(a => a.ActorUserId == userId)
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id)
            .Select(a => new DsarActivityDto("task", a.Id, a.TaskRequestId, a.ActivityType.ToString(), a.CreatedAt))
            .ToListAsync(cancellationToken);

        var subTaskActivities = await db.SubTaskActivities
            .AsNoTracking()
            .Where(a => a.ActorUserId == userId)
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id)
            .Select(a => new DsarActivityDto("subtask", a.Id, a.SubTaskId, a.ActivityType.ToString(), a.CreatedAt))
            .ToListAsync(cancellationToken);

        var workspaceActivities = await db.WorkspaceActivities
            .AsNoTracking()
            .Where(a => a.ActorUserId == userId)
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id)
            .Select(a => new DsarActivityDto("workspace", a.Id, a.WorkspaceId, a.ActivityType.ToString(), a.CreatedAt))
            .ToListAsync(cancellationToken);

        var activities = taskActivities
            .Concat(subTaskActivities)
            .Concat(workspaceActivities)
            .OrderBy(a => a.CreatedAtUtc)
            .ThenBy(a => a.ActivityId)
            .ToList();

        // User-uploaded attachment metadata only (StorageKey excluded; binaries not bundled in dsar-export-1.0)
        var attachmentsMetadata = await db.TaskAttachments
            .AsNoTracking()
            .Where(a => a.UploaderUserId == userId)
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id)
            .Select(a => new DsarAttachmentMetadataDto(
                a.Id,
                a.TaskRequestId,
                a.Kind.ToString(),
                a.OriginalFileName,
                a.ContentType,
                a.SizeBytes,
                a.ContentSha256,
                a.CreatedAt,
                a.IsDeleted,
                a.DeletedAt))
            .ToListAsync(cancellationToken);

        var initiatedMlExports = await db.MlDatasetExportAudits
            .AsNoTracking()
            .Where(a => a.InitiatingUserId == userId)
            .OrderBy(a => a.CreatedAtUtc)
            .Select(a => new DsarMlExportAuditDisclosureDto(
                a.Id, a.WorkspaceId, a.EligibleOnly, a.TotalRowCount, a.EligibleRowCount, a.CreatedAtUtc))
            .ToListAsync(cancellationToken);

        var analyticsDisclosures = new DsarAnalyticsDisclosureDto(
            "Analytics events are stored in a separate Analytics PostgreSQL database without raw user PII (SafeEvent allowlist). Separate Analytics DB checkpoints/lineage tables are not directly queried by this operational DSAR export.",
            false,
            initiatedMlExports);

        var entrySha256 = new Dictionary<string, string>(StringComparer.Ordinal);

        using var archive = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);

        async Task WriteJsonEntryAsync<T>(string fileName, T payload)
        {
            var entry = archive.CreateEntry(fileName, CompressionLevel.Optimal);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
            entrySha256[fileName] = Convert.ToHexStringLower(SHA256.HashData(bytes));
            await using var entryStream = entry.Open();
            await entryStream.WriteAsync(bytes, cancellationToken);
        }

        await WriteJsonEntryAsync("profile.json", profile);
        await WriteJsonEntryAsync("preferences.json", preferences);
        await WriteJsonEntryAsync("policy-acknowledgments.json", policyAcknowledgments);
        await WriteJsonEntryAsync("consent-history.json", consentBundle);
        await WriteJsonEntryAsync("tasks.json", tasks);
        await WriteJsonEntryAsync("subtasks.json", subTaskBundle);
        await WriteJsonEntryAsync("submissions.json", submissions);
        await WriteJsonEntryAsync("reviews.json", reviews);
        await WriteJsonEntryAsync("discussions.json", discussions);
        await WriteJsonEntryAsync("workspace-memberships.json", workspaceMemberships);
        await WriteJsonEntryAsync("invitations.json", invitations);
        await WriteJsonEntryAsync("notifications.json", notifications);
        await WriteJsonEntryAsync("activity-records.json", activities);
        await WriteJsonEntryAsync("attachments-metadata.json", attachmentsMetadata);
        await WriteJsonEntryAsync("analytics-disclosures.json", analyticsDisclosures);

        var recordCounts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["profile"] = 1,
            ["preferences"] = 1,
            ["policyAcknowledgments"] = policyAcknowledgments.Count,
            ["ownedTaskMlConsents"] = ownedConsents.Count,
            ["collaborativeMlConsents"] = collabConsents.Count,
            ["subTaskParticipationConsents"] = participationConsents.Count,
            ["workingAccessEpochs"] = epochs.Count,
            ["tasks"] = tasks.Count,
            ["subTasks"] = subTasks.Count,
            ["subTaskAssignments"] = assignments.Count,
            ["submissions"] = submissions.Count,
            ["reviews"] = reviews.Count,
            ["discussions"] = discussions.Count,
            ["workspaceMemberships"] = workspaceMemberships.Count,
            ["invitations"] = invitations.Count,
            ["notifications"] = notifications.Count,
            ["activityRecords"] = activities.Count,
            ["attachmentsMetadata"] = attachmentsMetadata.Count,
            ["initiatedMlExports"] = initiatedMlExports.Count
        };

        var categories = new DsarCategoryStatusDto[]
        {
            new("Account profile & roles", "profile.json", "included", "Password hash/salt and session credentials excluded."),
            new("Preferences & language", "preferences.json", "included", "Preferred UI/email language."),
            new("Policy acknowledgments", "policy-acknowledgments.json", "included", "Append-only policy acceptance history."),
            new("ML consent & working-access history", "consent-history.json", "included", "Independent of current ML consent grant state."),
            new("Tasks (created or assigned)", "tasks.json", "partially_included", "Unrelated collaborators' private fields excluded."),
            new("Subtasks & assignment periods", "subtasks.json", "partially_included", "Scoped to user-created or user-assigned subtasks."),
            new("User-authored submissions", "submissions.json", "included", "Includes only submissions authored by the requesting user."),
            new("User-authored reviews", "reviews.json", "included", "Includes only reviews authored by the requesting user."),
            new("User-authored discussions", "discussions.json", "included", "Other participants' messages are excluded."),
            new("Workspace memberships", "workspace-memberships.json", "partially_included", "Other members' identities excluded."),
            new("Invitations", "invitations.json", "redacted", "Counterparty user IDs and personal notes from other users are redacted."),
            new("Notifications", "notifications.json", "included", "Notifications addressed to the requesting user."),
            new("Activity records", "activity-records.json", "partially_included", "Scoped to actions where requesting user was the actor."),
            new("Attachment metadata", "attachments-metadata.json", "partially_included", "Metadata for user-uploaded files; internal storage keys and raw binaries excluded."),
            new("Analytics disclosures", "analytics-disclosures.json", "unavailable_separate_db", "Separate Analytics DB records are not directly queried; ML export audit counts are disclosed.")
        };

        var limitations = new[]
        {
            "Authentication credentials (password hashes, salts, refresh tokens, verification codes, password reset tokens) are excluded for security.",
            "Messages, submissions, reviews, and attachments authored by other users in shared tasks/workspaces are excluded to protect third-party privacy.",
            "Attachment binaries are excluded in dsar-export-1.0; authorized metadata is included in attachments-metadata.json.",
            "Separate Analytics PostgreSQL database tables (knowledge_checkpoints, dataset_lineage_builds) are not directly queried in dsar-export-1.0."
        };

        var manifest = new DsarExportManifestDto(
            PersonalDataExportRequest.CurrentSchemaVersion,
            exportRequestId,
            DateTime.UtcNow,
            userId,
            false,
            recordCounts,
            categories,
            entrySha256,
            limitations);

        await WriteJsonEntryAsync("manifest.json", manifest);
    }
}
