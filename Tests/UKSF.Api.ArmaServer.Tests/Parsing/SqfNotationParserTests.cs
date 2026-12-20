using System;
using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Parsing;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Parsing;

public partial class SqfNotationParserTests
{
    [Fact]
    public void Parse_EmptyString_ReturnsEmptyString()
    {
        SqfNotationParser.Parse("\"\"").Should().Be(string.Empty);
    }

    [Fact]
    public void Parse_SimpleString_ReturnsContent()
    {
        SqfNotationParser.Parse("\"hello\"").Should().Be("hello");
    }

    [Fact]
    public void Parse_StringWithDoubledQuote_CollapsesToSingleQuote()
    {
        SqfNotationParser.Parse("\"he said \"\"yes\"\"\"").Should().Be("he said \"yes\"");
    }

    [Fact]
    public void Parse_StringOnlyDoubledQuote_ReturnsSingleQuote()
    {
        SqfNotationParser.Parse("\"\"\"\"").Should().Be("\"");
    }

    [Fact]
    public void Parse_StringWithLiteralBackslash_PreservesBackslash()
    {
        SqfNotationParser.Parse("\"path\\to\\file\"").Should().Be("path\\to\\file");
    }

    [Fact]
    public void Parse_StringOnlyBackslash_PreservesIt()
    {
        SqfNotationParser.Parse("\"\\\"").Should().Be("\\");
    }

    [Fact]
    public void Parse_StringWithLiteralNewline_PreservesIt()
    {
        SqfNotationParser.Parse("\"hi\nbye\"").Should().Be("hi\nbye");
    }

    [Fact]
    public void Parse_StringWithLiteralTab_PreservesIt()
    {
        SqfNotationParser.Parse("\"a\tb\"").Should().Be("a\tb");
    }

    [Fact]
    public void Parse_StringWithUnicode_PreservesIt()
    {
        SqfNotationParser.Parse("\"café\"").Should().Be("café");
    }

    [Fact]
    public void Parse_StringWithBrackets_PreservesContent()
    {
        SqfNotationParser.Parse("\"[a,b,c]\"").Should().Be("[a,b,c]");
    }

    [Fact]
    public void Parse_IntegerZero_ReturnsLong()
    {
        SqfNotationParser.Parse("0").Should().Be(0L);
    }

    [Fact]
    public void Parse_PositiveInteger_ReturnsLong()
    {
        SqfNotationParser.Parse("42").Should().Be(42L);
    }

    [Fact]
    public void Parse_NegativeInteger_ReturnsLong()
    {
        SqfNotationParser.Parse("-42").Should().Be(-42L);
    }

    [Fact]
    public void Parse_Float_ReturnsDouble()
    {
        SqfNotationParser.Parse("3.14159").Should().Be(3.14159);
    }

    [Fact]
    public void Parse_NegativeFloat_ReturnsDouble()
    {
        SqfNotationParser.Parse("-3.14159").Should().Be(-3.14159);
    }

    [Fact]
    public void Parse_TinyFloat_ReturnsDouble()
    {
        SqfNotationParser.Parse("0.0001").Should().Be(0.0001);
    }

    [Fact]
    public void Parse_ScientificNotation_ReturnsDouble()
    {
        var result = SqfNotationParser.Parse("1.23457e+09");
        result.Should().BeOfType<double>();
        ((double)result).Should().BeApproximately(1.23457e+9, 1.0);
    }

    [Fact]
    public void Parse_ScientificNoFraction_ReturnsDouble()
    {
        SqfNotationParser.Parse("1e+10").Should().Be(1e+10);
    }

    [Fact]
    public void Parse_ScientificNegative_ReturnsDouble()
    {
        SqfNotationParser.Parse("-1e+10").Should().Be(-1e+10);
    }

    [Fact]
    public void Parse_True_ReturnsBool()
    {
        SqfNotationParser.Parse("true").Should().Be(true);
    }

    [Fact]
    public void Parse_False_ReturnsBool()
    {
        SqfNotationParser.Parse("false").Should().Be(false);
    }

    [Fact]
    public void Parse_Any_ReturnsNull()
    {
        SqfNotationParser.Parse("any").Should().BeNull();
    }

    [Fact]
    public void Parse_EmptyArray_ReturnsEmptyList()
    {
        SqfNotationParser.Parse("[]").Should().BeEquivalentTo(new List<object>());
    }

    [Fact]
    public void Parse_SingletonArray_ReturnsList()
    {
        SqfNotationParser.Parse("[1]").Should().BeEquivalentTo(new List<object> { 1L });
    }

    [Fact]
    public void Parse_MixedTypeArray_ReturnsList()
    {
        var result = SqfNotationParser.Parse("[1,\"a\",true,[2,3]]");
        result.Should()
        .BeEquivalentTo(
            new List<object>
            {
                1L,
                "a",
                true,
                new List<object> { 2L, 3L }
            }
        );
    }

    [Fact]
    public void Parse_NestedArray_ReturnsNestedList()
    {
        var result = SqfNotationParser.Parse("[[1,2],[3,4],[5,6]]");
        result.Should()
        .BeEquivalentTo(
            new List<object>
            {
                new List<object> { 1L, 2L },
                new List<object> { 3L, 4L },
                new List<object> { 5L, 6L }
            }
        );
    }

    [Fact]
    public void Parse_ArrayWithNil_ReturnsListWithNull()
    {
        SqfNotationParser.Parse("[1,any,2]")
        .Should()
        .BeEquivalentTo(
            new List<object>
            {
                1L,
                null,
                2L
            }
        );
    }

    [Fact]
    public void Parse_ArrayWithEmptyString_ReturnsListWithEmpty()
    {
        SqfNotationParser.Parse("[\"\"]").Should().BeEquivalentTo(new List<object> { string.Empty });
    }

    [Fact]
    public void Parse_PairListShape_ReturnsListOfPairs()
    {
        var result = SqfNotationParser.Parse("[[\"a\",1],[\"b\",\"two\"],[\"c\",true]]");
        result.Should()
        .BeEquivalentTo(
            new List<object>
            {
                new List<object> { "a", 1L },
                new List<object> { "b", "two" },
                new List<object> { "c", true }
            }
        );
    }

    [Fact]
    public void Parse_NestedHashmapShape_ReturnsListOfNestedPairs()
    {
        var result = SqfNotationParser.Parse("[[\"outer\",[[\"inner\",[1,2,3]]]]]");
        result.Should()
        .BeEquivalentTo(
            new List<object>
            {
                new List<object>
                {
                    "outer",
                    new List<object>
                    {
                        new List<object>
                        {
                            "inner",
                            new List<object>
                            {
                                1L,
                                2L,
                                3L
                            }
                        }
                    }
                }
            }
        );
    }

    [Fact]
    public void Parse_HashmapWithSpecialCharsInKeysAndValues_ReturnsCorrectStrings()
    {
        var input = "[[\"hasquote\",\"a\"\"b\"],[\"hasbackslash\",\"a\\b\"],[\"empty\",\"\"],[\"key with spaces\",\"val\"],[\"key\"\"with\"\"quote\",\"val\"]]";
        var result = SqfNotationParser.Parse(input);
        result.Should()
        .BeEquivalentTo(
            new List<object>
            {
                new List<object> { "hasquote", "a\"b" },
                new List<object> { "hasbackslash", "a\\b" },
                new List<object> { "empty", "" },
                new List<object> { "key with spaces", "val" },
                new List<object> { "key\"with\"quote", "val" }
            }
        );
    }
}
