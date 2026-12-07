using System;
using System.Collections.Generic;
using System.Text;
using TaskTracker.Core.Entities;

namespace TaskTracker.Entities.DTOs
{
    public class UserForRegisterDto:IDto
    {
        public string? PreferredLanguage { get; set; }
        public string Email { get; set; }
        public string Password { get; set; }
        public string FirstName { get; set; }
        public string LastName { get; set; }
        public string UserName { get; set; }
        public string? PhoneNumber { get; set; }
        public bool AcceptTerms { get; set; }
        public string? TermsVersion { get; set; }
        public bool AcceptPrivacyNotice { get; set; }
        public string? PrivacyNoticeVersion { get; set; }
    }
}
