using System;
using System.Collections.Generic;
using System.Text;

namespace TaskTracker.Bussiness.Constanst
{
    public static class Messages
    {
        public static string MaintenanceTime = "Sistem bakımda";
        public static string AuthorizationDenied = "Yetkiniz Yok";
        public static string UserRegistered = "Kullanıcı başarıyla kaydedildi";
        public static string UserNotFound = "Kullanıcı bulunamadı";
        public static string PasswordError = "Şifre hatalı";
        public static string SuccessfulLogin = "Sisteme giriş başarılı";
        public static string UserAlreadyExists = "Bu kullanıcı zaten mevcut";
        public static string AccessTokenCreated = "Access token başarıyla oluşturuldu";
        public static string CodeNotFound = "Kod yanlış veya süresi geçmiş";
        public static string EmailIsCorrect = "Email doğrulandı giriş yapabilirsiniz";
        public static string UserPassive = "Kullanıcı aktif değil";
        public static string EmailNotVerified = "Email doğrulanmadı";
        public static string VerifyEmailCode = "Kayıt başarılı, mailine gönderilen kodu gir.";
        public static string CodeExpired = "Kod süresi doldu.";
        public static string RefreshTokenInvalid = "Refresh token geçersiz";
        public static string RefreshTokenExpired = "Refresh token süresi dolmuş";
        public static string DataGettingSuccess = "Veri başarıyla çekildi";
        public static string DataAdded = "Veri başarıyla eklendi";
        public static string DataUpdated = "Veri başarıyla güncellendi";
        public static string DataDeleted = "Veri başarıyla silindi";
        public static string DataNotFound = "Veri bulunamadı";
        public static string DataListed = "Veri başarıyla listelendi";
        public static string InvalidTaskPermission = "Invalid task permission.";
        public static string TaskShared = "Görev başarıyla paylaşıldı";
        public static string TaskAlreadyShared = "Görev zaten bu kullanıcıyla paylaşılmış";
        public static string UserCannotShareTaskWithSelf = "Görevi kendinle paylaşamazsın";
        public static string TaskShareInvitationAlreadySent = "Task share invitation has already been sent.";
        public static string TaskShareInvitationSent = "Task share invitation sent successfully.";
        public static string NotificationNotFound = "Notification not found.";
        public static string InvitationNotFound = "Invitation not found.";
        public static string TaskAccepted = "Task invitation accepted successfully.";
        public static string TaskRejected = "Task invitation rejected successfully.";
        public static string InvitationAlreadyResponded = "You have already responded to this invitation.";
        public static string InvitationExpired = "This invitation has expired.";
        public static string PasswordRecoveryInstructionsSent = "If an eligible account exists, password recovery instructions have been sent.";
        public static string PasswordResetCodeInvalidOrExpired = "Invalid or expired password reset code.";
        public static string PasswordResetCodeVerified = "Password reset code verified.";
        public static string PasswordResetTokenInvalidOrExpired = "Invalid or expired password reset token.";
        public static string PasswordResetPasswordRequired = "New password and confirmation are required.";
        public static string PasswordResetPasswordsDoNotMatch = "New password and confirmation do not match.";
        public static string PasswordResetPasswordTooLong = "New password cannot exceed 128 characters.";
        public static string PasswordResetSuccessful = "Password has been reset successfully. Please sign in again.";
        public static string ChangePasswordFieldsRequired = "Current password, new password and confirmation are required.";
        public static string ChangePasswordTooLong = "New password cannot exceed 128 characters.";
        public static string ChangePasswordPasswordsDoNotMatch = "New password and confirmation do not match.";
        public static string ChangePasswordUnavailable = "Unable to change password.";
        public static string CurrentPasswordIncorrect = "Current password is incorrect.";
        public static string NewPasswordMustBeDifferent = "New password must be different from the current password.";
        public static string PasswordChangeSuccessful = "Password changed successfully. Please sign in again.";
        public static string PasswordLengthInvalid = "Password must be between 12 and 128 characters.";
        public static string PasswordCredentialChangedConcurrently = "Password changed in another request. Please try again.";
        public static string IdentityConflict = "An account with that email or username already exists.";
        public static string VerificationEmailDeliveryFailed = "Your account was created, but the verification email could not be sent. Use resend verification to try again.";
        public static string VerificationResendGeneric = "If this account needs verification, check your inbox and spam folder for a code. If nothing arrives, wait a moment and try again.";

        public static string PolicyNotFoundMessage = "Policy document was not found.";
        public static string PolicyAcknowledgedMessage = "Policy acknowledgment recorded.";
        public static string PolicyAlreadyAcknowledgedMessage = "This policy version has already been acknowledged.";

        public const string ExportNotFoundMessage = "Personal data export request was not found.";
        public const string ExportQuotaExceededMessage = "Daily personal data export request limit reached. Please try again later.";
        public const string ExportNotReadyMessage = "Personal data export archive is not ready for download.";
        public const string ExportExpiredMessage = "Personal data export archive has expired.";
        public const string ExportCannotCancelMessage = "Only pending personal data export requests can be cancelled.";
        public const string ExportCreatedMessage = "Personal data export request queued.";
        public const string ExportAlreadyActiveMessage = "An active personal data export request is already queued.";
        public const string ExportCancelledMessage = "Personal data export request cancelled.";
        public static string ActiveUserDefinitionText =
       "Distinct pseudonymized users with >= 1 product_analytics or task_workflows event (excludes system_performance, security_audit, and health checks).";
        public static string RetentionPopulationLabel =
     "First observed consented product-analytics activity (UTC date), distinct from platform registration.";

        public static string ConsentUpdatedMessage = "Product analytics preference updated.";
        public static string InvalidAnalyticsEventMessage = "One or more analytics events failed validation.";
        public static string ConcurrentChange = "The subtask changed. Refresh and retry.";
        public static string LockedParent = "The parent task is locked for subtask changes.";
        public static string InvalidState = "The subtask is in a state that does not allow this action.";
        public static string InvalidId = "Resource identifiers must be positive.";
        public static string ParticipationPolicyChanged = "The participation ML consent policy changed. Refresh and review it before giving consent.";
        public static string ActiveAssignmentRequired = "Participation consent can only be granted for an active assignment period.";
        public static string ParticipationConsentVersionRequired = "A participation consent decision and a valid subtask version are required.";
        public const string DatasetLimitExceeded = "The authorized dataset exceeds the request budget. Select a smaller workspace scope.";
        public const string ExportTemporarilyUnavailable = "The dataset export could not acquire a consistent lock because consent or task records are currently being updated. Retry shortly.";

        public static string ConcurrentChangeForTask = "The task changed. Refresh and retry.";
        public static string OwnerPolicyChanged = "The ML consent policy changed. Refresh and review it before giving consent.";
        public static string TaskUnavailable = "This task is inactive or completed/cancelled and cannot receive participants.";

        public static string WorkspaceTaskSharingUnavailable =
         "Workspace tasks use Workspace membership and cannot be shared directly.";

    }
}
