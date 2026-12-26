using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Hosting;
using TaskTracker.Core.Localization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.API.Services;
using TaskTracker.Bussiness.Constanst;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Utilities.Results;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.API.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [RequestSizeLimit(AuthRateLimits.MaxRequestBytes)]
    [ServiceFilter(typeof(AuthIdentityRateLimitFilter))]
    public class AuthController : ControllerBase
    {
        private readonly IAuthService _authService;
        private readonly IHostEnvironment? _environment;

        public AuthController(IAuthService authService, IHostEnvironment? environment = null)
        {
            _authService = authService;
            _environment = environment;
        }

        [Authorize]
        [HttpGet("profile")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> Profile([FromServices] TaskTrackerDbContext db,
            [FromServices] ICurrentUserService currentUser, CancellationToken cancellationToken)
        {
            var profile = await db.Users.Where(user => user.Id == currentUser.UserId && user.Status && user.IsVerified)
                .Select(user => new { username = user.UserName, user.PreferredLanguage }).SingleOrDefaultAsync(cancellationToken);
            return profile is null ? NotFound() : Ok(profile);
        }
        [Authorize]
        [HttpPut("profile/language")]
        public async Task<IActionResult> UpdateLanguage(UpdateLanguagePreference request,
            [FromServices] TaskTrackerDbContext db, [FromServices] ICurrentUserService currentUser, CancellationToken ct)
        {
            if (ApplicationLanguage.Normalize(request.PreferredLanguage) is not { } language)
                return BadRequest(new { code = "unsupported_language", message = ApiMessageLocalization.Text("Choose English or Turkish.") });

            var affected = await db.Users.Where(user => user.Id == currentUser.UserId && user.Status && user.IsVerified)
                .ExecuteUpdateAsync(update => update.SetProperty(user => user.PreferredLanguage, language), ct);
            return affected == 0 ? NotFound() : Ok(new { preferredLanguage = language });
        }

        public sealed record UpdateLanguagePreference(string? PreferredLanguage);

        [HttpPost("register")]
        [AuthRateLimit(AuthOperation.Register)]
        public async Task<IActionResult> Register(UserForRegisterDto dto)
        {
            if (dto.PreferredLanguage is not null && ApplicationLanguage.Normalize(dto.PreferredLanguage) is null)
                return BadRequest(new { code = "unsupported_language", message = ApiMessageLocalization.Text("Choose English or Turkish.") });

            var result = await _authService.RegisterAsync(dto);

            return result switch
            {
                { Success: true } or IConflictResult => RegistrationAccepted(),
                _ when result.Message == Messages.VerificationEmailDeliveryFailed => RegistrationAccepted(),
                _ => BadRequest(new { code = "validation_failed", message = ApiMessageLocalization.Text("Check the registration fields and try again.") })
            };
        }

        private IActionResult RegistrationAccepted() => Ok(new
        {
            success = true,
            message = ApiMessageLocalization.Text("If these details can be registered, a verification code will be sent.")
        });

        [HttpPost("login")]
        [AuthRateLimit(AuthOperation.Login)]
        public async Task<IActionResult> Login(UserForLoginDto dto)
        {
            var result = await _authService.LoginAsync(dto);

            if (result.Success)
            {
                AuthRefreshCookie.Append(HttpContext, result.Data.RefreshToken, result.Data.RefreshTokenExpiration, _environment);
                return Ok(result);
            }

            return result switch
            {
                _ when result.Message == Messages.EmailNotVerified => BadRequest(new
                {
                    code = "email_not_verified",
                    message = ApiMessageLocalization.Text("Verify your email before signing in. You can request another code.")
                }),
                _ when result.Message == Messages.PasswordError => BadRequest(new
                {
                    code = "invalid_credentials",
                    message = ApiMessageLocalization.Text("Email or password is incorrect.")
                }),
                _ => BadRequest(new { message = ApiMessageLocalization.Text("Sign-in could not be completed. Please try again.") })
            };
        }

        [HttpPost("verify-email")]
        [EnableRateLimiting(AuthRateLimits.Verify)]
        public async Task<IActionResult> VerifyEmail([FromBody] EmailVerificationDto dto)
        {
            var result = await _authService.VerifyEmailAsync(dto);
            if (!result.Success)
                return BadRequest(new
                {
                    message = ApiMessageLocalization.Text("The verification code is invalid or expired. Check the latest email or request a new code.")
                });

            return Ok(result);
        }

        [HttpPost("resend-verification")]
        [EnableRateLimiting(AuthRateLimits.Resend)]
        public async Task<IActionResult> ResendVerification([FromBody] ResendVerificationDto dto)
        {
            var result = await _authService.ResendVerificationAsync(dto);
            return Ok(result);
        }
        [HttpPost("refresh-token")]
        [AuthRateLimit(AuthOperation.Refresh)]
        public async Task<IActionResult> RefreshToken(
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RefreshTokenDto? dto = null)
        {
            var cookieToken = AuthRefreshCookie.Read(HttpContext);
            var presentedToken = !string.IsNullOrWhiteSpace(dto?.RefreshToken) ? dto!.RefreshToken : cookieToken;
            var result = await _authService.RefreshTokenAsync(new RefreshTokenDto { RefreshToken = presentedToken ?? string.Empty });
            if (!result.Success)
            {
                if (cookieToken is not null)
                    AuthRefreshCookie.Clear(HttpContext, _environment);
                return BadRequest(result);
            }

            AuthRefreshCookie.Append(HttpContext, result.Data.RefreshToken, result.Data.RefreshTokenExpiration, _environment);
            return Ok(result);
        }

        [HttpPost("logout")]
        public async Task<IActionResult> Logout(
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RefreshTokenDto? dto = null)
        {
            var presentedToken = !string.IsNullOrWhiteSpace(dto?.RefreshToken)
                ? dto!.RefreshToken
                : AuthRefreshCookie.Read(HttpContext);
            await _authService.LogoutAsync(new RefreshTokenDto { RefreshToken = presentedToken ?? string.Empty });
            AuthRefreshCookie.Clear(HttpContext, _environment);
            return NoContent();
        }

        [HttpPost("forgot-password")]
        [AuthRateLimit(AuthOperation.ForgotPassword)]
        public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordDto dto)
        {
            var result = await _authService.ForgotPasswordAsync(dto);
            return Ok(result);
        }

        [HttpPost("verify-password-reset-code")]
        [AuthRateLimit(AuthOperation.VerifyResetCode)]
        public async Task<IActionResult> VerifyPasswordResetCode([FromBody] VerifyPasswordResetCodeDto dto)
        {
            var result = await _authService.VerifyPasswordResetCodeAsync(dto);

            if (!result.Success)
                return BadRequest(result);

            AuthRefreshCookie.Clear(HttpContext, _environment);
            return Ok(result);
        }

        [HttpPost("reset-password")]
        [AuthRateLimit(AuthOperation.ResetPassword)]
        public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordDto dto)
        {
            var result = await _authService.ResetPasswordAsync(dto);

            if (!result.Success)
                return BadRequest(result);

            AuthRefreshCookie.Clear(HttpContext, _environment);
            return Ok(result);
        }

        [HttpPost("change-password")]
        [Authorize]
        public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordDto dto)
        {
            var result = await _authService.ChangePasswordAsync(dto);

            if (!result.Success)
                return BadRequest(result);

            AuthRefreshCookie.Clear(HttpContext, _environment);
            return Ok(result);
        }





    }
}
