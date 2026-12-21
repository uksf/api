using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaMissions.Models;
using UKSF.Api.ArmaMissions.Services;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaMissions.Tests.Services;

public partial class HeadlessClientPatcherTests : IDisposable
{
    private readonly string _tempDir;
    private readonly Mock<IVariablesService> _variablesService = new();
    private readonly HeadlessClientPatcher _subject;

    public HeadlessClientPatcherTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"uksf_hcpatcher_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _subject = new HeadlessClientPatcher(_variablesService.Object);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, true);
        }
    }

    private MissionPatchContext CreateContext() => new() { FolderPath = _tempDir };

    private void SetServerNames(params string[] names)
    {
        _variablesService.Setup(x => x.GetVariable("SERVER_HEADLESS_NAMES"))
                         .Returns(new DomainVariableItem { Key = "SERVER_HEADLESS_NAMES", Item = string.Join(",", names) });
    }

    private void SetServerNamesEmpty()
    {
        _variablesService.Setup(x => x.GetVariable("SERVER_HEADLESS_NAMES")).Returns(new DomainVariableItem { Key = "SERVER_HEADLESS_NAMES", Item = "" });
    }

    private string WriteSqm(IEnumerable<string> lines)
    {
        var path = Path.Combine(_tempDir, "mission.sqm");
        File.WriteAllLines(path, lines);
        return path;
    }

    private string WriteFile(string relativePath, string content)
    {
        var path = Path.Combine(_tempDir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static IEnumerable<string> BuildSqm(IEnumerable<string> hcSlotNames)
    {
        yield return "version=54;";
        yield return "class Mission";
        yield return "{";
        yield return "class Entities";
        yield return "{";

        var slotNames = hcSlotNames.ToList();
        yield return $"items={slotNames.Count};";

        for (var i = 0; i < slotNames.Count; i++)
        {
            yield return $"class Item{i}";
            yield return "{";
            yield return "dataType=\"Object\";";
            yield return "side=\"West\";";
            yield return $"id={100 + i};";
            yield return "type=\"HeadlessClient_F\";";
            yield return $"name=\"{slotNames[i]}\";";
            yield return "isPlayable=1;";
            yield return "};";
        }

        yield return "};";
        yield return "};";
    }

    [Fact]
    public void Patch_NoSqmFile_NoOp()
    {
        SetServerNames("Jarvis", "Ultron", "Vision");
        var context = CreateContext();

        _subject.Patch(context);

        context.Reports.Should().BeEmpty();
    }

    [Fact]
    public void Patch_NoServerNames_NoOp()
    {
        SetServerNamesEmpty();
        var sqmPath = WriteSqm(BuildSqm(new[] { "HC1" }));
        var original = File.ReadAllText(sqmPath);
        var context = CreateContext();

        _subject.Patch(context);

        File.ReadAllText(sqmPath).Should().Be(original);
        context.Reports.Should().BeEmpty();
    }

    [Fact]
    public void Patch_NoHeadlessClientSlots_NoOp()
    {
        SetServerNames("Jarvis");
        var sqmPath = WriteSqm(
            new[]
            {
                "class Mission",
                "{",
                "class Entities",
                "{",
                "items=1;",
                "class Item0",
                "{",
                "dataType=\"Object\";",
                "type=\"B_Soldier_F\";",
                "name=\"Player1\";",
                "};",
                "};",
                "};"
            }
        );
        var original = File.ReadAllText(sqmPath);
        var context = CreateContext();

        _subject.Patch(context);

        File.ReadAllText(sqmPath).Should().Be(original);
        context.Reports.Should().BeEmpty();
    }

    [Fact]
    public void Patch_MatchingCount_RenamesAllSlots()
    {
        SetServerNames("Jarvis", "Ultron", "Vision");
        WriteSqm(BuildSqm(new[] { "HC1", "HC2", "HC3" }));
        var context = CreateContext();

        _subject.Patch(context);

        var sqmContent = File.ReadAllText(Path.Combine(_tempDir, "mission.sqm"));
        sqmContent.Should().Contain("name=\"Jarvis\";");
        sqmContent.Should().Contain("name=\"Ultron\";");
        sqmContent.Should().Contain("name=\"Vision\";");
        sqmContent.Should().NotContain("name=\"HC1\";");
        sqmContent.Should().NotContain("name=\"HC2\";");
        sqmContent.Should().NotContain("name=\"HC3\";");

        context.Reports.Should().ContainSingle(r => r.Title.Contains("rewritten") && !r.Error);
    }

    [Fact]
    public void Patch_NameAlreadyMatchesServerConfig_StillPatchesOthers()
    {
        SetServerNames("HC1", "Ultron");
        WriteSqm(BuildSqm(new[] { "HC1", "HC2" }));
        var context = CreateContext();

        _subject.Patch(context);

        var sqmContent = File.ReadAllText(Path.Combine(_tempDir, "mission.sqm"));
        sqmContent.Should().Contain("name=\"HC1\";");
        sqmContent.Should().Contain("name=\"Ultron\";");
        sqmContent.Should().NotContain("name=\"HC2\";");
    }

    [Fact]
    public void Patch_RewritesReferencesAcrossFiles()
    {
        SetServerNames("Jarvis");
        WriteSqm(BuildSqm(new[] { "HC1" }));

        WriteFile("scripts/server/show_fps.sqf", "if (!isNil \"HC1\") then {\n    if (!isNull HC1) then {\n        _sourcestr = \"HC1\";\n    };\n};\n");
        WriteFile("scripts/client/arsenal.sqf", "if (!(name _x in [\"HC1\", \"HC2\", \"HC3\"])) then { /* keep */ };\n");
        WriteFile("description.ext", "// HC1 is the headless client\nclass Header { gameType = COOP; };\n");
        WriteFile("config.cpp", "class CfgPatches { class HC1Things {}; };\n");

        var context = CreateContext();

        _subject.Patch(context);

        File.ReadAllText(Path.Combine(_tempDir, "scripts/server/show_fps.sqf"))
            .Should()
            .Contain("\"Jarvis\"")
            .And.Contain("isNull Jarvis")
            .And.NotContain("HC1");

        File.ReadAllText(Path.Combine(_tempDir, "scripts/client/arsenal.sqf")).Should().Contain("[\"Jarvis\", \"HC2\", \"HC3\"]");

        File.ReadAllText(Path.Combine(_tempDir, "description.ext")).Should().Contain("// HC1 is the headless client");

        File.ReadAllText(Path.Combine(_tempDir, "config.cpp")).Should().Contain("class HC1Things");
    }

    [Fact]
    public void Patch_WordBoundary_DoesNotTouchSubstringMatches()
    {
        SetServerNames("Jarvis");
        WriteSqm(BuildSqm(new[] { "HC1" }));

        const string content = "_HC1Variable = 1;\nHC1_marker = \"x\";\nHC1Squad setVariable [\"k\", 1];\nfoo_HC1 = HC1;\n";
        WriteFile("scripts/test.sqf", content);

        var context = CreateContext();

        _subject.Patch(context);

        var rewritten = File.ReadAllText(Path.Combine(_tempDir, "scripts/test.sqf"));
        rewritten.Should().Contain("_HC1Variable = 1;");
        rewritten.Should().Contain("HC1_marker = \"x\";");
        rewritten.Should().Contain("HC1Squad setVariable");
        rewritten.Should().Contain("foo_HC1 = Jarvis;");
    }

    [Fact]
    public void Patch_SkipsBinaryAndNonAllowlistedFiles()
    {
        SetServerNames("Jarvis");
        WriteSqm(BuildSqm(new[] { "HC1" }));

        var binaryPath = WriteFile("textures/picture.paa", "HC1 binary blob HC1");
        var pboPath = WriteFile("mission.pbo", "HC1");
        WriteFile("readme.txt", "HC1 should not be touched in txt");

        var context = CreateContext();

        _subject.Patch(context);

        File.ReadAllText(binaryPath).Should().Be("HC1 binary blob HC1");
        File.ReadAllText(pboPath).Should().Be("HC1");
        File.ReadAllText(Path.Combine(_tempDir, "readme.txt")).Should().Be("HC1 should not be touched in txt");
    }

    [Fact]
    public void Patch_QuotedStringWithExtraText_NotRewritten()
    {
        SetServerNames("Jarvis", "Ultron", "Vision");
        WriteSqm(BuildSqm(new[] { "HC1", "HC2", "HC3" }));

        const string content = "hint \"Merlin HC3 will be used for casevac\";\n_briefing = 'Merlin HC3 inbound';\n_x = \"UK3CB_BAF_Merlin_HC3_CSAR_DDPM\";\n";
        WriteFile("scripts/briefing.sqf", content);

        var context = CreateContext();

        _subject.Patch(context);

        var rewritten = File.ReadAllText(Path.Combine(_tempDir, "scripts/briefing.sqf"));
        rewritten.Should().Be(content);
    }
}
