using System;
using System.IO;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class LinuxOnlyFactAttribute : FactAttribute
{
    public LinuxOnlyFactAttribute()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip = "Creates POSIX directory symlinks";
        }
    }
}

public class ArmaModLinksTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
    private readonly string _server;
    private readonly string _repo;

    public ArmaModLinksTests()
    {
        _server = Path.Combine(_root, "arma", "release");
        _repo = Path.Combine(_root, "modpack", "release", "Repo");
        Directory.CreateDirectory(_server);
        Directory.CreateDirectory(Path.Combine(_repo, "@CBA_A3", "addons"));
        File.WriteAllText(Path.Combine(_repo, "@CBA_A3", "addons", "cba_main.pbo"), "pbo");
    }

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    [Fact]
    public void LaunchPath_OnWindows_ReturnsPathUnchanged()
    {
        var mod = Path.Combine(_repo, "@CBA_A3");

        ArmaModLinks.LaunchPath(_server, mod, true).Should().Be(mod);
        Directory.Exists(Path.Combine(_server, ArmaModLinks.LinksFolder)).Should().BeFalse();
    }

    [Fact]
    public void LaunchPath_OnLinux_ModInsideServerDirectory_ReturnsRelativePath()
    {
        Directory.CreateDirectory(Path.Combine(_server, "@ocap"));

        ArmaModLinks.LaunchPath(_server, Path.Combine(_server, "@ocap"), false).Should().Be("@ocap");
        Directory.Exists(Path.Combine(_server, ArmaModLinks.LinksFolder)).Should().BeFalse();
    }

    [LinuxOnlyFact]
    public void LaunchPath_OnLinux_ModOutsideServerDirectory_LinksParentUnderServer()
    {
        var result = ArmaModLinks.LaunchPath(_server, Path.Combine(_repo, "@CBA_A3"), false);

        result.Should().MatchRegex("^modlinks/[0-9a-f]{12}/@CBA_A3$");
        new DirectoryInfo(Path.Combine(_server, Path.GetDirectoryName(result)!)).LinkTarget.Should().Be(_repo);
        File.ReadAllText(Path.Combine(_server, result, "addons", "cba_main.pbo")).Should().Be("pbo");
    }

    [LinuxOnlyFact]
    public void LaunchPath_OnLinux_SameParent_ReusesLink_AndRepointsStaleLink()
    {
        var first = ArmaModLinks.LaunchPath(_server, Path.Combine(_repo, "@CBA_A3"), false);
        var link = Path.Combine(_server, Path.GetDirectoryName(first)!);
        Directory.Delete(link);
        Directory.CreateSymbolicLink(link, _root);

        var second = ArmaModLinks.LaunchPath(_server, Path.Combine(_repo, "@CBA_A3") + "/", false);

        second.Should().Be(first);
        new DirectoryInfo(link).LinkTarget.Should().Be(_repo);
    }

    [Fact]
    public void FormatMods_Empty_ReturnsEmpty_WithoutResolvingServerDirectory()
    {
        ArmaModLinks.FormatMods([], () => throw new InvalidOperationException(), false).Should().BeEmpty();
    }

    [Fact]
    public void FormatMods_OnWindows_JoinsRelativeOrAbsolutePaths()
    {
        GameServerMod[] mods =
        [
            new()
            {
                Name = "@ocap",
                Path = "C:/Server/Arma/@ocap",
                PathRelativeToServerExecutable = "@ocap"
            },
            new() { Name = "@CBA_A3", Path = "D:/Modpack/Release/Repo/@CBA_A3" }
        ];

        ArmaModLinks.FormatMods(mods, () => throw new InvalidOperationException(), true).Should().Be("@ocap;D:/Modpack/Release/Repo/@CBA_A3;");
    }

    [LinuxOnlyFact]
    public void FormatMods_OnLinux_LinksModsOutsideServerDirectory()
    {
        GameServerMod[] mods = [new() { Name = "@CBA_A3", Path = Path.Combine(_repo, "@CBA_A3") }];

        ArmaModLinks.FormatMods(mods, () => _server, false).Should().MatchRegex("^modlinks/[0-9a-f]{12}/@CBA_A3;$");
    }
}
