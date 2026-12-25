using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using fove_backend.Configuration;
using fove_backend.Data;
using fove_backend.Models;
using fove_backend.Services.Email;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace fove_backend.Services;

public enum SendCodeStatus
{
    Sent,
    TooSoon,
    EmailFailed,

    /// <summary>Too many code emails went out, see CodeEmailLimits.</summary>
    LimitReached
}

/// <summary>
/// Verification codes only exist before the email is confirmed and reset codes
/// only after, so one account never has both. The hash keeps them apart as well.
/// </summary>
public enum CodePurpose
{
    VerifyEmail,
    ResetPassword
}

public record SendCodeResult(SendCodeStatus Status, int RetryAfterSeconds);

public class EmailVerificationService(
    AppDbContext db,
    UserManager<ApplicationUser> userManager,
    IEmailService emailService,
    CodeEmailLimits limits,
    IOptions<EmailVerificationOptions> options,
    TimeProvider timeProvider,
    ILogger<EmailVerificationService> logger)
{
    private static readonly TimeSpan LimitWindow = TimeSpan.FromHours(1);

    private static readonly TimeSpan ResetCodeLifetime = TimeSpan.FromMinutes(10);

    private readonly EmailVerificationOptions _options = options.Value;

    /// <summary>
    /// Proves that the browser belongs to whoever chose the current password. Without
    /// it, someone could register another person's email again, and that person would
    /// then confirm an account with a stranger's password. A new password changes the
    /// security stamp, so older tokens stop working.
    /// </summary>
    public string OwnerToken(ApplicationUser user) =>
        Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(_options.HashKey),
            Encoding.UTF8.GetBytes($"owner:{user.Id}:{user.SecurityStamp}")));

    public int ResendCooldownSeconds => (int)_options.ResendCooldown.TotalSeconds;

    /// <summary>Seconds until this user may receive another code. Zero means now.</summary>
    public async Task<int> GetSendWaitSecondsAsync(
        string userId,
        CancellationToken cancellationToken)
    {
        var codes = await db.EmailVerificationCodes
            .AsNoTracking()
            .Where(code => code.UserId == userId)
            .ToListAsync(cancellationToken);

        return GetSendWaitSeconds(codes);
    }

    public Task<SendCodeResult> SendCodeAsync(
        ApplicationUser user,
        CancellationToken cancellationToken) =>
        SendCodeAsync(user, CodePurpose.VerifyEmail, cancellationToken);

    public async Task<SendCodeResult> SendCodeAsync(
        ApplicationUser user,
        CodePurpose purpose,
        CancellationToken cancellationToken)
    {
        var resets = purpose == CodePurpose.ResetPassword;
        var lifetime = resets ? ResetCodeLifetime : _options.CodeLifetime;
        var now = timeProvider.GetUtcNow();
        var codes = await db.EmailVerificationCodes
            .Where(code => code.UserId == user.Id)
            .ToListAsync(cancellationToken);

        var wait = GetSendWaitSeconds(codes);
        if (wait > 0)
        {
            return new SendCodeResult(SendCodeStatus.TooSoon, wait);
        }

        var taken = limits.Take(purpose);
        if (taken is null)
        {
            return new SendCodeResult(SendCodeStatus.LimitReached, 0);
        }

        // Only the newest code may work. Old rows are no longer needed for limits.
        foreach (var old in codes)
        {
            if (old.CreatedAt <= now - LimitWindow)
            {
                db.EmailVerificationCodes.Remove(old);
            }
            else
            {
                old.ConsumedAt ??= now;
            }
        }

        // A reset code opens an existing account, so it is harder to guess.
        var code = resets
            ? RandomNumberGenerator.GetInt32(100_000_000).ToString("D8", CultureInfo.InvariantCulture)
            : RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);

        var entity = new EmailVerificationCode
        {
            UserId = user.Id,
            CreatedAt = now,
            ExpiresAt = now + lifetime,
            LastSentAt = now
        };
        entity.CodeHash = Convert.ToHexString(Hash(entity, code, purpose));

        db.EmailVerificationCodes.Add(entity);
        await db.SaveChangesAsync(cancellationToken);

        var sent = await emailService.SendAsync(
            resets
                ? PasswordEmails.Reset(
                    user.Email!, user.FullName, code, (int)lifetime.TotalMinutes)
                : VerificationEmail.Create(
                    user.Email!, code, (int)lifetime.TotalMinutes),
            cancellationToken);

        if (sent)
        {
            return new SendCodeResult(SendCodeStatus.Sent, ResendCooldownSeconds);
        }

        // Nothing arrived, so do not make the user wait before trying again.
        limits.GiveBack(taken);
        entity.LastSentAt = null;
        entity.ConsumedAt = now;
        await db.SaveChangesAsync(cancellationToken);

        return new SendCodeResult(SendCodeStatus.EmailFailed, 0);
    }

    /// <summary>
    /// Confirms the email when the code is correct. Every failure returns false,
    /// so callers cannot tell an unknown email from a wrong or expired code.
    /// </summary>
    public async Task<bool> VerifyAsync(
        string email,
        string code,
        string ownerToken,
        CancellationToken cancellationToken)
    {
        var user = await userManager.FindByEmailAsync(email);
        if (user is null
            || user.EmailConfirmed
            || !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(OwnerToken(user)),
                Encoding.UTF8.GetBytes(ownerToken)))
        {
            return false;
        }

        var active = await CheckAsync(user, code, CodePurpose.VerifyEmail, cancellationToken);
        if (active is null)
        {
            return false;
        }

        await using var transaction =
            await db.Database.BeginTransactionAsync(cancellationToken);

        if (!await UseAsync(active, cancellationToken))
        {
            return false;
        }

        user.EmailConfirmed = true;
        var result = await userManager.UpdateAsync(user);
        if (!result.Succeeded)
        {
            logger.LogWarning("Could not confirm the email of user {UserId}.", user.Id);
            return false;
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Returns the stored code when it is correct, and counts the attempt. Call
    /// UseAsync with it, in the same transaction as the change it allows.
    /// </summary>
    public async Task<EmailVerificationCode?> CheckAsync(
        ApplicationUser user,
        string code,
        CodePurpose purpose,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var openCodes = await db.EmailVerificationCodes
            .AsNoTracking()
            .Where(item => item.UserId == user.Id && item.ConsumedAt == null)
            .ToListAsync(cancellationToken);

        var active = openCodes.MaxBy(item => item.CreatedAt);
        if (active is null || active.ExpiresAt <= now)
        {
            return null;
        }

        // Count the attempt in the database before checking the code. Parallel
        // requests therefore cannot get more guesses than the limit allows.
        var counted = await db.EmailVerificationCodes
            .Where(item => item.Id == active.Id
                && item.ConsumedAt == null
                && item.FailedAttempts < _options.MaxAttemptsPerCode)
            .ExecuteUpdateAsync(
                set => set.SetProperty(
                    item => item.FailedAttempts,
                    item => item.FailedAttempts + 1),
                cancellationToken);

        var correct = CryptographicOperations.FixedTimeEquals(
            Convert.FromHexString(active.CodeHash),
            Hash(active, code, purpose));

        return counted == 1 && correct ? active : null;
    }

    /// <summary>Returns false when another request used the code first.</summary>
    public async Task<bool> UseAsync(
        EmailVerificationCode code,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        return await db.EmailVerificationCodes
            .Where(item => item.Id == code.Id && item.ConsumedAt == null)
            .ExecuteUpdateAsync(
                set => set.SetProperty(
                    item => item.ConsumedAt,
                    (DateTimeOffset?)now),
                cancellationToken) == 1;
    }

    private int GetSendWaitSeconds(List<EmailVerificationCode> codes)
    {
        var now = timeProvider.GetUtcNow();
        var sentTimes = codes
            .Where(code => code.LastSentAt > now - LimitWindow)
            .Select(code => code.LastSentAt!.Value)
            .Order()
            .ToList();

        if (sentTimes.Count == 0)
        {
            return 0;
        }

        var allowedAt = sentTimes[^1] + _options.ResendCooldown;

        if (sentTimes.Count >= _options.MaxCodesPerHour)
        {
            var windowOpensAt = sentTimes[^_options.MaxCodesPerHour] + LimitWindow;
            allowedAt = windowOpensAt > allowedAt ? windowOpensAt : allowedAt;
        }

        return Math.Max(0, (int)Math.Ceiling((allowedAt - now).TotalSeconds));
    }

    // Including the row and user ids ties each hash to one code for one user.
    private byte[] Hash(EmailVerificationCode entity, string code, CodePurpose purpose) =>
        HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(_options.HashKey),
            Encoding.UTF8.GetBytes(purpose == CodePurpose.ResetPassword
                ? $"reset:{entity.Id:N}:{entity.UserId}:{code}"
                : $"{entity.Id:N}:{entity.UserId}:{code}"));
}
