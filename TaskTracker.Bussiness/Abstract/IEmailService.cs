using System;
using System.Collections.Generic;
using System.Text;

namespace TaskTracker.Bussiness.Abstract
{
    public interface IEmailService
    {
        Task SendVerificationCodeAsync(string email, string code);
        Task SendPasswordResetCodeAsync(string email, string code);
        Task SendVerificationCodeAsync(string email, string code, string? language) =>
            SendVerificationCodeAsync(email, code);
        Task SendPasswordResetCodeAsync(string email, string code, string? language) =>
            SendPasswordResetCodeAsync(email, code);
        Task SendTaskShareInvitationEmailAsync(string email, string taskTitle, string inviterUsername, string invitationUrl);
    }
}
