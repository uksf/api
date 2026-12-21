using System;
using System.Collections.Generic;
using System.IO;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class RptLogServiceTests : IDisposable
{
    private readonly Mock<IVariablesService> _mockVariablesService = new();
    private readonly RptLogService _sut;
    private readonly List<string> _tempDirectories = [];

    public RptLogServiceTests()
    {
        _sut = new RptLogService(_mockVariablesService.Object, new Mock<IUksfLogger>().Object);
    }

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

    private void SetupVariable(string key, string value)
    {
        _mockVariablesService.Setup(x => x.GetVariable(key)).Returns(new DomainVariableItem { Key = key, Item = value });
    }

    private static DomainGameServer CreateGameServer(string name = "Main", int numberHeadlessClients = 0)
    {
        return new DomainGameServer
        {
            Name = name,
            NumberHeadlessClients = numberHeadlessClients,
            Environment = GameEnvironment.Release,
            Mods = [],
            ServerMods = []
        };
    }

    private string CreateTempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"RptLogServiceTests_{Guid.NewGuid()}");
        Directory.CreateDirectory(dir);
        _tempDirectories.Add(dir);
        return dir;
    }

    [Fact]
    public void GetLogSources_ReturnsServerOnly_WhenNoHeadlessClients()
    {
        var result = _sut.GetLogSources(CreateGameServer(numberHeadlessClients: 0));

        result.Should().ContainSingle();
        result[0].Name.Should().Be("Server");
        result[0].IsServer.Should().BeTrue();
    }

    [Fact]
    public void GetLogSources_ReturnsServerAndHcs_WhenHeadlessClientsConfigured()
    {
        SetupVariable("SERVER_HEADLESS_NAMES", "Jarvis,Ultron,Vision");

        var result = _sut.GetLogSources(CreateGameServer(numberHeadlessClients: 2));

        result.Should().Equal(new RptLogSource("Server", true), new RptLogSource("Jarvis", false), new RptLogSource("Ultron", false));
    }

    [Fact]
    public void GetLogSources_ReturnsCorrectHcNames_ForThreeHeadlessClients()
    {
        SetupVariable("SERVER_HEADLESS_NAMES", "Jarvis,Ultron,Vision");

        var result = _sut.GetLogSources(CreateGameServer(numberHeadlessClients: 3));

        result.Should()
              .Equal(new RptLogSource("Server", true), new RptLogSource("Jarvis", false), new RptLogSource("Ultron", false), new RptLogSource("Vision", false));
    }

    [Fact]
    public void GetLatestRptFilePath_ReturnsLatestFile_ForServer()
    {
        var tempDir = CreateTempDirectory();
        var serverProfileDir = Path.Combine(tempDir, "Main");
        Directory.CreateDirectory(serverProfileDir);

        var oldFile = Path.Combine(serverProfileDir, "arma3server_x64_2024-01-15_18-00-00.rpt");
        var newFile = Path.Combine(serverProfileDir, "arma3server_x64_2024-01-15_20-30-00.rpt");
        File.WriteAllText(oldFile, "old");
        File.WriteAllText(newFile, "new");
        File.SetLastWriteTime(oldFile, new DateTime(2024, 1, 15, 18, 0, 0));
        File.SetLastWriteTime(newFile, new DateTime(2024, 1, 15, 20, 30, 0));
        SetupVariable("SERVER_PATH_PROFILES", tempDir);

        _sut.GetLatestRptFilePath(CreateGameServer(name: "Main"), "Server").Should().Be(newFile);
    }

    [Fact]
    public void GetLatestRptFilePath_ReturnsLatestFile_ForHc()
    {
        var tempDir = CreateTempDirectory();
        var hcProfileDir = Path.Combine(tempDir, "MainJarvis");
        Directory.CreateDirectory(hcProfileDir);
        SetupVariable("SERVER_HEADLESS_NAMES", "Jarvis");
        SetupVariable("SERVER_PATH_PROFILES", tempDir);

        var oldFile = Path.Combine(hcProfileDir, "arma3server_x64_2024-01-15_18-00-00.rpt");
        var newFile = Path.Combine(hcProfileDir, "arma3server_x64_2024-01-15_20-30-00.rpt");
        File.WriteAllText(oldFile, "old");
        File.WriteAllText(newFile, "new");
        File.SetLastWriteTime(oldFile, new DateTime(2024, 1, 15, 18, 0, 0));
        File.SetLastWriteTime(newFile, new DateTime(2024, 1, 15, 20, 30, 0));

        _sut.GetLatestRptFilePath(CreateGameServer(name: "Main", numberHeadlessClients: 1), "Jarvis").Should().Be(newFile);
    }

    [Fact]
    public void GetLatestRptFilePath_SortsByModificationTime_NotFilename()
    {
        var tempDir = CreateTempDirectory();
        var serverProfileDir = Path.Combine(tempDir, "Main");
        Directory.CreateDirectory(serverProfileDir);

        var fileA = Path.Combine(serverProfileDir, "aaa.rpt");
        var fileZ = Path.Combine(serverProfileDir, "zzz.rpt");
        File.WriteAllText(fileA, "content");
        File.WriteAllText(fileZ, "content");
        File.SetLastWriteTime(fileA, new DateTime(2024, 6, 1));
        File.SetLastWriteTime(fileZ, new DateTime(2024, 1, 1));
        SetupVariable("SERVER_PATH_PROFILES", tempDir);

        _sut.GetLatestRptFilePath(CreateGameServer(name: "Main"), "Server").Should().Be(fileA);
    }

    [Fact]
    public void GetLatestRptFilePath_ReturnsNull_WhenNoFilesExist()
    {
        var tempDir = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(tempDir, "Main"));
        SetupVariable("SERVER_PATH_PROFILES", tempDir);

        _sut.GetLatestRptFilePath(CreateGameServer(name: "Main"), "Server").Should().BeNull();
    }

    [Fact]
    public void GetLatestRptFilePath_ReturnsNull_WhenDirectoryNotFound()
    {
        SetupVariable("SERVER_PATH_PROFILES", CreateTempDirectory());

        _sut.GetLatestRptFilePath(CreateGameServer(name: "NonExistent"), "Server").Should().BeNull();
    }

    [Fact]
    public void GetLatestRptFilePath_ReturnsNull_WhenSourceIsInvalid()
    {
        SetupVariable("SERVER_PATH_PROFILES", CreateTempDirectory());

        _sut.GetLatestRptFilePath(CreateGameServer(name: "Main"), "../../etc").Should().BeNull();
    }

    [Fact]
    public void GetLatestRptFilePath_ReturnsNull_WhenSourceNotInConfiguredHcs()
    {
        SetupVariable("SERVER_HEADLESS_NAMES", "Jarvis");
        SetupVariable("SERVER_PATH_PROFILES", CreateTempDirectory());

        _sut.GetLatestRptFilePath(CreateGameServer(name: "Main", numberHeadlessClients: 1), "Ultron").Should().BeNull();
    }
}
