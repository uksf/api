using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class RptLogServiceReadAndWatchTests : IDisposable
{
    private readonly RptLogService _sut = new(new Mock<IVariablesService>().Object, new Mock<IUksfLogger>().Object);
    private readonly List<string> _tempDirectories = [];

    public void Dispose()
    {
        foreach (var dir in _tempDirectories)
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    private string CreateTempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"RptLogServiceTests_{Guid.NewGuid()}");
        Directory.CreateDirectory(dir);
        _tempDirectories.Add(dir);
        return dir;
    }

    [Fact]
    public async Task ReadChunksAsync_SendsAllLinesInChunks()
    {
        var filePath = Path.Combine(CreateTempDirectory(), "test.rpt");
        var lines = Enumerable.Range(1, 10).Select(i => $"Line {i}").ToList();
        File.WriteAllLines(filePath, lines);

        var receivedChunks = new List<(List<string> Lines, bool IsComplete)>();
        var bytesRead = await _sut.ReadChunksAsync(
            filePath,
            5,
            (chunk, isComplete) =>
            {
                receivedChunks.Add((chunk.ToList(), isComplete));
                return Task.CompletedTask;
            }
        );

        receivedChunks.SelectMany(c => c.Lines).Should().BeEquivalentTo(lines);
        bytesRead.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task ReadChunksAsync_SetsIsCompleteOnlyOnLastChunk()
    {
        var filePath = Path.Combine(CreateTempDirectory(), "test.rpt");
        File.WriteAllLines(filePath, Enumerable.Range(1, 10).Select(i => $"Line {i}"));

        var receivedChunks = new List<(List<string> Lines, bool IsComplete)>();
        await _sut.ReadChunksAsync(
            filePath,
            5,
            (chunk, isComplete) =>
            {
                receivedChunks.Add((chunk.ToList(), isComplete));
                return Task.CompletedTask;
            }
        );

        receivedChunks.Should().HaveCountGreaterThanOrEqualTo(2);
        receivedChunks.SkipLast(1).Should().AllSatisfy(c => c.IsComplete.Should().BeFalse());
        receivedChunks.Last().IsComplete.Should().BeTrue();
    }

    [Fact]
    public async Task ReadChunksAsync_HandlesEmptyFile()
    {
        var filePath = Path.Combine(CreateTempDirectory(), "empty.rpt");
        File.WriteAllText(filePath, "");

        var receivedChunks = new List<(List<string> Lines, bool IsComplete)>();
        var bytesRead = await _sut.ReadChunksAsync(
            filePath,
            1000,
            (chunk, isComplete) =>
            {
                receivedChunks.Add((chunk.ToList(), isComplete));
                return Task.CompletedTask;
            }
        );

        receivedChunks.Should().ContainSingle();
        receivedChunks[0].Lines.Should().BeEmpty();
        receivedChunks[0].IsComplete.Should().BeTrue();
        bytesRead.Should().Be(0);
    }

    [Fact]
    public async Task ReadChunksAsync_ReadsFile_WhenLockedByAnotherProcess()
    {
        var filePath = Path.Combine(CreateTempDirectory(), "locked.rpt");
        File.WriteAllLines(filePath, ["Line 1", "Line 2", "Line 3"]);
        using var lockingStream = new FileStream(filePath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);

        var receivedChunks = new List<(List<string> Lines, bool IsComplete)>();
        await _sut.ReadChunksAsync(
            filePath,
            1000,
            (chunk, isComplete) =>
            {
                receivedChunks.Add((chunk.ToList(), isComplete));
                return Task.CompletedTask;
            }
        );

        receivedChunks.SelectMany(c => c.Lines).Should().BeEquivalentTo(["Line 1", "Line 2", "Line 3"]);
    }

    [Fact]
    public async Task ReadChunksAsync_BytesRead_MatchesFileLength()
    {
        var filePath = Path.Combine(CreateTempDirectory(), "test.rpt");
        File.WriteAllText(filePath, "Line 1\nLine 2\nLine 3\n");
        var expectedLength = new FileInfo(filePath).Length;

        var bytesRead = await _sut.ReadChunksAsync(filePath, 1000, (_, _) => Task.CompletedTask);

        bytesRead.Should().Be(expectedLength);
    }

    [Fact]
    public async Task ReadChunksAsync_HandlesLargeFile()
    {
        var filePath = Path.Combine(CreateTempDirectory(), "large.rpt");
        File.WriteAllLines(filePath, Enumerable.Range(1, 50000).Select(i => $"Line {i}"));

        var totalLines = 0;
        await _sut.ReadChunksAsync(
            filePath,
            1000,
            (chunk, _) =>
            {
                totalLines += chunk.Count;
                return Task.CompletedTask;
            }
        );

        totalLines.Should().Be(50000);
    }

    [Fact]
    public async Task WatchFile_CallsBackWithNewContent_WhenFileAppended()
    {
        var filePath = Path.Combine(CreateTempDirectory(), "test.rpt");
        File.WriteAllText(filePath, "Initial line\n");
        var receivedLines = new ConcurrentBag<List<string>>();
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var watcher = _sut.WatchFile(
            filePath,
            new FileInfo(filePath).Length,
            lines =>
            {
                receivedLines.Add(lines);
                tcs.TrySetResult();
                return Task.CompletedTask;
            }
        );

        File.AppendAllText(filePath, "New line 1\nNew line 2\n");
        await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var allLines = receivedLines.SelectMany(l => l).ToList();
        allLines.Should().Contain("New line 1").And.Contain("New line 2");
    }

    [Fact]
    public async Task WatchFile_DoesNotCallBack_WhenNoNewContent()
    {
        var filePath = Path.Combine(CreateTempDirectory(), "test.rpt");
        File.WriteAllText(filePath, "Initial line\n");
        var callbackInvoked = false;

        using var watcher = _sut.WatchFile(
            filePath,
            new FileInfo(filePath).Length,
            _ =>
            {
                callbackInvoked = true;
                return Task.CompletedTask;
            }
        );

        await Task.Delay(TimeSpan.FromSeconds(1.5));

        callbackInvoked.Should().BeFalse("callback should not be invoked when file has no new content");
    }

    [Fact]
    public async Task WatchFile_StopsWatching_WhenDisposed()
    {
        var filePath = Path.Combine(CreateTempDirectory(), "test.rpt");
        File.WriteAllText(filePath, "Initial line\n");
        var callbackInvokedAfterDispose = false;

        var watcher = _sut.WatchFile(
            filePath,
            new FileInfo(filePath).Length,
            _ =>
            {
                callbackInvokedAfterDispose = true;
                return Task.CompletedTask;
            }
        );

        watcher.Dispose();
        File.AppendAllText(filePath, "New content after dispose\n");
        await Task.Delay(TimeSpan.FromSeconds(1.5));

        callbackInvokedAfterDispose.Should().BeFalse("callback should not be invoked after watcher is disposed");
    }

    [Fact]
    public async Task WatchFile_TracksOffset_AcrossMultipleAppends()
    {
        var filePath = Path.Combine(CreateTempDirectory(), "test.rpt");
        File.WriteAllText(filePath, "Initial line\n");
        var receivedBatches = new ConcurrentBag<List<string>>();
        var firstBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var batchCount = 0;

        using var watcher = _sut.WatchFile(
            filePath,
            new FileInfo(filePath).Length,
            lines =>
            {
                receivedBatches.Add(lines);
                var count = Interlocked.Increment(ref batchCount);
                if (count == 1)
                {
                    firstBatch.TrySetResult();
                }
                else if (count >= 2)
                {
                    secondBatch.TrySetResult();
                }

                return Task.CompletedTask;
            }
        );

        File.AppendAllText(filePath, "First append\n");
        await firstBatch.Task.WaitAsync(TimeSpan.FromSeconds(5));

        File.AppendAllText(filePath, "Second append\n");
        await secondBatch.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var allLines = receivedBatches.SelectMany(l => l).ToList();
        allLines.Should().Contain("First append").And.Contain("Second append").And.NotContain("Initial line");
        allLines.GroupBy(l => l).Where(g => g.Count() > 1).Should().BeEmpty("no lines should be received more than once");
    }
}
