using UKSF.Api.Core.Extensions;

namespace UKSF.Api.Modpack.BuildProcess.Steps;

public partial class FileBuildStep
{
    internal async Task ParallelProcessFiles(IEnumerable<FileInfo> files, int taskLimit, Func<FileInfo, Task> process, Func<string> getLog, string error)
    {
        using SemaphoreSlim taskLimiter = new(taskLimit);
        var tasks = files.Select(file => Task.Run(
                                     async () =>
                                     {
                                         CancellationTokenSource.Token.ThrowIfCancellationRequested();
                                         await taskLimiter.WaitAsync(CancellationTokenSource.Token);

                                         try
                                         {
                                             CancellationTokenSource.Token.ThrowIfCancellationRequested();
                                             await process(file);
                                             StepLogger.LogInline(getLog());
                                         }
                                         catch (OperationCanceledException)
                                         {
                                             throw;
                                         }
                                         catch (Exception exception)
                                         {
                                             throw new Exception($"{error} '{file}'\n{exception.GetCompleteMessage()}", exception);
                                         }
                                         finally
                                         {
                                             taskLimiter.Release();
                                         }
                                     },
                                     CancellationTokenSource.Token
                                 )
        );

        StepLogger.Log(getLog());
        await Task.WhenAll(tasks);
    }

    internal async Task BatchProcessFiles(IEnumerable<FileInfo> files, int batchSize, Func<FileInfo, Task> process, Func<string> getLog, string error)
    {
        StepLogger.Log(getLog());
        foreach (var batch in files.Chunk(batchSize))
        {
            Exception failure = null;
            try
            {
                await Parallel.ForEachAsync(
                    batch,
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = Math.Min(batchSize, Environment.ProcessorCount), CancellationToken = CancellationTokenSource.Token
                    },
                    async (fileInfo, _) =>
                    {
                        try
                        {
                            await process(fileInfo);
                            StepLogger.LogInline(getLog());
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception exception)
                        {
                            failure = new Exception($"{error} '{fileInfo}'\n{exception.GetCompleteMessage()}", exception);
                            await CancellationTokenSource.CancelAsync();
                            throw failure;
                        }
                    }
                );
            }
            catch (Exception) when (failure is not null)
            {
                throw failure;
            }

            StepLogger.LogInline(getLog());
            CancellationTokenSource.Token.ThrowIfCancellationRequested();
        }

        StepLogger.LogInline(getLog());
    }
}
