namespace UKSF.Api.ArmaServer.Services;

internal static class SyntheticBackoff
{
    private const int MaxFactor = 32;

    public static async Task UntilAsync(Func<Task<bool>> attempt, int baseMs, CancellationToken cancellationToken = default)
    {
        var delay = baseMs;
        while (!await attempt())
        {
            await Task.Delay(delay, cancellationToken);
            delay = Math.Min(delay * 2, baseMs * MaxFactor);
        }
    }
}
