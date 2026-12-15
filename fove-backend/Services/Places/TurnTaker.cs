namespace fove_backend.Services.Places;

/// <summary>
/// Sends questions to a shared free service one at a time, with a pause between.
/// </summary>
public sealed class TurnTaker(TimeSpan gap)
{
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(15);

    private readonly SemaphoreSlim _turn = new(1);
    private long _last = -(long)gap.TotalMilliseconds;

    /// <exception cref="HttpRequestException">Too many others are waiting.</exception>
    public async Task<T> RunAsync<T>(Func<Task<T>> ask, CancellationToken cancellationToken)
    {
        if (!await _turn.WaitAsync(LongestWait, cancellationToken))
        {
            throw new HttpRequestException("Too many questions are waiting.");
        }

        try
        {
            var wait = gap - TimeSpan.FromMilliseconds(Environment.TickCount64 - _last);
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, cancellationToken);
            }

            return await ask();
        }
        finally
        {
            _last = Environment.TickCount64;
            _turn.Release();
        }
    }
}
