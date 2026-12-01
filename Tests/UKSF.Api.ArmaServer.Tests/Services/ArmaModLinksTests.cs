using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    [Fact]
    public void LaunchPath_OnLinux_LowercasesAddonsBeforeLaunch()
    {
        WriteAddon(_server, "@JBad", "Addons", "Afghan_Houses.pbo");

        ArmaModLinks.LaunchPath(_server, Path.Combine(_server, "@JBad"), false).Should().Be("@JBad");

        Names(Path.Combine(_server, "@JBad")).Should().Equal("addons");
        Names(Path.Combine(_server, "@JBad", "addons")).Should().Equal("afghan_houses.pbo");
    }

    [Fact]
    public void LaunchPath_OnWindows_LeavesAddonCaseAlone()
    {
        WriteAddon(_server, "@JBad", "Addons", "Afghan_Houses.pbo");

        ArmaModLinks.LaunchPath(_server, Path.Combine(_server, "@JBad"), true);

        Names(Path.Combine(_server, "@JBad")).Should().Equal("Addons");
        Names(Path.Combine(_server, "@JBad", "Addons")).Should().Equal("Afghan_Houses.pbo");
    }

    [Fact]
    public void FormatMods_OnLinux_LowercasesModsGivenRelativeToServer()
    {
        WriteAddon(_server, "@ocap", "addons", "OCAP_Main.pbo");
        GameServerMod[] mods =
        [
            new()
            {
                Name = "@ocap",
                Path = Path.Combine(_server, "@ocap"),
                PathRelativeToServerExecutable = "@ocap"
            }
        ];

        ArmaModLinks.FormatMods(mods, () => _server, false).Should().Be("@ocap;");

        Names(Path.Combine(_server, "@ocap", "addons")).Should().Equal("ocap_main.pbo");
    }

    [Fact]
    public void FormatServerMods_OnLinux_LowercasesAndJoinsNames()
    {
        WriteAddon(_server, "@KAT", "Addons", "KAT_Main.pbo");
        GameServerMod[] mods = [new() { Name = "@KAT", Path = Path.Combine(_server, "@KAT") }];

        ArmaModLinks.FormatServerMods(mods, false).Should().Be("@KAT;");

        Names(Path.Combine(_server, "@KAT", "addons")).Should().Equal("kat_main.pbo");
    }

    [Fact]
    public void FormatServerMods_Empty_ReturnsEmpty()
    {
        ArmaModLinks.FormatServerMods([], false).Should().BeEmpty();
    }

    private static void WriteAddon(string root, string mod, string addons, string file)
    {
        Directory.CreateDirectory(Path.Combine(root, mod, addons));
        File.WriteAllText(Path.Combine(root, mod, addons, file), "pbo");
    }

    [Fact]
    public void LaunchPath_OnLinux_WarnsWhenItHasToLowercaseAddons()
    {
        Directory.CreateDirectory(Path.Combine(_server, "@ocap", "Addons"));
        File.WriteAllText(Path.Combine(_server, "@ocap", "Addons", "OCAP_Main.pbo"), "pbo");
        List<string> warnings = [];

        ArmaModLinks.LaunchPath(_server, Path.Combine(_server, "@ocap"), false, warnings.Add);

        warnings.Should().ContainSingle().Which.Should().Contain("@ocap").And.Contain("ocap_main.pbo");
    }

    [Fact]
    public void LaunchPath_OnLinux_DoesNotWarnWhenAddonsAreAlreadyLowercase()
    {
        Directory.CreateDirectory(Path.Combine(_server, "@ocap", "addons"));
        File.WriteAllText(Path.Combine(_server, "@ocap", "addons", "ocap_main.pbo"), "pbo");
        List<string> warnings = [];

        ArmaModLinks.LaunchPath(_server, Path.Combine(_server, "@ocap"), false, warnings.Add);

        warnings.Should().BeEmpty();
    }

    private static string[] Names(string directory)
    {
        return Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName).ToArray();
    }
}
