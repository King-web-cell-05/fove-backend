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
    EmailFailed
}

public record SendCodeResult(SendCodeStatus Status, int RetryAfterSeconds);

public class EmailVerificationService(
    AppDbContext db,
    UserManager<ApplicationUser> userManager,
    IEmailService emailService,
    IOptions<EmailVerificationOptions> options,
    TimeProvider timeProvider,
    ILogger<EmailVerificationService> logger)
{
    private static readonly TimeSpan LimitWindow = TimeSpan.FromHours(1);

    private readonly EmailVerificationOptions _options = options.Value;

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

    public async Task<SendCodeResult> SendCodeAsync(
        ApplicationUser user,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var codes = await db.EmailVerificationCodes
            .Where(code => code.UserId == user.Id)
            .ToListAsync(cancellationToken);

        var wait = GetSendWaitSeconds(codes);
        if (wait > 0)
        {
            return new SendCodeResult(SendCodeStatus.TooSoon, wait);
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

        var code = RandomNumberGenerator.GetInt32(1_000_000)
            .ToString("D6", CultureInfo.InvariantCulture);

        var entity = new EmailVerificationCode
        {
            UserId = user.Id,
            CreatedAt = now,
            ExpiresAt = now + _options.CodeLifetime,
            LastSentAt = now
        };
        entity.CodeHash = Convert.ToHexString(Hash(entity, code));

        db.EmailVerificationCodes.Add(entity);
        await db.SaveChangesAsync(cancellationToken);

        var sent = await emailService.SendAsync(
            VerificationEmail.Create(
                user.Email!,
                user.FullName,
                code,
                (int)_options.CodeLifetime.TotalMinutes),
            cancellationToken);

        if (sent)
        {
            return new SendCodeResult(SendCodeStatus.Sent, ResendCooldownSeconds);
        }

        // Nothing arrived, so do not make the user wait before trying again.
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
        CancellationToken cancellationToken)
    {
        var user = await userManager.FindByEmailAsync(email);
        if (user is null || user.EmailConfirmed)
        {
            return false;
        }

        var now = timeProvider.GetUtcNow();
        var openCodes = await db.EmailVerificationCodes
            .AsNoTracking()
            .Where(item => item.UserId == user.Id && item.ConsumedAt == null)
            .ToListAsync(cancellationToken);

        var active = openCodes.MaxBy(item => item.CreatedAt);
        if (active is null || active.ExpiresAt <= now)
        {
            return false;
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

        if (counted == 0
            || !CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(active.CodeHash),
                Hash(active, code)))
        {
            return false;
        }

        await using var transaction =
            await db.Database.BeginTransactionAsync(cancellationToken);

        var consumed = await db.EmailVerificationCodes
            .Where(item => item.Id == active.Id && item.ConsumedAt == null)
            .ExecuteUpdateAsync(
                set => set.SetProperty(
                    item => item.ConsumedAt,
                    (DateTimeOffset?)now),
                cancellationToken);

        if (consumed == 0)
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
    private byte[] Hash(EmailVerificationCode entity, string code) =>
        HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(_options.HashKey),
            Encoding.UTF8.GetBytes($"{entity.Id:N}:{entity.UserId}:{code}"));
}
