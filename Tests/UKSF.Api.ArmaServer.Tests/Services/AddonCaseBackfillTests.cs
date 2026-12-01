using System;
using System.IO;
using System.Linq;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class AddonCaseBackfillTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"addon-backfill-{Guid.NewGuid():N}");
    private readonly Mock<IUksfLogger> _logger = new();
    private readonly AddonCaseBackfill _subject;

    public AddonCaseBackfillTests()
    {
        var variables = new Mock<IVariablesService>();
        var helpers = new Mock<IGameServerHelpers>();
        helpers.Setup(x => x.GetGameServerModsPaths(GameEnvironment.Release)).Returns(Path.Combine(_root, "release", "Repo"));
        helpers.Setup(x => x.GetGameServerModsPaths(GameEnvironment.Rc)).Returns(Path.Combine(_root, "rc", "Repo"));
        helpers.Setup(x => x.GetGameServerModsPaths(GameEnvironment.Development)).Returns(Path.Combine(_root, "missing", "Repo"));
        helpers.Setup(x => x.GetGameServerExtraModsPaths()).Returns([Path.Combine(_root, "extra")]);
        foreach (var (key, folder) in new[] { ("SERVER_PATH_RELEASE", "server"), ("SERVER_PATH_RC", "server"), ("SERVER_PATH_DEV", "server-dev") })
        {
            variables.Setup(x => x.GetVariable(key)).Returns(new DomainVariableItem { Key = key, Item = Path.Combine(_root, folder) });
        }

        _subject = new AddonCaseBackfill(variables.Object, helpers.Object, _logger.Object);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    [Fact]
    public void Run_lowercases_addons_in_every_repo_and_server_folder_and_warns_per_folder()
    {
        Write("rc/Repo/@Jbad/Addons/Jbad_Misc.pbo");
        Write("rc/Repo/@uksf/addons/uksf_loadOrder.pbo");
        Write("release/Repo/@uksf/addons/uksf_main.pbo");
        Write("server/@ocap/addons/OCAP_Main.pbo");
        Write("extra/@Clean/addons/clean.pbo");

        _subject.Run();

        Names("rc/Repo/@Jbad").Should().Equal("addons");
        Names("rc/Repo/@Jbad/addons").Should().Equal("jbad_misc.pbo");
        Names("rc/Repo/@uksf/addons").Should().Equal("uksf_loadorder.pbo");
        Names("server/@ocap/addons").Should().Equal("ocap_main.pbo");
        _logger.Verify(
            x => x.LogWarning(It.Is<string>(m => m.StartsWith("Lowercased 3 add-on names under") && m.Contains(Path.Combine(_root, "rc", "Repo")))),
            Times.Once
        );
        _logger.Verify(
            x => x.LogWarning(It.Is<string>(m => m.StartsWith("Lowercased 1 add-on names under") && m.Contains(Path.Combine(_root, "server")))),
            Times.Once
        );
        _logger.Verify(x => x.LogWarning(It.IsAny<string>()), Times.Exactly(2));
        _logger.Verify(x => x.LogError(It.IsAny<string>(), It.IsAny<Exception>()), Times.Never);
    }

    [Fact]
    public void Run_does_nothing_when_every_addon_is_already_lowercase()
    {
        Write("rc/Repo/@uksf/addons/uksf_main.pbo");

        _subject.Run();

        Names("rc/Repo/@uksf/addons").Should().Equal("uksf_main.pbo");
        _logger.VerifyNoOtherCalls();
    }

    private void Write(string relativePath)
    {
        var path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, relativePath);
    }

    private string[] Names(string relativePath)
    {
        return new DirectoryInfo(Path.Combine(_root, relativePath)).EnumerateFileSystemInfos().Select(x => x.Name).ToArray();
    }
}
