using System.Text.Json;
using UKSF.Api.Core;
using UKSF.Api.Modpack.Models;

namespace UKSF.Api.Modpack.BuildProcess.Steps;

internal sealed class BuildStepUpdatePusher(
    ModpackBuildStep buildStep,
    Func<Task> stepUpdatedCallback,
    CancellationToken buildCancellationToken,
    TimeSpan updateInterval,
    IUksfLogger logger
) : IDisposable
{
    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private readonly SemaphoreSlim _updateSemaphore = new(1);
    private Task _loopTask = Task.CompletedTask;

    public void Start()
    {
        _loopTask = Task.Run(RunLoopAsync, CancellationToken.None);
    }

    public Task Update()
    {
        return PushUpdateAsync(respectBuildCancellation: true);
    }

    public async Task StopAndFinalUpdate()
    {
        await _cancellationTokenSource.CancelAsync();
        await _loopTask;

        try
        {
            await PushUpdateAsync(respectBuildCancellation: false);
        }
        catch (Exception ex)
        {
            logger?.LogWarning($"Failed to update step state during stop: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _cancellationTokenSource.Dispose();
        _updateSemaphore.Dispose();
    }

    private async Task RunLoopAsync()
    {
        try
        {
            var previousState = CreateSnapshot();

            while (!_cancellationTokenSource.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(updateInterval, _cancellationTokenSource.Token);

                    if (_cancellationTokenSource.IsCancellationRequested)
                    {
                        return;
                    }

                    var newState = CreateSnapshot();
                    if (newState != previousState)
                    {
                        await Update();
                        previousState = newState;
                    }

                    await Task.Yield();
                }
                catch (OperationCanceledException) when (_cancellationTokenSource.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    logger?.LogWarning($"Update pusher encountered error: {ex.Message}");

                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), _cancellationTokenSource.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            logger?.LogError($"Update pusher failed unexpectedly: {ex.Message}", ex);
        }
    }

    private async Task PushUpdateAsync(bool respectBuildCancellation)
    {
        var label = respectBuildCancellation ? "Build step update" : "Final build step update";

        try
        {
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var combinedCts = respectBuildCancellation ? CancellationTokenSource.CreateLinkedTokenSource(buildCancellationToken, timeoutCts.Token) : null;
            var token = combinedCts?.Token ?? timeoutCts.Token;

            await _updateSemaphore.WaitAsync(token);
            try
            {
                await stepUpdatedCallback();
            }
            finally
            {
                _updateSemaphore.Release();
            }
        }
        catch (OperationCanceledException) when (respectBuildCancellation && buildCancellationToken.IsCancellationRequested)
        {
            logger?.LogWarning("Build step update was cancelled - this may be expected during build cancellation");
        }
        catch (OperationCanceledException)
        {
            logger?.LogWarning($"{label} timed out after 30 seconds");
        }
        catch (Exception ex)
        {
            logger?.LogWarning($"{label} failed: {ex.Message}");
        }
    }

    private string CreateSnapshot()
    {
        var logs = buildStep.Logs;
        try
        {
            var snapshot = new
            {
                buildStep.BuildResult,
                buildStep.EndTime,
                buildStep.Finished,
                buildStep.Index,
                buildStep.Name,
                buildStep.Running,
                buildStep.StartTime,
                LogsCount = logs?.Count ?? 0,
                LastLogText = logs?.LastOrDefault()?.Text ?? ""
            };

            return JsonSerializer.Serialize(snapshot, DefaultJsonSerializerOptions.Options);
        }
        catch (Exception ex)
        {
            logger?.LogWarning($"Failed to create build step snapshot: {ex.Message}");
            return $"{buildStep.Running}_{buildStep.Finished}_{buildStep.BuildResult}_{logs?.Count ?? 0}";
        }
    }
}
