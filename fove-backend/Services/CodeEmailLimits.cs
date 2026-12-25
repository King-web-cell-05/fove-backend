using System.Net;
using System.Net.Sockets;
using fove_backend.Configuration;
using Microsoft.Extensions.Options;

namespace fove_backend.Services;

/// <summary>
/// Limits how many code emails go out, so one visitor cannot use up the emails that
/// everybody shares. Kept in memory: a restart starts the counting again.
/// </summary>
public class CodeEmailLimits(
    IOptions<EmailVerificationOptions> options,
    IHttpContextAccessor http,
    TimeProvider clock,
    ILogger<CodeEmailLimits> logger)
{
    private sealed record Taken(DateTimeOffset At, string Visitor);

    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    private readonly EmailVerificationOptions _options = options.Value;
    private readonly Lock _lock = new();

    // Never longer than the daily total
    private readonly List<Taken> _taken = [];

    /// <summary>
    /// Whether a code could be sent now. Ask this before looking up the account, so the
    /// answer is the same for every email address.
    /// </summary>
    public bool IsOpen(CodePurpose purpose)
    {
        lock (_lock)
        {
            return HasRoom(purpose, Visitor());
        }
    }

    /// <summary>Counts one email. Null when a limit is reached.</summary>
    public object? Take(CodePurpose purpose)
    {
        var visitor = Visitor();
        lock (_lock)
        {
            if (!HasRoom(purpose, visitor))
            {
                return null;
            }

            var taken = new Taken(clock.GetUtcNow(), visitor);
            _taken.Add(taken);
            return taken;
        }
    }

    /// <summary>For an email that was not sent after all.</summary>
    public void GiveBack(object taken)
    {
        lock (_lock)
        {
            // By reference, because two emails can be equal in every value.
            _taken.RemoveAll(other => ReferenceEquals(other, taken));
        }
    }

    private bool HasRoom(CodePurpose purpose, string visitor)
    {
        var now = clock.GetUtcNow();
        _taken.RemoveAll(taken => taken.At <= now - Day);

        // Sign-ups stop first, so people who already have an account can still reset
        // their password.
        var total = purpose == CodePurpose.ResetPassword
            ? _options.MaxCodesPerDay
            : _options.MaxCodesPerDay - _options.CodesKeptForResets;
        if (_taken.Count >= total)
        {
            logger.LogWarning(
                "The daily total of code emails is reached for {Purpose}: {Count} sent.",
                purpose,
                _taken.Count);
            return false;
        }

        return _taken.Count(taken => taken.Visitor == visitor && taken.At > now - TimeSpan.FromHours(1))
            < _options.MaxCodesPerVisitorPerHour;
    }

    private string Visitor()
    {
        var address = http.HttpContext?.Connection.RemoteIpAddress;
        if (address is null)
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        // One IPv6 connection can use any address that starts with the same 64 bits.
        return address.AddressFamily == AddressFamily.InterNetworkV6
            ? new IPAddress([.. address.GetAddressBytes()[..8], .. new byte[8]]).ToString()
            : address.ToString();
    }
}
