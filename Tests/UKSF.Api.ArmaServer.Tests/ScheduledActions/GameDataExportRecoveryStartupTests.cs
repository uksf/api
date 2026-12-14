using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.ScheduledActions;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.ScheduledActions;

public class GameDataExportRecoveryStartupTests
{
    private readonly Mock<IGameDataExportsContext> _context = new();
    private readonly Mock<IVariablesService> _variablesService = new();
    private readonly Mock<IUksfLogger> _logger = new();

    public GameDataExportRecoveryStartupTests()
    {
        _context.Setup(x => x.Add(It.IsAny<DomainGameDataExport>())).Returns(Task.CompletedTask);
    }

    private static DomainVariableItem CreateVariable(string key, object item) => new() { Key = key, Item = item };

    private void SetupVariable(string key, string value)
    {
        _variablesService.Setup(x => x.GetVariable(key)).Returns(CreateVariable(key, value));
    }

    private GameDataExportRecoveryStartup CreateSut() => new(_context.Object, _variablesService.Object, _logger.Object);

    [Fact]
    public async Task StartAsync_LogsKeyOfMissingVariable()
    {
        _variablesService.Setup(x => x.GetVariable("SERVER_PATH_CONFIG_EXPORT")).Returns(new DomainVariableItem { Key = "SERVER_PATH_CONFIG_EXPORT" });

        var sut = CreateSut();
        await sut.StartAsync(CancellationToken.None);

        _logger.Verify(x => x.LogError(It.Is<Exception>(ex => ex.Message.Contains("SERVER_PATH_CONFIG_EXPORT"))), Times.Once);
    }

    [Fact]
    public async Task StartAsync_SalvagesUnrecordedCppFile()
    {
        using var tempStorage = new TempDirectory("uksf-cfgexport-recover");
        var file = tempStorage.Combine("config_5.23.9.cpp");
        await File.WriteAllTextAsync(file, "...");
        SetupVariable("SERVER_PATH_CONFIG_EXPORT", tempStorage.Path);

        _context.Setup(x => x.Get(It.IsAny<Func<DomainGameDataExport, bool>>())).Returns(new List<DomainGameDataExport>());

        var sut = CreateSut();
        await sut.StartAsync(CancellationToken.None);

        _context.Verify(
            x => x.Add(It.Is<DomainGameDataExport>(r => r.ModpackVersion == "5.23.9" && r.Status == GameDataExportStatus.Success && r.HasConfig)),
            Times.Once
        );
    }

    [Fact]
    public async Task StartAsync_DoesNotSalvageOldFiles()
    {
        using var tempStorage = new TempDirectory("uksf-cfgexport-old");
        var file = tempStorage.Combine("config_4.0.0.cpp");
        await File.WriteAllTextAsync(file, "...");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-2));
        SetupVariable("SERVER_PATH_CONFIG_EXPORT", tempStorage.Path);

        _context.Setup(x => x.Get(It.IsAny<Func<DomainGameDataExport, bool>>())).Returns(new List<DomainGameDataExport>());

        var sut = CreateSut();
        await sut.StartAsync(CancellationToken.None);

        _context.Verify(x => x.Add(It.IsAny<DomainGameDataExport>()), Times.Never);
    }

    [Fact]
    public async Task StartAsync_DoesNotSalvageAlreadyRecordedFiles()
    {
        using var tempStorage = new TempDirectory("uksf-cfgexport-known");
        var file = tempStorage.Combine("config_5.23.9.cpp");
        await File.WriteAllTextAsync(file, "...");
        SetupVariable("SERVER_PATH_CONFIG_EXPORT", tempStorage.Path);

        _context.Setup(x => x.Get(It.IsAny<Func<DomainGameDataExport, bool>>()))
                .Returns(new List<DomainGameDataExport> { new() { ModpackVersion = "5.23.9", Status = GameDataExportStatus.Success } });

        var sut = CreateSut();
        await sut.StartAsync(CancellationToken.None);

        _context.Verify(x => x.Add(It.IsAny<DomainGameDataExport>()), Times.Never);
    }
}
