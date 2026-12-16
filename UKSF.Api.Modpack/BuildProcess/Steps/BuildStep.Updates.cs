using System.Text.Json;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.Modpack.BuildProcess.Steps;

public partial class BuildStep
{
    private void StartUpdatePusher()
    {
        _ = Task.Run(
            async () =>
            {
                try
                {
                    var previousBuildStepState = CreateBuildStepSnapshot();

                    while (!_updatePusherCancellationTokenSource.IsCancellationRequested)
                    {
                        try
                        {
                            await Task.Delay(_updateInterval, _updatePusherCancellationTokenSource.Token);

                            if (_updatePusherCancellationTokenSource.IsCancellationRequested)
                            {
                                return;
                            }

                            var newBuildStepState = CreateBuildStepSnapshot();
                            if (newBuildStepState != previousBuildStepState)
                            {
                                await Update();
                                previousBuildStepState = newBuildStepState;
                            }

                            await Task.Yield();
                        }
                        catch (OperationCanceledException) when (_updatePusherCancellationTokenSource.IsCancellationRequested)
                        {
                            return;
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogWarning($"Update pusher encountered error: {ex.Message}");

                            try
                            {
                                await Task.Delay(TimeSpan.FromSeconds(5), _updatePusherCancellationTokenSource.Token);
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
                    _logger?.LogError($"Update pusher failed unexpectedly: {ex.Message}", ex);
                }
            },
            CancellationToken.None
        );
    }

    private string CreateBuildStepSnapshot()
    {
        var logs = _buildStep.Logs;
        try
        {
            var snapshot = new
            {
                _buildStep.BuildResult,
                _buildStep.EndTime,
                _buildStep.Finished,
                _buildStep.Index,
                _buildStep.Name,
                _buildStep.Running,
                _buildStep.StartTime,
                LogsCount = logs?.Count ?? 0,
                LastLogText = logs?.LastOrDefault()?.Text ?? ""
            };

            return JsonSerializer.Serialize(snapshot, DefaultJsonSerializerOptions.Options);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning($"Failed to create build step snapshot: {ex.Message}");
            return $"{_buildStep.Running}_{_buildStep.Finished}_{_buildStep.BuildResult}_{logs?.Count ?? 0}";
        }
    }

    private void StopUpdatePusher()
    {
        _updatePusherCancellationTokenSource.Cancel();
    }

    private async Task Update()
    {
        try
        {
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var combinedCts = CancellationTokenSource.CreateLinkedTokenSource(CancellationTokenSource.Token, timeoutCts.Token);

            await _updateSemaphore.WaitAsync(combinedCts.Token);
            try
            {
                await _stepUpdatedCallback();
            }
            finally
            {
                _updateSemaphore.Release();
            }
        }
        catch (OperationCanceledException) when (CancellationTokenSource.Token.IsCancellationRequested)
        {
            _logger?.LogWarning("Build step update was cancelled - this may be expected during build cancellation");
        }
        catch (OperationCanceledException)
        {
            _logger?.LogWarning("Build step update timed out after 30 seconds - continuing with build");
        }
        catch (Exception ex)
        {
            _logger?.LogWarning($"Build step update failed: {ex.Message}");
        }
    }

    private async Task Stop()
    {
        _buildStep.Running = false;
        _buildStep.Finished = true;
        _buildStep.EndTime = DateTime.UtcNow;

        StopUpdatePusher();

        try
        {
            await FinalUpdate();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning($"Failed to update step state during stop: {ex.Message}");
        }
    }

    private async Task FinalUpdate()
    {
        try
        {
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            await _updateSemaphore.WaitAsync(timeoutCts.Token);
            try
            {
                await _stepUpdatedCallback();
            }
            finally
            {
                _updateSemaphore.Release();
            }
        }
        catch (OperationCanceledException)
        {
            _logger?.LogWarning("Final build step update timed out after 30 seconds");
        }
        catch (Exception ex)
        {
            _logger?.LogWarning($"Final build step update failed: {ex.Message}");
        }
    }
}
