-- Run with psql as the database object owner after the EF migration.
-- The logins must already exist and have dedicated passwords.
\set ON_ERROR_STOP on
BEGIN;
GRANT USAGE ON SCHEMA public TO tasktracker_messaging, tasktracker_analytics_source;
GRANT SELECT ON "BusinessOutboxMessages" TO tasktracker_messaging;
GRANT SELECT ("Id", "TaskRequestId", "InvitedUserId", "InvitedByUserId", "Status", "ExpiresAt", "Permission")
 ON "TaskShareInvitations" TO tasktracker_messaging;
GRANT SELECT ("Id", "Activity", "DeletedAt", "WorkspaceId", "Status", "OwnerId", "Title")
 ON "TaskRequests" TO tasktracker_messaging;
GRANT SELECT ("Id", "Status", "Email", "UserName", "PreferredLanguage") ON "Users" TO tasktracker_messaging;
GRANT UPDATE ("LeaseToken", "LockedUntilUtc", "AttemptCount", "PublishedAtUtc", "NextAttemptAtUtc",
 "LastErrorCode", "DeliveryStatus", "DeliveryAttempt") ON "BusinessOutboxMessages" TO tasktracker_messaging;
GRANT SELECT ("Id") ON "Users" TO tasktracker_analytics_source;
GRANT SELECT ON "AnalyticsOutboxMessages", "AnalyticsOutboxIdentities", "TaskRequests",
 "TaskShares", "TaskShareInvitations", "TaskActivities", "TaskPlanningSnapshots", "TaskPlanningRevisions",
 "TaskMlConsentEvents", "TaskCollaborativeMlConsentEvents", "WorkspaceMembers", "Workspaces", "TaskMessages",
 "TaskAttachments", "TaskSubmissions", "TaskSubmissionReviews", "SubTasks", "SubTaskActivities",
 "SubTaskAssignments", "SubTaskPlanningSnapshots", "SubTaskPlanningRevisions", "SubTaskSubmissions",
 "SubTaskSubmissionReviews", "TaskWorkingAccessEpochs", "SubTaskParticipationConsentEvents" TO tasktracker_analytics_source;
GRANT UPDATE ("ProcessingStatus", "AttemptCount", "NextAttemptAtUtc", "LeaseOwner", "LeaseToken",
 "LeaseExpiresAtUtc", "ProcessedAtUtc", "LastErrorCode")
 ON "AnalyticsOutboxMessages" TO tasktracker_analytics_source;
COMMIT;
