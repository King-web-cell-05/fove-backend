using fove_backend.DTOs.Auth;
using fove_backend.Models;
using fove_backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace fove_backend.Controllers;

[ApiController]
[Route("api/auth")]
[EnableRateLimiting(RateLimitPolicy)]
public class AuthController(
    RegistrationService registration,
    EmailVerificationService verification,
    LoginService loginService,
    PasswordResetService passwordReset,
    AccountDeletionService deletion,
    CodeEmailLimits limits,
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager) : ControllerBase
{
    public const string RateLimitPolicy = "auth";

    [HttpPost("register")]
    [AllowAnonymous]
    [ProducesResponseType<RegisterResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Register(
        RegisterRequest request,
        CancellationToken cancellationToken)
    {
        if (!limits.IsOpen(CodePurpose.VerifyEmail))
        {
            return TooManyEmails();
        }

        var result = await registration.RegisterAsync(request, cancellationToken);

        switch (result.Status)
        {
            case RegistrationStatus.Registered:
                return StatusCode(
                    StatusCodes.Status201Created,
                    new RegisterResponse(
                        request.Email.Trim(),
                        result.EmailSent,
                        result.RetryAfterSeconds,
                        result.OwnerToken));

            case RegistrationStatus.EmailTaken:
                return Problem(
                    detail: "An account with this email already exists.",
                    statusCode: StatusCodes.Status409Conflict);

            case RegistrationStatus.TooSoon:
                return TooSoon(result.RetryAfterSeconds);

            default:
                foreach (var error in result.Errors ?? [])
                {
                    var field = error.Code.StartsWith("Password", StringComparison.Ordinal)
                        ? nameof(request.Password)
                        : nameof(request.Email);
                    ModelState.AddModelError(field, error.Description);
                }
                return ValidationProblem(ModelState);
        }
    }

    [HttpPost("verify-email")]
    [AllowAnonymous]
    [ProducesResponseType<MessageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> VerifyEmail(
        VerifyEmailRequest request,
        CancellationToken cancellationToken)
    {
        var verified = await verification.VerifyAsync(
            request.Email.Trim(),
            request.Code,
            request.OwnerToken,
            cancellationToken);

        return verified
            ? Ok(new MessageResponse("Your email is verified. You can now sign in."))
            : Problem(
                detail: "That code is incorrect or has expired, or someone registered this email again. Request a new code, or register again.",
                statusCode: StatusCodes.Status400BadRequest);
    }

    [HttpPost("resend-verification")]
    [AllowAnonymous]
    [ProducesResponseType<ResendVerificationResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> ResendVerification(
        ResendVerificationRequest request,
        CancellationToken cancellationToken)
    {
        if (!limits.IsOpen(CodePurpose.VerifyEmail))
        {
            return TooManyEmails();
        }

        var user = await userManager.FindByEmailAsync(request.Email.Trim());

        // Unknown and already verified emails get the normal answer, but no email.
        if (user is null || user.EmailConfirmed || user.IsSuspended)
        {
            return Accepted(
                new ResendVerificationResponse(verification.ResendCooldownSeconds));
        }

        var result = await verification.SendCodeAsync(user, cancellationToken);

        return result.Status switch
        {
            SendCodeStatus.Sent =>
                Accepted(new ResendVerificationResponse(result.RetryAfterSeconds)),
            SendCodeStatus.TooSoon => TooSoon(result.RetryAfterSeconds),
            SendCodeStatus.LimitReached => TooManyEmails(),
            _ => Problem(
                detail: "We couldn't send the email. Please try again in a moment.",
                statusCode: StatusCodes.Status503ServiceUnavailable)
        };
    }

    /// <summary>Emails without a verified account get the normal answer, but no email.</summary>
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [ProducesResponseType<ResendVerificationResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> ForgotPassword(
        ForgotPasswordRequest request,
        CancellationToken cancellationToken)
    {
        if (!limits.IsOpen(CodePurpose.ResetPassword))
        {
            return TooManyEmails();
        }

        var result = await passwordReset.SendCodeAsync(request.Email, cancellationToken);

        return result?.Status switch
        {
            SendCodeStatus.TooSoon => TooSoon(result.RetryAfterSeconds),
            SendCodeStatus.LimitReached => TooManyEmails(),
            SendCodeStatus.EmailFailed => Problem(
                detail: "We couldn't send the email. Please try again in a moment.",
                statusCode: StatusCodes.Status503ServiceUnavailable),
            _ => Accepted(new ResendVerificationResponse(verification.ResendCooldownSeconds))
        };
    }

    [HttpPost("reset-password")]
    [AllowAnonymous]
    [ProducesResponseType<MessageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ResetPassword(
        ResetPasswordRequest request,
        CancellationToken cancellationToken)
    {
        var result = await passwordReset.ResetAsync(request, cancellationToken);

        if (result.Status == ResetPasswordStatus.Changed)
        {
            return Ok(new MessageResponse("Your password is changed. You can now sign in."));
        }

        if (result.Status == ResetPasswordStatus.InvalidCode)
        {
            return Problem(
                detail: "That code is incorrect or has expired. Check it, or request a new one.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        foreach (var error in result.Errors ?? [])
        {
            ModelState.AddModelError(nameof(request.Password), error.Description);
        }
        return ValidationProblem(ModelState);
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [ProducesResponseType<CurrentUserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Login(LoginRequest request)
    {
        var result = await loginService.LoginAsync(request);

        return result.Status switch
        {
            LoginStatus.SignedIn => Ok(await ToResponseAsync(result.User!)),
            LoginStatus.LockedOut => Problem(
                detail: "Too many failed attempts. Please wait 5 minutes and try again.",
                statusCode: StatusCodes.Status429TooManyRequests),
            LoginStatus.Suspended => Problem(
                detail: "This account is suspended. Contact an administrator for help.",
                statusCode: StatusCodes.Status403Forbidden),
            LoginStatus.EmailNotVerified => Problem(
                detail: "Verify your email address before signing in.",
                statusCode: StatusCodes.Status403Forbidden,
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = "emailNotVerified",
                    ["ownerToken"] = verification.OwnerToken(result.User!)
                }),
            _ => Problem(
                detail: "Incorrect email or password.",
                statusCode: StatusCodes.Status401Unauthorized)
        };
    }

    [HttpPost("logout")]
    [AllowAnonymous]
    [DisableRateLimiting]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout()
    {
        await signInManager.SignOutAsync();
        return NoContent();
    }

    [HttpGet("me")]
    [Authorize]
    [DisableRateLimiting]
    [ProducesResponseType<CurrentUserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Me()
    {
        var user = await userManager.GetUserAsync(User);
        return user is null ? Unauthorized() : Ok(await ToResponseAsync(user));
    }

    /// <summary>
    /// Deletes the account of the signed-in user, never someone else's. The password
    /// is asked again, so an unlocked phone is not enough.
    /// </summary>
    [HttpPost("delete-account")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> DeleteAccount(DeleteAccountRequest request)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return Unauthorized();
        }

        switch (await deletion.DeleteAsync(user, request.Password))
        {
            case DeleteAccountStatus.Deleted:
                await signInManager.SignOutAsync();
                return NoContent();

            case DeleteAccountStatus.WrongPassword:
                ModelState.AddModelError(
                    nameof(request.Password),
                    "That password is not correct.");
                return ValidationProblem(ModelState);

            case DeleteAccountStatus.LockedOut:
                return Problem(
                    detail: "Too many failed attempts. Please wait 5 minutes and try again.",
                    statusCode: StatusCodes.Status429TooManyRequests);

            case DeleteAccountStatus.IsAdmin:
                return Problem(
                    detail: "Admin accounts can't be deleted here. The admin role has to be removed on the server first.",
                    statusCode: StatusCodes.Status409Conflict);

            case DeleteAccountStatus.Suspended:
                return Problem(
                    detail: "This account is suspended. Contact an administrator for help.",
                    statusCode: StatusCodes.Status409Conflict);

            default:
                return Problem(
                    detail: "Your account was not deleted, because it changed at the same moment. Please try again.",
                    statusCode: StatusCodes.Status409Conflict);
        }
    }

    private async Task<CurrentUserResponse> ToResponseAsync(ApplicationUser user) =>
        new(user.Id, user.FullName, user.Email!, [.. await userManager.GetRolesAsync(user)]);

    private ObjectResult TooManyEmails() => Problem(
        detail: "We can't send more codes right now. Please try again later.",
        statusCode: StatusCodes.Status429TooManyRequests);

    private ObjectResult TooSoon(int retryAfterSeconds)
    {
        Response.Headers.RetryAfter = retryAfterSeconds.ToString();

        return Problem(
            detail: "A code was sent recently. Please wait before requesting another.",
            statusCode: StatusCodes.Status429TooManyRequests,
            extensions: new Dictionary<string, object?>
            {
                ["retryAfterSeconds"] = retryAfterSeconds
            });
    }
}
