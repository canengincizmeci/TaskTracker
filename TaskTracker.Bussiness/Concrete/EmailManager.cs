using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Mail;
using System.Text;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Core.Localization;

namespace TaskTracker.Bussiness.Concrete
{
    public class EmailManager : IEmailService
    {
        private readonly string _smtpHost;
        private readonly int? _smtpPort;
        private readonly string _smtpUser;
        private readonly string _smtpPass;
        private readonly string _fromEmail;
        public EmailManager(IConfiguration configuration)
        {

            _smtpHost = configuration["Smtp:Host"]!;
            _smtpPort = int.TryParse(configuration["Smtp:Port"], out var port) && port is > 0 and <= 65535 ? port : null;
            _smtpUser = configuration["Smtp:User"]!;
            _smtpPass = configuration["Smtp:Pass"]!;
            _fromEmail = configuration["Smtp:FromEmail"]!;
        }

        public Task SendTaskShareInvitationEmailAsync(string email, string taskTitle, string inviterUsername, string invitationUrl) =>
            SendTaskShareInvitationEmailAsync(email, taskTitle, inviterUsername, invitationUrl, CancellationToken.None);

        public async Task SendTaskShareInvitationEmailAsync(string email, string taskTitle, string inviterUsername,
            string invitationUrl, CancellationToken cancellationToken, string? language = null)
        {
            using var client = CreateClient();

            using var message = new MailMessage(_fromEmail, email)
            {
                Subject = ApplicationLanguage.IsTurkish(language) ? "TaskTracker - Yeni görev daveti" : "TaskTracker - New Task Invitation",
                Body = ApplicationLanguage.IsTurkish(language)
                    ? $"Merhaba,\n\n{inviterUsername} sizi bir görevde iş birliği yapmaya davet etti.\n\nGörev: {taskTitle}\n\nDaveti inceleyin: {invitationUrl}\n\nBu davetin süresi dolabilir.\n\nTaskTracker"
                    : $@"
                        Hello,

                        {inviterUsername} invited you to collaborate on a task.

                        Task:
                        {taskTitle}

                        You can review the task using the link below:

                        {invitationUrl}

                        This invitation may expire after a certain period.

                        TaskTracker
                        ",
                SubjectEncoding = Encoding.UTF8,
                BodyEncoding = Encoding.UTF8,
                IsBodyHtml = false
            };

            await client.SendMailAsync(message, cancellationToken);
        }

        public Task SendVerificationCodeAsync(string email, string code) => SendVerificationCodeAsync(email, code, null);

        public async Task SendVerificationCodeAsync(string email, string code, string? language)
        {
            using var client = CreateClient();

            using var message = new MailMessage(_fromEmail, email)
            {
                Subject = ApplicationLanguage.IsTurkish(language) ? "Doğrulama kodunuz" : "Your verification code",
                Body = ApplicationLanguage.IsTurkish(language) ? $"Doğrulama kodunuz: {code}" : $"Your verification code is: {code}",
                SubjectEncoding = Encoding.UTF8,
                BodyEncoding = Encoding.UTF8,
                IsBodyHtml = false
            };

            await client.SendMailAsync(message);
        }

        public Task SendPasswordResetCodeAsync(string email, string code) => SendPasswordResetCodeAsync(email, code, null);

        public async Task SendPasswordResetCodeAsync(string email, string code, string? language)
        {
            using var client = CreateClient();

            using var message = new MailMessage(_fromEmail, email)
            {
                Subject = ApplicationLanguage.IsTurkish(language) ? "TaskTracker - Parola sıfırlama kodu" : "TaskTracker - Password reset code",
                Body = ApplicationLanguage.IsTurkish(language)
                    ? $"Parola sıfırlama kodunuz: {code}\n\nBu kodun geçerlilik süresi 10 dakikadır.\n\nParola sıfırlama isteğinde bulunmadıysanız bu e-postayı yok sayabilirsiniz."
                    : $@"Your password reset code is: {code}

This code expires in 10 minutes.

If you did not request a password reset, you can ignore this email.",
                SubjectEncoding = Encoding.UTF8,
                BodyEncoding = Encoding.UTF8,
                IsBodyHtml = false
            };

            await client.SendMailAsync(message);
        }

        private SmtpClient CreateClient()
        {
            if (_smtpPort is not int port || string.IsNullOrWhiteSpace(_smtpHost) || string.IsNullOrWhiteSpace(_fromEmail))
                throw new InvalidOperationException("SMTP host, port and sender must be configured to send mail.");

            return new SmtpClient(_smtpHost, port)
            {
                Credentials = new NetworkCredential(_smtpUser, _smtpPass),
                EnableSsl = true
            };
        }
    }
}
