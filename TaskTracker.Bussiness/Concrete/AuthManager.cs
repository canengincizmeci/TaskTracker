using TaskTracker.Core.Localization;
using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Bussiness.Constanst;
using TaskTracker.Bussiness.ValidationRules.FluentValidation;
using TaskTracker.Core.Aspects.Autofac;
using TaskTracker.Core.DataAccess.EfCore.UnitOfWork;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Results;
using TaskTracker.Core.Utilities.Security.Cryptography;
using TaskTracker.Core.Utilities.Security.Hashing;
using TaskTracker.Core.Utilities.Security.Jwt;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.Concrete
{
    public class AuthManager : IAuthService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly ITokenHelper _tokenHelper;
        private readonly IEmailService _emailService;
        private readonly ICurrentUserService _currentUserService;
        private readonly IConfiguration _configuration;
        private readonly ILogger<AuthManager> _logger;
        private readonly IPasswordHashService _passwordHashService;
        private readonly IIdentityNormalizer _identityNormalizer;
        private readonly IProductAnalyticsService? _productAnalytics;

        public AuthManager(
            IUnitOfWork unitOfWork,
            ITokenHelper tokenHelper,
            IEmailService emailService,
            ICurrentUserService currentUserService,
            IConfiguration configuration,
            ILogger<AuthManager> logger,
            IPasswordHashService passwordHashService,
            IIdentityNormalizer identityNormalizer,
            IProductAnalyticsService? productAnalytics = null)
        {
            _unitOfWork = unitOfWork;
            _tokenHelper = tokenHelper;
            _emailService = emailService;
            _currentUserService = currentUserService;
            _configuration = configuration;
            _logger = logger;
            _passwordHashService = passwordHashService;
            _identityNormalizer = identityNormalizer;
            _productAnalytics = productAnalytics;
        }

        public async Task<IDataResult<LoginResponseDto>> LoginAsync(UserForLoginDto dto)
        {
            var userRepo = _unitOfWork.GetRepository<User>();
            var refreshTokenRepo = _unitOfWork.GetRepository<RefreshToken>();

            var normalizedEmail = _identityNormalizer.NormalizeEmail(dto.Email);
            var user = await userRepo.GetAsync(u => u.Email == normalizedEmail);
            if (user is null || !user.Status)
            {
                _passwordHashService.VerifyUnknownAccount(dto.Password);
                return new ErrorDataResult<LoginResponseDto>(Messages.PasswordError);
            }

            var verificationOutcome = _passwordHashService.Verify(user, dto.Password);
            if (verificationOutcome == PasswordVerificationOutcome.Failed)
            {
                if (user.PasswordHashVersion == PasswordHashVersion.LegacyHmacSha512)
                    _passwordHashService.VerifyUnknownAccount(dto.Password);
                if (_productAnalytics is not null)
                {
                    await _productAnalytics.EmitAuthoritativeAsync("auth_login_failed", user.Id, null,
                        new Dictionary<string, string?> { ["outcome"] = "invalid_password" });
                }
                return new ErrorDataResult<LoginResponseDto>(Messages.PasswordError);
            }

            if (!user.IsVerified)
                return new ErrorDataResult<LoginResponseDto>(Messages.EmailNotVerified);

            var verifiedHash = user.PasswordHash;
            var verifiedSessionVersion = user.SessionVersion;
            await using var transaction = await _unitOfWork.BeginUserSessionWriteAsync(user.Id);
            if (transaction is not null)
            {
                await userRepo.ReloadAsync(user);
                if (!user.Status || user.SessionVersion != verifiedSessionVersion ||
                    !user.PasswordHash.AsSpan().SequenceEqual(verifiedHash))
                    return new ErrorDataResult<LoginResponseDto>(Messages.PasswordError);
                if (!user.IsVerified)
                    return new ErrorDataResult<LoginResponseDto>(Messages.EmailNotVerified);
            }

            var claims = await GetUserClaimsAsync(user.Id);

            var sessionId = Guid.NewGuid();
            var accessToken = _tokenHelper.CreateToken(user, claims, sessionId);
            var refreshToken = _tokenHelper.CreateRefreshToken(user.Id, sessionId);

            if (verificationOutcome == PasswordVerificationOutcome.ValidNeedsUpgrade)
                ApplyNewPasswordHash(user, dto.Password);

            await refreshTokenRepo.AddAsync(refreshToken.Record);
            try
            {
                await _unitOfWork.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
                when (verificationOutcome == PasswordVerificationOutcome.ValidNeedsUpgrade)
            {
                refreshTokenRepo.Detach(refreshToken.Record);
                await userRepo.ReloadAsync(user);

                var currentOutcome = _passwordHashService.Verify(user, dto.Password);
                if (currentOutcome == PasswordVerificationOutcome.Failed || !user.Status || !user.IsVerified)
                    return new ErrorDataResult<LoginResponseDto>(Messages.PasswordError);

                if (currentOutcome == PasswordVerificationOutcome.ValidNeedsUpgrade)
                    ApplyNewPasswordHash(user, dto.Password);

                accessToken = _tokenHelper.CreateToken(user, claims, sessionId);
                refreshToken = _tokenHelper.CreateRefreshToken(user.Id, sessionId);
                await refreshTokenRepo.AddAsync(refreshToken.Record);

                try
                {
                    await _unitOfWork.SaveChangesAsync();
                }
                catch (DbUpdateConcurrencyException)
                {
                    return new ErrorDataResult<LoginResponseDto>(Messages.PasswordCredentialChangedConcurrently);
                }
            }

            if (transaction is not null) await transaction.CommitAsync();

            if (_productAnalytics is not null)
            {
                await _productAnalytics.EmitAuthoritativeAsync("auth_login_succeeded", user.Id, null,
                    new Dictionary<string, string?> { ["outcome"] = "succeeded" });
            }

            return new SuccessDataResult<LoginResponseDto>(
                new LoginResponseDto
                {
                    AccessToken = accessToken,
                    RefreshToken = refreshToken.Credential,
                    RefreshTokenExpiration = refreshToken.Record.Expires
                },
                Messages.SuccessfulLogin
            );
        }
        [ValidationAspect(typeof(UserForRegisterDtoValidator))]
        public async Task<IResult> RegisterAsync(UserForRegisterDto dto)
        {
            if (!IsNewPasswordLengthValid(dto.Password))
                return new ErrorResult(Messages.PasswordLengthInvalid);

            var language = ApplicationLanguage.Normalize(dto.PreferredLanguage);
            if (dto.PreferredLanguage is not null && language is null)
                return new ErrorResult("Choose English or Turkish.");

            var userRepo = _unitOfWork.GetRepository<User>();
            var verificationRepo = _unitOfWork.GetRepository<EmailVerification>();
            var policyAckRepo = _unitOfWork.GetRepository<UserPolicyAcknowledgment>();
            var normalizedEmail = _identityNormalizer.NormalizeEmail(dto.Email);
            var displayUserName = _identityNormalizer.TrimUserName(dto.UserName);
            var normalizedUserName = _identityNormalizer.NormalizeUserName(dto.UserName);

            var user = new User
            {
                Email = normalizedEmail,
                PreferredLanguage = language,
                FirstName = dto.FirstName.Trim(),
                LastName = dto.LastName.Trim(),
                UserName = displayUserName,
                NormalizedUserName = normalizedUserName,
                PasswordHash = [],
                PasswordSalt = [],
                Status = true,
                IsVerified = false,
                IsPhoneVerified = false
            };

            ApplyNewPasswordHash(user, dto.Password);
            if (await userRepo.AnyAsync(u =>
                    u.Email == normalizedEmail || u.NormalizedUserName == normalizedUserName))
                return new ConflictResult(Messages.IdentityConflict);

            var code = GenerateFreshVerificationCode();

            var now = DateTime.UtcNow;
            var verification = new EmailVerification
            {
                User = user,
                Code = code,
                IsVerified = false,
                CreatedAt = now,
                DeliveryToken = Guid.NewGuid()
            };

            var termsAcknowledgment = new UserPolicyAcknowledgment
            {
                User = user,
                PolicyType = UserPolicyAcknowledgment.PolicyTermsOfService,
                PolicyVersion = UserPolicyAcknowledgment.CurrentTermsVersion,
                AcknowledgedAtUtc = now,
                Source = UserPolicyAcknowledgment.SourceRegistration
            };

            var privacyAcknowledgment = new UserPolicyAcknowledgment
            {
                User = user,
                PolicyType = UserPolicyAcknowledgment.PolicyPrivacyNotice,
                PolicyVersion = UserPolicyAcknowledgment.CurrentPrivacyNoticeVersion,
                AcknowledgedAtUtc = now,
                Source = UserPolicyAcknowledgment.SourceRegistration
            };

            await userRepo.AddAsync(user);
            await verificationRepo.AddAsync(verification);
            await policyAckRepo.AddAsync(termsAcknowledgment);
            await policyAckRepo.AddAsync(privacyAcknowledgment);
            try
            {
                await _unitOfWork.SaveChangesAsync();
            }
            catch (DbUpdateException exception) when (IsIdentityUniqueConflict(exception))
            {
                return new ConflictResult(Messages.IdentityConflict);
            }

            if (_productAnalytics is not null)
            {
                await _productAnalytics.EmitAuthoritativeAsync("user_registered", user.Id, null,
                    new Dictionary<string, string?> { ["outcome"] = "registered" });
            }

            var deliveryOutcome = await TryDeliverVerificationCodeAsync(user, verification, code);
            if (deliveryOutcome == VerificationDeliveryOutcome.Failed)
            {
                return new ErrorResult(Messages.VerificationEmailDeliveryFailed);
            }

            return new SuccessResult("Kayıt başarılı, mailine gönderilen kodu gir.");
        }
        //public async Task<Core.Utilities.Results.IResult> VerifyEmailAsync(EmailVerificationDto dto)
        //{
        //    var verificationRepo = _unitOfWork.GetRepository<EmailVerification>();
        //    var userRepo = _unitOfWork.GetRepository<User>();

        //    var verification = await verificationRepo.GetAsync(v =>
        //        v.Code == dto.Code &&
        //        !v.IsVerified);

        //    if (verification is null)
        //        return new ErrorResult(Messages.CodeNotFound);

        //    if (verification.CreatedAt.AddMinutes(10) < DateTime.UtcNow)
        //        return new ErrorResult(Messages.CodeExpired);

        //    var user = await userRepo.GetByIdAsync(verification.UserId);
        //    if (user is null)
        //        return new ErrorResult(Messages.UserNotFound);

        //    verification.IsVerified = true;
        //    user.IsVerified = true;
        //    await AddUserClaimToUserAsync(user.Id);

        //    await _unitOfWork.SaveChangesAsync();

        //    return new SuccessResult(Messages.EmailIsCorrect);
        //}
        public async Task<Core.Utilities.Results.IResult> VerifyEmailAsync(EmailVerificationDto dto)
        {
            var verificationRepo = _unitOfWork.GetRepository<EmailVerification>();
            var userRepo = _unitOfWork.GetRepository<User>();

            var normalizedEmail = _identityNormalizer.NormalizeEmail(dto.Email);
            var user = await userRepo.GetAsync(u =>
                u.Email == normalizedEmail &&
                u.IsVerified == false);

            if (user is null)
                return new ErrorResult(Messages.UserNotFound);

            var verification = (await verificationRepo.GetAllAsync(v => v.UserId == user.Id && !v.IsVerified))
                .OrderByDescending(v => v.CreatedAt).ThenByDescending(v => v.Id).FirstOrDefault();

            if (verification is null)
                return new ErrorResult(Messages.CodeNotFound);

            var now = DateTime.UtcNow;
            var expiresAt = verification.CreatedAt.Add(VerificationLifetime);
            if (expiresAt <= now)
                return new ErrorResult(Messages.CodeExpired);

            if (verification.DeliveryClaimed || verification.FailedAttemptCount >= MaxVerificationAttempts ||
                verification.LockedUntil > now)
                return new ErrorResult(Messages.CodeNotFound);

            if (!CodeGenerator.IsSixDigitCode(dto.Code) || verification.Code != dto.Code)
            {
                verification.FailedAttemptCount++;
                if (verification.FailedAttemptCount >= MaxVerificationAttempts) verification.LockedUntil = expiresAt;
                verification.Version = checked(verification.Version + 1);
                try { await _unitOfWork.SaveChangesAsync(); }
                catch (DbUpdateConcurrencyException) { return new ErrorResult(Messages.CodeNotFound); }
                return new ErrorResult(Messages.CodeNotFound);
            }

            verification.IsVerified = true;
            verification.DeliveryToken = null;
            verification.DeliveryClaimed = false;
            verification.Version = checked(verification.Version + 1);
            user.IsVerified = true;

            await AddUserClaimToUserAsync(user.Id);

            try
            {
                await _unitOfWork.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                return new ErrorResult(Messages.CodeNotFound);
            }

            return new SuccessResult(Messages.EmailIsCorrect);
        }

        public async Task<IResult> ResendVerificationAsync(ResendVerificationDto dto)
        {
            var genericResult = new SuccessResult(Messages.VerificationResendGeneric);
            var normalizedEmail = _identityNormalizer.NormalizeEmail(dto.Email);
            var userRepo = _unitOfWork.GetRepository<User>();
            var verificationRepo = _unitOfWork.GetRepository<EmailVerification>();
            var policyAckRepo = _unitOfWork.GetRepository<UserPolicyAcknowledgment>();
            var user = await userRepo.GetAsync(u => u.Email == normalizedEmail);

            if (user is null || user.IsVerified)
                return genericResult;

            var activeVerifications = await verificationRepo.GetAllAsync(v =>
                v.UserId == user.Id && !v.IsVerified);
            var currentVerification = activeVerifications
                .OrderByDescending(v => v.CreatedAt)
                .ThenByDescending(v => v.Id)
                .FirstOrDefault();

            var now = DateTime.UtcNow;
            if (currentVerification?.DeliveryClaimed == true &&
                currentVerification.CreatedAt.Add(VerificationLifetime) > now)
                return genericResult;

            var code = GenerateFreshVerificationCode(currentVerification?.Code);
            var deliveryToken = Guid.NewGuid();

            foreach (var staleVerification in activeVerifications.Where(v => v != currentVerification))
            {
                staleVerification.IsVerified = true;
                staleVerification.DeliveryToken = null;
                staleVerification.DeliveryClaimed = false;
                staleVerification.Version = checked(staleVerification.Version + 1);
            }

            if (currentVerification is null)
            {
                currentVerification = new EmailVerification
                {
                    UserId = user.Id,
                    Code = code,
                    CreatedAt = now,
                    DeliveryToken = deliveryToken
                };
                await verificationRepo.AddAsync(currentVerification);
            }
            else
            {
                currentVerification.Code = code;
                currentVerification.CreatedAt = now;
                currentVerification.FailedAttemptCount = 0;
                currentVerification.LockedUntil = null;
                currentVerification.DeliveryToken = deliveryToken;
                currentVerification.DeliveryClaimed = false;
                currentVerification.Version = checked(currentVerification.Version + 1);
            }

            try
            {
                await _unitOfWork.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                return genericResult;
            }
            catch (DbUpdateException exception) when (IsActiveVerificationUniqueConflict(exception))
            {
                return genericResult;
            }

            await TryDeliverVerificationCodeAsync(user, currentVerification, code);

            return genericResult;
        }
        public async Task<IDataResult<TokenResponseDto>> RefreshTokenAsync(RefreshTokenDto dto)
        {
            var invalid = new ErrorDataResult<TokenResponseDto>(Messages.RefreshTokenInvalid);
            var digest = RefreshTokenCredential.DigestPresentedToken(dto.RefreshToken);
            if (digest is null)
                return invalid;

            var refreshTokenRepo = _unitOfWork.GetRepository<RefreshToken>();
            var refreshToken = await refreshTokenRepo.GetAsync(rt =>
                rt.TokenDigest == digest &&
                rt.SessionId != Guid.Empty);

            if (refreshToken is null)
                return invalid;

            if (refreshToken.Expires <= DateTime.UtcNow)
            {
                if (!refreshToken.IsRevoked && _productAnalytics is not null)
                    await _productAnalytics.EmitSessionEndedAsync(refreshToken.UserId, refreshToken.SessionId, "expired");
                return invalid;
            }

            if (refreshToken.IsRevoked)
            {
                // Replay/reuse of a previously rotated or revoked token revokes the entire session.
                await using var revokeTx = await _unitOfWork.BeginUserSessionWriteAsync(refreshToken.UserId);
                var activeTokens = await refreshTokenRepo.GetAllAsync(rt =>
                    rt.UserId == refreshToken.UserId &&
                    rt.SessionId == refreshToken.SessionId &&
                    !rt.IsRevoked);
                foreach (var activeToken in activeTokens)
                    activeToken.IsRevoked = true;
                if (activeTokens.Count > 0)
                    await _unitOfWork.SaveChangesAsync();
                if (revokeTx is not null) await revokeTx.CommitAsync();
                return invalid;
            }

            await using var transaction = await _unitOfWork.BeginUserSessionWriteAsync(refreshToken.UserId);
            if (transaction is not null)
                await refreshTokenRepo.ReloadAsync(refreshToken);
            if (refreshToken.IsRevoked || refreshToken.Expires <= DateTime.UtcNow)
                return invalid;

            var user = await GetSessionUserAsync(refreshToken.UserId, reload: transaction is not null);
            if (user is not { Status: true, IsVerified: true })
                return invalid;

            refreshToken.IsRevoked = true;
            refreshTokenRepo.Update(refreshToken);
            var claims = await GetUserClaimsAsync(user.Id);
            var accessToken = _tokenHelper.CreateToken(user, claims, refreshToken.SessionId);
            var newRefreshToken = _tokenHelper.CreateRefreshToken(user.Id, refreshToken.SessionId);
            if (newRefreshToken.Record.Expires > refreshToken.Expires)
                newRefreshToken.Record.Expires = refreshToken.Expires;

            await refreshTokenRepo.AddAsync(newRefreshToken.Record);
            try
            {
                await _unitOfWork.SaveChangesAsync();
                if (transaction is not null) await transaction.CommitAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                _unitOfWork.DiscardTrackedChanges();
                return invalid;
            }

            return new SuccessDataResult<TokenResponseDto>(new TokenResponseDto
            {
                AccessToken = accessToken.Token,
                AccessTokenExpiration = accessToken.Expiration,
                RefreshToken = newRefreshToken.Credential,
                RefreshTokenExpiration = newRefreshToken.Record.Expires
            });
        }

        public async Task LogoutAsync(RefreshTokenDto dto)
        {
            var digest = RefreshTokenCredential.DigestPresentedToken(dto.RefreshToken);
            if (digest is null)
                return;

            var refreshTokenRepo = _unitOfWork.GetRepository<RefreshToken>();
            // A consumed token still identifies the session if rotation won the race with logout.
            var token = await refreshTokenRepo.GetAsync(rt => rt.TokenDigest == digest &&
                rt.SessionId != Guid.Empty && rt.Expires > DateTime.UtcNow);
            if (token is null)
                return;

            await using var transaction = await _unitOfWork.BeginUserSessionWriteAsync(token.UserId);
            var activeTokens = await refreshTokenRepo.GetAllAsync(rt =>
                rt.UserId == token.UserId && rt.SessionId == token.SessionId && !rt.IsRevoked);
            var revokedAny = activeTokens.Count > 0;
            foreach (var activeToken in activeTokens)
                activeToken.IsRevoked = true;

            await _unitOfWork.SaveChangesAsync();
            if (transaction is not null) await transaction.CommitAsync();

            if (revokedAny && _productAnalytics is not null)
                await _productAnalytics.EmitSessionEndedAsync(token.UserId, token.SessionId, "explicit_logout");
        }

        private async Task<User?> GetSessionUserAsync(int userId, bool reload)
        {
            var users = _unitOfWork.GetRepository<User>();
            var user = await users.GetByIdAsync(userId);
            if (user is not null && reload)
                await users.ReloadAsync(user);
            return user;
        }

        public async Task<IResult> ForgotPasswordAsync(ForgotPasswordDto dto)
        {
            const int otpLifetimeMinutes = 10;
            const int resendCooldownSeconds = 60;

            var genericResult = new SuccessResult(Messages.PasswordRecoveryInstructionsSent);
            var normalizedEmail = _identityNormalizer.NormalizeEmail(dto.Email);
            var userRepo = _unitOfWork.GetRepository<User>();
            var passwordResetRepo = _unitOfWork.GetRepository<PasswordResetRequest>();

            var user = await userRepo.GetAsync(u =>
                u.Email == normalizedEmail &&
                u.Status &&
                u.IsVerified);

            if (user is null)
                return genericResult;

            string code;
            PasswordResetRequest request;
            await using (var transaction = await _unitOfWork.BeginUserSessionWriteAsync(user.Id))
            {
                if (transaction is not null && !await userRepo.AnyAsync(u =>
                    u.Id == user.Id && u.Email == normalizedEmail && u.Status && u.IsVerified))
                    return genericResult;

                var now = DateTime.UtcNow;
                var activeRequests = await passwordResetRepo.GetAllAsync(r =>
                    r.UserId == user.Id &&
                    r.UsedAt == null &&
                    r.InvalidatedAt == null &&
                    (r.ExpiresAt > now ||
                     (r.ResetTokenExpiresAt.HasValue && r.ResetTokenExpiresAt.Value > now)));

                if (activeRequests.Any(r => r.CreatedAt > now.AddSeconds(-resendCooldownSeconds)))
                    return genericResult;

                foreach (var activeRequest in activeRequests)
                    activeRequest.InvalidatedAt = now;

                code = CodeGenerator.Generate6DigitCode();
                request = new PasswordResetRequest
                {
                    UserId = user.Id,
                    CodeHash = PasswordResetCodeHasher.Hash(normalizedEmail, code, _configuration["PasswordRecovery:HmacSecret"]!),
                    CreatedAt = now,
                    ExpiresAt = now.AddMinutes(otpLifetimeMinutes)
                };

                await passwordResetRepo.AddAsync(request);
                await _unitOfWork.SaveChangesAsync();
                if (transaction is not null) await transaction.CommitAsync();
            }

            try
            {
                await _emailService.SendPasswordResetCodeAsync(user.Email, code, user.PreferredLanguage);
            }
            catch (Exception)
            {
                _logger.LogError("Password reset email delivery failed.");

                try
                {
                    // Delivery runs outside the lock. Never overwrite a concurrent verification or reset.
                    await using var transaction = await _unitOfWork.BeginUserSessionWriteAsync(user.Id);
                    if (transaction is not null)
                        await passwordResetRepo.ReloadAsync(request);
                    if (request.InvalidatedAt.HasValue || request.VerifiedAt.HasValue || request.UsedAt.HasValue)
                        return genericResult;

                    request.InvalidatedAt = DateTime.UtcNow;
                    await _unitOfWork.SaveChangesAsync();
                    if (transaction is not null) await transaction.CommitAsync();
                }
                catch (Exception)
                {
                    _logger.LogError("Failed to invalidate an undelivered password reset request.");
                }
            }

            return genericResult;
        }

        public async Task<IDataResult<PasswordResetTokenDto>> VerifyPasswordResetCodeAsync(
            VerifyPasswordResetCodeDto dto)
        {
            const int maximumAttempts = 5;
            const int resetTokenLifetimeMinutes = 15;

            var failureResult = new ErrorDataResult<PasswordResetTokenDto>(
                Messages.PasswordResetCodeInvalidOrExpired);
            var normalizedEmail = _identityNormalizer.NormalizeEmail(dto.Email);
            var userRepo = _unitOfWork.GetRepository<User>();
            var passwordResetRepo = _unitOfWork.GetRepository<PasswordResetRequest>();

            var user = await userRepo.GetAsync(u =>
                u.Email == normalizedEmail &&
                u.Status &&
                u.IsVerified);

            if (user is null)
                return failureResult;

            // Share the Batch 01 user lock with issuance, password changes and resets.
            await using var transaction = await _unitOfWork.BeginUserSessionWriteAsync(user.Id);
            if (transaction is not null && !await userRepo.AnyAsync(u =>
                u.Id == user.Id && u.Email == normalizedEmail && u.Status && u.IsVerified))
                return failureResult;

            var currentRequest = await passwordResetRepo.GetAsync(r => r.UserId == user.Id,
                query => query.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id));
            if (currentRequest is null)
                return failureResult;
            if (transaction is not null)
                await passwordResetRepo.ReloadAsync(currentRequest);

            var now = DateTime.UtcNow;
            var isUnusable =
                currentRequest.UsedAt.HasValue ||
                currentRequest.InvalidatedAt.HasValue ||
                currentRequest.VerifiedAt.HasValue ||
                currentRequest.ExpiresAt <= now ||
                currentRequest.FailedAttemptCount >= maximumAttempts ||
                (currentRequest.LockedUntil.HasValue && currentRequest.LockedUntil.Value > now);

            if (isUnusable)
                return failureResult;

            var isValidCodeFormat = CodeGenerator.IsSixDigitCode(dto.Code);
            var hmacSecret = _configuration["PasswordRecovery:HmacSecret"]!;
            var isValidCode = isValidCodeFormat && PasswordResetCodeHasher.Verify(
                normalizedEmail,
                dto.Code,
                hmacSecret,
                currentRequest.CodeHash);

            if (!isValidCode)
            {
                currentRequest.FailedAttemptCount++;

                if (currentRequest.FailedAttemptCount == maximumAttempts)
                    currentRequest.LockedUntil = currentRequest.ExpiresAt;

                await _unitOfWork.SaveChangesAsync();
                if (transaction is not null) await transaction.CommitAsync();
                return failureResult;
            }

            var resetToken = PasswordResetTokenGenerator.GenerateToken();
            currentRequest.VerifiedAt = now;
            currentRequest.ResetTokenHash = PasswordResetTokenGenerator.HashToken(resetToken);
            currentRequest.ResetTokenExpiresAt = now.AddMinutes(resetTokenLifetimeMinutes);

            await _unitOfWork.SaveChangesAsync();
            if (transaction is not null) await transaction.CommitAsync();

            return new SuccessDataResult<PasswordResetTokenDto>(
                new PasswordResetTokenDto
                {
                    ResetToken = resetToken,
                    ExpiresAt = currentRequest.ResetTokenExpiresAt.Value
                },
                Messages.PasswordResetCodeVerified);
        }

        [ValidationAspect(typeof(ResetPasswordDtoValidator))]
        public async Task<IResult> ResetPasswordAsync(ResetPasswordDto dto)
        {
            // Issued reset tokens are 43 characters. Allow older opaque credentials within a bounded budget.
            if (string.IsNullOrWhiteSpace(dto.ResetToken) || dto.ResetToken.Length > 1024)
                return new ErrorResult(Messages.PasswordResetTokenInvalidOrExpired);

            var resetTokenHash = PasswordResetTokenGenerator.HashToken(dto.ResetToken);
            var passwordResetRepo = _unitOfWork.GetRepository<PasswordResetRequest>();
            var userRepo = _unitOfWork.GetRepository<User>();

            var currentRequest = await passwordResetRepo.GetAsync(r =>
                r.ResetTokenHash == resetTokenHash);
            if (currentRequest is null)
                return new ErrorResult(Messages.PasswordResetTokenInvalidOrExpired);

            await using var transaction = await _unitOfWork.BeginUserSessionWriteAsync(currentRequest.UserId);
            if (transaction is not null)
                await passwordResetRepo.ReloadAsync(currentRequest);
            var now = DateTime.UtcNow;
            if (!currentRequest.VerifiedAt.HasValue || currentRequest.UsedAt.HasValue ||
                currentRequest.InvalidatedAt.HasValue || currentRequest.ResetTokenHash != resetTokenHash ||
                !currentRequest.ResetTokenExpiresAt.HasValue || currentRequest.ResetTokenExpiresAt.Value <= now)
                return new ErrorResult(Messages.PasswordResetTokenInvalidOrExpired);

            var user = await GetSessionUserAsync(currentRequest.UserId, reload: transaction is not null);
            if (user is not { Status: true, IsVerified: true })
                return new ErrorResult(Messages.PasswordResetTokenInvalidOrExpired);

            if (string.IsNullOrEmpty(dto.NewPassword) ||
                string.IsNullOrEmpty(dto.ConfirmNewPassword))
            {
                return new ErrorResult(Messages.PasswordResetPasswordRequired);
            }

            if (!IsNewPasswordLengthValid(dto.NewPassword) ||
                !IsNewPasswordLengthValid(dto.ConfirmNewPassword))
                return new ErrorResult(Messages.PasswordLengthInvalid);

            if (dto.NewPassword != dto.ConfirmNewPassword)
                return new ErrorResult(Messages.PasswordResetPasswordsDoNotMatch);

            ApplyNewPasswordHash(user, dto.NewPassword);
            currentRequest.UsedAt = now;

            var otherResetRequests = await passwordResetRepo.GetAllAsync(r =>
                r.UserId == user.Id &&
                r.Id != currentRequest.Id &&
                r.UsedAt == null &&
                r.InvalidatedAt == null);

            foreach (var otherResetRequest in otherResetRequests)
            {
                otherResetRequest.InvalidatedAt = now;
                passwordResetRepo.Update(otherResetRequest);
            }

            await RevokeUserSessionsAsync(user);

            userRepo.Update(user);
            passwordResetRepo.Update(currentRequest);
            try
            {
                await _unitOfWork.SaveChangesAsync();
                if (transaction is not null) await transaction.CommitAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                return new ErrorResult(Messages.PasswordCredentialChangedConcurrently);
            }

            return new SuccessResult(Messages.PasswordResetSuccessful);
        }

        [ValidationAspect(typeof(ChangePasswordDtoValidator))]
        public async Task<IResult> ChangePasswordAsync(ChangePasswordDto dto)
        {
            if (string.IsNullOrEmpty(dto.CurrentPassword) ||
                string.IsNullOrEmpty(dto.NewPassword) ||
                string.IsNullOrEmpty(dto.ConfirmNewPassword))
            {
                return new ErrorResult(Messages.ChangePasswordFieldsRequired);
            }

            if (!IsNewPasswordLengthValid(dto.NewPassword) ||
                !IsNewPasswordLengthValid(dto.ConfirmNewPassword))
                return new ErrorResult(Messages.PasswordLengthInvalid);

            if (dto.NewPassword != dto.ConfirmNewPassword)
                return new ErrorResult(Messages.ChangePasswordPasswordsDoNotMatch);

            var currentUserId = _currentUserService.UserId;
            var userRepo = _unitOfWork.GetRepository<User>();
            var passwordResetRepo = _unitOfWork.GetRepository<PasswordResetRequest>();

            await using var transaction = await _unitOfWork.BeginUserSessionWriteAsync(currentUserId);
            var user = await GetSessionUserAsync(currentUserId, reload: transaction is not null);
            if (user is not { Status: true, IsVerified: true })
                return new ErrorResult(Messages.ChangePasswordUnavailable);

            if (_passwordHashService.Verify(user, dto.CurrentPassword) == PasswordVerificationOutcome.Failed)
            {
                return new ErrorResult(Messages.CurrentPasswordIncorrect);
            }

            if (_passwordHashService.Verify(user, dto.NewPassword) != PasswordVerificationOutcome.Failed)
            {
                return new ErrorResult(Messages.NewPasswordMustBeDifferent);
            }

            ApplyNewPasswordHash(user, dto.NewPassword);

            await RevokeUserSessionsAsync(user);

            var now = DateTime.UtcNow;
            var activePasswordResetRequests = await passwordResetRepo.GetAllAsync(request =>
                request.UserId == user.Id &&
                request.UsedAt == null &&
                request.InvalidatedAt == null);

            foreach (var passwordResetRequest in activePasswordResetRequests)
            {
                passwordResetRequest.InvalidatedAt = now;
                passwordResetRepo.Update(passwordResetRequest);
            }

            userRepo.Update(user);
            try
            {
                await _unitOfWork.SaveChangesAsync();
                if (transaction is not null) await transaction.CommitAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                return new ErrorResult(Messages.PasswordCredentialChangedConcurrently);
            }

            return new SuccessResult(Messages.PasswordChangeSuccessful);
        }

        private async Task RevokeUserSessionsAsync(User user)
        {
            user.SessionVersion = checked(user.SessionVersion + 1);
            var activeTokens = await _unitOfWork.GetRepository<RefreshToken>()
                .GetAllAsync(token => token.UserId == user.Id && !token.IsRevoked);
            foreach (var token in activeTokens)
                token.IsRevoked = true;
        }

        private async Task<List<OperationClaim>> GetUserClaimsAsync(int userId)
        {
            var userOperationClaimRepo =
                _unitOfWork.GetRepository<UserOperationClaim>();

            var operationClaimRepo =
                _unitOfWork.GetRepository<OperationClaim>();

            var userClaims = await userOperationClaimRepo
                .GetAllAsync(uoc => uoc.UserId == userId);

            var claimIds = userClaims.Select(u => u.OperationClaimId).ToList();

            var claims = await operationClaimRepo
                .GetAllAsync(oc => claimIds.Contains(oc.Id));

            return claims;
        }


        private async Task AddUserClaimToUserAsync(int id)
        {
          
            var userOperationClaimRepo = _unitOfWork.GetRepository<UserOperationClaim>();
            await userOperationClaimRepo.AddAsync(new UserOperationClaim
            {
                UserId = id,
                OperationClaimId = 2
            });
         
        }

        private void ApplyNewPasswordHash(User user, string password)
        {
            var passwordHash = _passwordHashService.CreateHash(user, password);
            user.PasswordHash = passwordHash.Hash;
            user.PasswordSalt = passwordHash.Salt;
            user.PasswordHashVersion = passwordHash.Version;
        }

        private static bool IsNewPasswordLengthValid(string? password) =>
            password is { Length: >= 12 and <= 128 };

        private static string GenerateFreshVerificationCode(string? previousCode = null)
        {
            string code;
            do
            {
                code = CodeGenerator.Generate6DigitCode();
            } while (code == previousCode);

            return code;
        }

        private async Task<VerificationDeliveryOutcome> TryDeliverVerificationCodeAsync(
            User user,
            EmailVerification verification,
            string code)
        {
            if (verification.DeliveryToken is null ||
                verification.DeliveryClaimed ||
                verification.IsVerified ||
                user.IsVerified)
            {
                return VerificationDeliveryOutcome.Superseded;
            }

            verification.DeliveryClaimed = true;
            verification.Version = checked(verification.Version + 1);
            try
            {
                await _unitOfWork.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                return VerificationDeliveryOutcome.Superseded;
            }

            var outcome = VerificationDeliveryOutcome.Delivered;
            try
            {
                await _emailService.SendVerificationCodeAsync(user.Email, code, user.PreferredLanguage);
            }
            catch (Exception)
            {
                _logger.LogError("Verification email delivery failed.");
                outcome = VerificationDeliveryOutcome.Failed;
            }
            finally
            {
                verification.DeliveryToken = null;
                verification.DeliveryClaimed = false;
                verification.Version = checked(verification.Version + 1);
                try
                {
                    await _unitOfWork.SaveChangesAsync();
                }
                catch (DbUpdateConcurrencyException)
                {
                    _logger.LogWarning("Verification delivery ownership was already invalidated.");
                }
            }

            return outcome;
        }

        private const int MaxVerificationAttempts = 5;
        private static readonly TimeSpan VerificationLifetime = TimeSpan.FromMinutes(10);

        private enum VerificationDeliveryOutcome
        {
            Superseded,
            Delivered,
            Failed
        }

        private static bool IsIdentityUniqueConflict(DbUpdateException exception)
        {
            if (exception.InnerException is PostgresException
                {
                    SqlState: PostgresErrorCodes.UniqueViolation,
                    ConstraintName: "IX_Users_Email" or "IX_Users_NormalizedUserName"
                })
            {
                return true;
            }

            var message = exception.InnerException?.Message;
            return message?.Contains("UNIQUE constraint failed: Users.Email", StringComparison.OrdinalIgnoreCase) == true ||
                   message?.Contains("UNIQUE constraint failed: Users.NormalizedUserName", StringComparison.OrdinalIgnoreCase) == true;
        }

        private static bool IsActiveVerificationUniqueConflict(DbUpdateException exception)
        {
            if (exception.InnerException is PostgresException
                {
                    SqlState: PostgresErrorCodes.UniqueViolation,
                    ConstraintName: "UX_EmailVerifications_UserId_Active"
                })
            {
                return true;
            }

            return exception.InnerException?.Message.Contains(
                "UNIQUE constraint failed: EmailVerifications.UserId",
                StringComparison.OrdinalIgnoreCase) == true;
        }




    }
}
