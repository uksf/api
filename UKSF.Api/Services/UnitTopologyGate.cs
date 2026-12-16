namespace UKSF.Api.Services;

public static class UnitTopologyGate
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task Run(Func<Task> change)
    {
        await Gate.WaitAsync();
        try
        {
            await change();
        }
        finally
        {
            Gate.Release();
        }
    }
}
