using fove_backend.Data;
using fove_backend.DTOs.Push;
using fove_backend.Models;
using Microsoft.EntityFrameworkCore;

namespace fove_backend.Services.Push;

public class PushDeviceService(AppDbContext db, PushSender sender, TimeProvider clock)
{
    public const int MaxDevices = 8;

    public async Task SaveAsync(
        PushDeviceRequest request,
        string userId,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();

        // Whoever used this device before must not get this person's alerts, or the
        // other way round.
        await db.PushDevices
            .Where(device => device.Endpoint == request.Endpoint)
            .ExecuteDeleteAsync(cancellationToken);

        db.PushDevices.Add(new PushDevice
        {
            Id = Guid.CreateVersion7(now),
            UserId = userId,
            Endpoint = request.Endpoint,
            P256dh = request.P256dh,
            Auth = request.Auth,
            CreatedAt = now
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Pressed twice: the other request saved it.
            db.ChangeTracker.Clear();
            if (!await db.PushDevices.AnyAsync(
                    device => device.Endpoint == request.Endpoint && device.UserId == userId,
                    cancellationToken))
            {
                throw;
            }
        }

        // Old phones are never signed off, so keep only the newest ones.
        var old = await db.PushDevices
            .Where(device => device.UserId == userId)
            .OrderByDescending(device => device.Id)
            .Skip(MaxDevices)
            .Select(device => device.Id)
            .ToListAsync(cancellationToken);
        if (old.Count > 0)
        {
            await db.PushDevices
                .Where(device => old.Contains(device.Id))
                .ExecuteDeleteAsync(cancellationToken);
        }
    }

    public Task RemoveAsync(string endpoint, string userId, CancellationToken cancellationToken) =>
        db.PushDevices
            .Where(device => device.Endpoint == endpoint && device.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken);

    /// <summary>Null when this device is not signed up for this person.</summary>
    public async Task<PushResult?> TestAsync(
        string endpoint,
        string userId,
        CancellationToken cancellationToken)
    {
        var device = await db.PushDevices.AsNoTracking().SingleOrDefaultAsync(
            device => device.Endpoint == endpoint && device.UserId == userId,
            cancellationToken);
        return device is null
            ? null
            : await SendAsync(
                device,
                new PushMessage(
                    "FOVE alerts work",
                    "You will hear about new hazards on your saved routes here.",
                    "/account",
                    "test"),
                cancellationToken);
    }

    /// <summary>Sends, and forgets devices that switched alerts off.</summary>
    public async Task<PushResult> SendAsync(
        PushDevice device,
        PushMessage message,
        CancellationToken cancellationToken)
    {
        var result = await sender.SendAsync(device, message, cancellationToken);
        if (result == PushResult.Gone)
        {
            await db.PushDevices
                .Where(other => other.Id == device.Id)
                .ExecuteDeleteAsync(cancellationToken);
        }

        return result;
    }
}
