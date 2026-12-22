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
    [Fact]
    public void Patch_SingleQuotedExactMatch_Rewritten()
    {
        SetServerNames("Jarvis");
        WriteSqm(BuildSqm(new[] { "HC1" }));

        WriteFile("scripts/test.sqf", "_x = 'HC1';\n");

        var context = CreateContext();

        _subject.Patch(context);

        File.ReadAllText(Path.Combine(_tempDir, "scripts/test.sqf")).Should().Be("_x = 'Jarvis';\n");
    }

    [Fact]
    public void Patch_LineComment_NotRewritten()
    {
        SetServerNames("Jarvis");
        WriteSqm(BuildSqm(new[] { "HC1" }));

        WriteFile("scripts/notes.sqf", "// HC1 is the offload target\n_x = HC1;\n");

        var context = CreateContext();

        _subject.Patch(context);

        File.ReadAllText(Path.Combine(_tempDir, "scripts/notes.sqf")).Should().Be("// HC1 is the offload target\n_x = Jarvis;\n");
    }

    [Fact]
    public void Patch_BlockCommentSingleLine_NotRewritten()
    {
        SetServerNames("Jarvis");
        WriteSqm(BuildSqm(new[] { "HC1" }));

        WriteFile("scripts/notes.sqf", "_a = 1; /* HC1 reference */ _b = HC1;\n");

        var context = CreateContext();

        _subject.Patch(context);

        File.ReadAllText(Path.Combine(_tempDir, "scripts/notes.sqf")).Should().Be("_a = 1; /* HC1 reference */ _b = Jarvis;\n");
    }

    [Fact]
    public void Patch_BlockCommentMultiLine_NotRewritten()
    {
        SetServerNames("Jarvis");
        WriteSqm(BuildSqm(new[] { "HC1" }));

        WriteFile("scripts/notes.sqf", "/*\n  Merlin HC1 will be tasked\n  with casevac\n*/\n_x = HC1;\n");

        var context = CreateContext();

        _subject.Patch(context);

        File.ReadAllText(Path.Combine(_tempDir, "scripts/notes.sqf")).Should().Be("/*\n  Merlin HC1 will be tasked\n  with casevac\n*/\n_x = Jarvis;\n");
    }

    [Fact]
    public void Patch_TrailingLineCommentAfterCode_OnlyCodeRewritten()
    {
        SetServerNames("Jarvis", "Ultron", "Vision");
        WriteSqm(BuildSqm(new[] { "HC1", "HC2", "HC3" }));

        WriteFile("presets/blufor/3cbBAF_des.sqf", "[\"UK3CB_BAF_Merlin_HC3_32_DDPM\",300,0,175],   // Merlin HC3 32\n_x = HC1;\n");

        var context = CreateContext();

        _subject.Patch(context);

        var rewritten = File.ReadAllText(Path.Combine(_tempDir, "presets/blufor/3cbBAF_des.sqf"));
        rewritten.Should().Contain("UK3CB_BAF_Merlin_HC3_32_DDPM");
        rewritten.Should().Contain("// Merlin HC3 32");
        rewritten.Should().Contain("_x = Jarvis;");
    }

    [Fact]
    public void Patch_HelicopterClassnameInQuotedString_NotRewritten()
    {
        SetServerNames("Jarvis", "Ultron", "Vision");
        WriteSqm(BuildSqm(new[] { "HC1", "HC2", "HC3" }));

        WriteFile("presets/blufor/3cbBAF_des.sqf", "[\"UK3CB_BAF_Merlin_HC3_32_DDPM\",300,0,175],\n[\"UK3CB_BAF_Merlin_HC3_CSAR_DDPM\",300,80,175],\n");

        var context = CreateContext();

        _subject.Patch(context);

        var rewritten = File.ReadAllText(Path.Combine(_tempDir, "presets/blufor/3cbBAF_des.sqf"));
        rewritten.Should().Contain("UK3CB_BAF_Merlin_HC3_32_DDPM");
        rewritten.Should().Contain("UK3CB_BAF_Merlin_HC3_CSAR_DDPM");
    }

    [Fact]
    public void Patch_ExcessHcs_DropsExtras_RenumbersItems()
    {
        SetServerNames("Jarvis", "Ultron");
        WriteSqm(BuildSqm(new[] { "HC1", "HC2", "HC3", "HC4" }));
        var context = CreateContext();

        _subject.Patch(context);

        var sqm = File.ReadAllText(Path.Combine(_tempDir, "mission.sqm"));
        sqm.Should().Contain("items=2;");
        sqm.Should().Contain("class Item0");
        sqm.Should().Contain("class Item1");
        sqm.Should().NotContain("class Item2");
        sqm.Should().NotContain("class Item3");
        sqm.Should().Contain("name=\"Jarvis\";");
        sqm.Should().Contain("name=\"Ultron\";");
        sqm.Should().NotContain("name=\"HC3\";");
        sqm.Should().NotContain("name=\"HC4\";");

        context.Reports.Should().Contain(r => r.Title.Contains("Excess headless client slots dropped") && r.Detail.Contains("HC3") && r.Detail.Contains("HC4"));
    }

    [Fact]
    public void Patch_AllSlotsDropped_WhenServerHasFewerThanOne()
    {
        SetServerNames("Jarvis");
        WriteSqm(BuildSqm(new[] { "HC1", "HC2" }));
        var context = CreateContext();

        _subject.Patch(context);

        var sqm = File.ReadAllText(Path.Combine(_tempDir, "mission.sqm"));
        sqm.Should().Contain("items=1;");
        sqm.Should().Contain("class Item0");
        sqm.Should().NotContain("class Item1");
        sqm.Should().Contain("name=\"Jarvis\";");
        sqm.Should().NotContain("name=\"HC2\";");
    }

    [Fact]
    public void Patch_DedupesIdenticalLinesWithinFile()
    {
        SetServerNames("Jarvis");
        WriteSqm(BuildSqm(new[] { "HC1" }));

        var line = "_x = HC1;";
        WriteFile("scripts/loop.sqf", string.Join("\n", Enumerable.Repeat(line, 5)));

        var context = CreateContext();

        _subject.Patch(context);

        var report = context.Reports.Single(r => r.Title.Contains("rewritten"));
        report.Detail.Should().Contain("(6 occurrences)");
        var loopSampleCount = report.Detail.Split('\n').Count(l => l.Trim().StartsWith("scripts/loop.sqf:"));
        loopSampleCount.Should().Be(1);
    }

    [Fact]
    public void Patch_CapsSamplesAtTwenty()
    {
        SetServerNames("Jarvis");
        WriteSqm(BuildSqm(new[] { "HC1" }));

        var lines = Enumerable.Range(1, 30).Select(i => $"_v{i} = HC1;").ToArray();
        WriteFile("scripts/many.sqf", string.Join("\n", lines));

        var context = CreateContext();

        _subject.Patch(context);

        var report = context.Reports.Single(r => r.Title.Contains("rewritten"));
        report.Detail.Should().Contain("...and 11 more");
        var totalSampleLines = report.Detail.Split('\n').Count(l => l.Trim().StartsWith("scripts/many.sqf:") || l.Trim().StartsWith("mission.sqm:"));
        totalSampleLines.Should().Be(20);
    }

    [Fact]
    public void Patch_LogicDataTypeHeadlessClient_StillDetected()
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
                "dataType=\"Logic\";",
                "id=99;",
                "type=\"HeadlessClient_F\";",
                "name=\"HC1\";",
                "isPlayable=1;",
                "};",
                "};",
                "};"
            }
        );

        var context = CreateContext();

        _subject.Patch(context);

        var sqm = File.ReadAllText(sqmPath);
        sqm.Should().Contain("name=\"Jarvis\";");
        sqm.Should().NotContain("name=\"HC1\";");
    }

    [Fact]
    public void Patch_GroupNestedHeadlessClient_RenamedAndRefsRewritten()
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
                "dataType=\"Group\";",
                "side=\"West\";",
                "id=10;",
                "class Entities",
                "{",
                "items=1;",
                "class Item0",
                "{",
                "dataType=\"Object\";",
                "id=11;",
                "type=\"HeadlessClient_F\";",
                "name=\"HC1\";",
                "isPlayable=1;",
                "};",
                "};",
                "};",
                "};",
                "};"
            }
        );

        WriteFile("scripts/test.sqf", "if (!isNull HC1) then { _x = HC1; };\n");

        var context = CreateContext();

        _subject.Patch(context);

        var sqm = File.ReadAllText(sqmPath);
        sqm.Should().Contain("name=\"Jarvis\";");
        sqm.Should().NotContain("name=\"HC1\";");

        File.ReadAllText(Path.Combine(_tempDir, "scripts/test.sqf")).Should().Contain("isNull Jarvis").And.Contain("_x = Jarvis;");
    }
}
