using System;
using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Parsing;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Parsing;

public partial class SqfNotationParserTests
{
    [Fact]
    public void Parse_WithLeadingAndTrailingWhitespace_Tolerated()
    {
        SqfNotationParser.Parse("  [1,2]  ").Should().BeEquivalentTo(new List<object> { 1L, 2L });
    }

    [Fact]
    public void Parse_WithWhitespaceAroundCommas_Tolerated()
    {
        SqfNotationParser.Parse("[1 , 2 , 3]")
        .Should()
        .BeEquivalentTo(
            new List<object>
            {
                1L,
                2L,
                3L
            }
        );
    }

    [Fact]
    public void Parse_RealObjectSample_ParsesAllFields()
    {
        var input = "[[\"id\",\"fake_obj_1\"],[\"type\",\"Land_PortableLight_F\"],[\"position\",[11000,3700,21]],[\"damage\",0.123456],[\"customName\",\"\"]]";
        var result = SqfNotationParser.Parse(input);
        result.Should().BeOfType<List<object>>();
        var list = (List<object>)result;
        list.Should().HaveCount(5);
        list[0].Should().BeEquivalentTo(new List<object> { "id", "fake_obj_1" });
        list[2]
        .Should()
        .BeEquivalentTo(
            new List<object>
            {
                "position",
                new List<object>
                {
                    11000L,
                    3700L,
                    21L
                }
            }
        );
        list[3].Should().BeEquivalentTo(new List<object> { "damage", 0.123456 });
        list[4].Should().BeEquivalentTo(new List<object> { "customName", "" });
    }

    [Fact]
    public void Parse_UnterminatedString_Throws()
    {
        Action action = () => SqfNotationParser.Parse("\"hello");
        action.Should().Throw<FormatException>();
    }

    [Fact]
    public void Parse_UnterminatedArray_Throws()
    {
        Action action = () => SqfNotationParser.Parse("[1,2");
        action.Should().Throw<FormatException>();
    }

    [Fact]
    public void Parse_TrailingContent_Throws()
    {
        Action action = () => SqfNotationParser.Parse("42 garbage");
        action.Should().Throw<FormatException>();
    }

    [Fact]
    public void Parse_BadKeyword_Throws()
    {
        Action action = () => SqfNotationParser.Parse("trueeee");
        action.Should().Throw<FormatException>();
    }

    [Fact]
    public void Parse_InvalidNumber_Throws()
    {
        Action action = () => SqfNotationParser.Parse("-");
        action.Should().Throw<FormatException>();
    }

    [Fact]
    public void ParseAndNormalize_PairListWithStringKeys_ReturnsDictionary()
    {
        var result = SqfNotationParser.ParseAndNormalize("[[\"a\",1],[\"b\",2]]");
        result.Should().BeOfType<Dictionary<string, object>>();
        var dict = (Dictionary<string, object>)result;
        dict.Should().ContainKey("a").WhoseValue.Should().Be(1L);
        dict.Should().ContainKey("b").WhoseValue.Should().Be(2L);
    }

    [Fact]
    public void ParseAndNormalize_NestedHashmaps_RecursivelyConverts()
    {
        var input = "[[\"outer\",[[\"inner\",[1,2,3]]]]]";
        var result = SqfNotationParser.ParseAndNormalize(input);
        result.Should().BeOfType<Dictionary<string, object>>();
        var outerDict = (Dictionary<string, object>)result;
        outerDict["outer"].Should().BeOfType<Dictionary<string, object>>();
        var innerDict = (Dictionary<string, object>)outerDict["outer"];
        innerDict["inner"]
        .Should()
        .BeEquivalentTo(
            new List<object>
            {
                1L,
                2L,
                3L
            }
        );
    }

    [Fact]
    public void ParseAndNormalize_PositionalTwoElementArrayWithNonStringFirst_StaysAsList()
    {
        var input = "[[[\"AK\",\"M16\"],[30,30]]]";
        var result = SqfNotationParser.ParseAndNormalize(input);
        result.Should().BeOfType<List<object>>();
        var outer = (List<object>)result;
        outer.Should().HaveCount(1);
        outer[0].Should().BeOfType<List<object>>();
    }

    [Fact]
    public void ParseAndNormalize_PairListWithRepeatedName_KeepsEveryPair()
    {
        var result = SqfNotationParser.ParseAndNormalize("""[["PylonRack_1Rnd_LG_scalpel",1],["PylonRack_1Rnd_LG_scalpel",0]]""");

        result.Should()
              .BeEquivalentTo(
                  new List<object> { new List<object> { "PylonRack_1Rnd_LG_scalpel", 1L }, new List<object> { "PylonRack_1Rnd_LG_scalpel", 0L } },
                  options => options.WithStrictOrdering()
              );
    }

    [Fact]
    public void ParseAndNormalize_EmptyArray_StaysAsEmptyList()
    {
        SqfNotationParser.ParseAndNormalize("[]").Should().BeEquivalentTo(new List<object>());
    }

    [Fact]
    public void ParseAndNormalize_AceFortify_StaysAsList()
    {
        var input = "[false,\"west\"]";
        SqfNotationParser.ParseAndNormalize(input).Should().BeEquivalentTo(new List<object> { false, "west" });
    }

    [Fact]
    public void ParseAndNormalize_PlayerHashmapMap_ProducesNestedDicts()
    {
        var input = "[[\"7656119800\",[[\"position\",[1,2,3]],[\"damage\",0]]]]";
        var result = SqfNotationParser.ParseAndNormalize(input);
        result.Should().BeOfType<Dictionary<string, object>>();
        var outer = (Dictionary<string, object>)result;
        outer.Should().ContainKey("7656119800");
        outer["7656119800"].Should().BeOfType<Dictionary<string, object>>();
        var inner = (Dictionary<string, object>)outer["7656119800"];
        inner["position"]
        .Should()
        .BeEquivalentTo(
            new List<object>
            {
                1L,
                2L,
                3L
            }
        );
        inner["damage"].Should().Be(0L);
    }

    [Fact]
    public void ParseAndNormalize_AceCargo_StaysAsListOfFourTuples()
    {
        var input = "[[\"UK3CB_BAF_556_30Rnd\",[],[],\"\"]]";
        var result = SqfNotationParser.ParseAndNormalize(input);
        result.Should().BeOfType<List<object>>();
        var outer = (List<object>)result;
        outer.Should().HaveCount(1);
        outer[0].Should().BeOfType<List<object>>();
        ((List<object>)outer[0]).Should().HaveCount(4);
    }

    [Fact]
    public void Parse_RealMagazinesAllTurrets_HeliAttack_Parses()
    {
        var input =
            "[[\"240Rnd_CMFlare_Chaff_Magazine\",[-1],240,1.00001e+07,2],[\"ACE_500Rnd_20mm_shells_Comanche\",[0],500,1.00001e+07,2],[\"4Rnd_AAA_missiles\",[0],4,1.00001e+07,2],[\"24Rnd_PG_missiles\",[0],24,1.00001e+07,2],[\"Laserbatteries\",[0],1,1.00001e+07,2]]";
        SqfNotationParser.Parse(input).Should().BeOfType<List<object>>();
    }

    [Fact]
    public void Parse_RealMagazinesAllTurrets_Tank_Parses()
    {
        var input =
            "[[\"24Rnd_120mm_APFSDS_shells_Tracer_Red\",[0],24,1.00001e+07,2],[\"12Rnd_120mm_HE_shells_Tracer_Red\",[0],12,1.00001e+07,2],[\"SmokeLauncherMag\",[0,0],2,1.00002e+07,2]]";
        SqfNotationParser.Parse(input).Should().BeOfType<List<object>>();
    }

    [Fact]
    public void Parse_UnquotedSideWest_CoercesToLowercaseString()
    {
        SqfNotationParser.Parse("WEST").Should().Be("west");
    }

    [Fact]
    public void Parse_UnquotedSideInArray_CoercesToLowercaseString()
    {
        SqfNotationParser.Parse("[false,WEST]").Should().BeEquivalentTo(new List<object> { false, "west" });
    }

    [Fact]
    public void Parse_AllUnquotedSideKeywords_Coerce()
    {
        SqfNotationParser.Parse("EAST").Should().Be("east");
        SqfNotationParser.Parse("GUER").Should().Be("guer");
        SqfNotationParser.Parse("CIV").Should().Be("civ");
        SqfNotationParser.Parse("ENEMY").Should().Be("enemy");
        SqfNotationParser.Parse("FRIENDLY").Should().Be("friendly");
        SqfNotationParser.Parse("UNKNOWN").Should().Be("unknown");
        SqfNotationParser.Parse("EMPTY").Should().Be("empty");
        SqfNotationParser.Parse("LOGIC").Should().Be("logic");
    }

    [Fact]
    public void Parse_UnknownUppercaseToken_Throws()
    {
        Action a = () => SqfNotationParser.Parse("FOOBAR");
        a.Should().Throw<FormatException>();
    }

    [Fact]
    public void Parse_EveryTruncationOfAnEvent_ThrowsFormatException()
    {
        const string Event = "[\"a\",[[\"k\",[]],[\"n\",-1.5e+2],[\"b\",true]]]";

        for (var length = 0; length < Event.Length; length++)
        {
            var truncated = Event[..length];
            var action = () => SqfNotationParser.Parse(truncated);
            action.Should().Throw<FormatException>($"'{truncated}' is cut short");
        }
    }
}
