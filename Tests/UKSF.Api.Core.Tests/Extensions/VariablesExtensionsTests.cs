using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Models.Domain;
using Xunit;

namespace UKSF.Api.Core.Tests.Extensions;

public class VariablesExtensionsTests
{
    [Fact]
    public void AsArray_Should_Return_Split_Trimmed_Items()
    {
        DomainVariableItem variableItem = new() { Key = "Test", Item = "item1,item2, item3" };

        var subject = variableItem.AsArray();

        subject.Should().Equal("item1", "item2", "item3");
    }

    [Fact]
    public void AsArray_Should_Apply_Predicate()
    {
        DomainVariableItem variableItem = new() { Key = "Test", Item = "\"item1\",item2" };

        var subject = variableItem.AsArray(x => x.RemoveQuotes());

        subject.Should().Equal("item1", "item2");
    }

    [Fact]
    public void AsBool_Should_Return_Value()
    {
        DomainVariableItem variableItem = new() { Key = "Test", Item = true };

        variableItem.AsBool().Should().BeTrue();
    }

    [Fact]
    public void AsDouble_Should_Return_Value()
    {
        DomainVariableItem variableItem = new() { Key = "Test", Item = 1.5 };

        variableItem.AsDouble().Should().Be(1.5);
    }

    [Fact]
    public void AsDoublesArray_Should_Parse_Values()
    {
        DomainVariableItem variableItem = new() { Key = "Test", Item = "1.5,1.67845567657, -0.000000456" };

        var subject = variableItem.AsDoublesArray().ToList();

        subject.Should().Equal(1.5, 1.67845567657, -0.000000456);
    }

    [Fact]
    public void AsEnumerable_Should_Return_Items()
    {
        DomainVariableItem variableItem = new() { Key = "Test", Item = "item1,item2, item3" };

        var subject = variableItem.AsEnumerable();

        subject.Should().BeAssignableTo<IEnumerable<string>>();
        subject.ToList().Should().Equal("item1", "item2", "item3");
    }

    [Fact]
    public void AsString_Should_Return_Value()
    {
        DomainVariableItem variableItem = new() { Key = "Test", Item = "Value" };

        variableItem.AsString().Should().Be("Value");
    }

    [Fact]
    public void AsUlong_Should_Return_Value()
    {
        DomainVariableItem variableItem = new() { Key = "Test", Item = ulong.MaxValue };

        variableItem.AsUlong().Should().Be(ulong.MaxValue);
    }

    [Fact]
    public void AsBool_Should_Throw_When_Invalid()
    {
        DomainVariableItem variableItem = new() { Key = "Test", Item = "wontwork" };

        Action act = () => variableItem.AsBool();

        act.Should().Throw<InvalidCastException>();
    }

    [Fact]
    public void AsDouble_Should_Throw_When_Invalid()
    {
        DomainVariableItem variableItem = new() { Key = "Test", Item = "wontwork" };

        Action act = () => variableItem.AsDouble();

        act.Should().Throw<InvalidCastException>();
    }

    [Fact]
    public void AsUlong_Should_Throw_When_Invalid()
    {
        DomainVariableItem variableItem = new() { Key = "Test", Item = "wontwork" };

        Action act = () => variableItem.AsUlong();

        act.Should().Throw<InvalidCastException>();
    }

    [Fact]
    public void AssertHasItem_Should_Throw_When_Item_Is_Null()
    {
        DomainVariableItem variableItem = new() { Key = "Test" };

        Action act = () => variableItem.AssertHasItem();

        act.Should().Throw<Exception>();
    }

    [Fact]
    public void AsArray_Should_Throw_When_Item_Is_Null()
    {
        var variable = new DomainVariableItem { Key = "SOME_KEY", Item = null };

        var act = () => variable.AsArray();

        act.Should().Throw<Exception>().WithMessage("Variable SOME_KEY has no item");
    }

    [Fact]
    public void AsBoolWithDefault_Should_Return_The_Given_Default_When_Item_Is_Null()
    {
        var variable = new DomainVariableItem { Key = "SOME_KEY", Item = null };

        variable.AsBoolWithDefault(true).Should().BeTrue();
        variable.AsBoolWithDefault(false).Should().BeFalse();
    }

    [Fact]
    public void AsBoolWithDefault_Should_Return_The_Item_When_Set()
    {
        var variable = new DomainVariableItem { Key = "SOME_KEY", Item = "false" };

        variable.AsBoolWithDefault(true).Should().BeFalse();
    }

    [Fact]
    public void AsUlongWithDefault_Should_Return_Default_When_Unset_Or_Unparsable()
    {
        new DomainVariableItem { Key = "SOME_KEY", Item = null }.AsUlongWithDefault(42).Should().Be(42);
        new DomainVariableItem { Key = "SOME_KEY", Item = "nonsense" }.AsUlongWithDefault(42).Should().Be(42);
        new DomainVariableItem { Key = "SOME_KEY", Item = "707615025380065400" }.AsUlongWithDefault(42).Should().Be(707615025380065400);
    }

    [Fact]
    public void AsStringWithDefault_Should_Return_Default_When_Item_Is_Null()
    {
        var variable = new DomainVariableItem { Key = "SOME_KEY", Item = null };

        variable.AsStringWithDefault("fallback").Should().Be("fallback");
    }

    [Fact]
    public void AsStringWithDefault_Should_Return_Default_When_Variable_Is_Null()
    {
        DomainVariableItem variable = null;

        variable.AsStringWithDefault("fallback").Should().Be("fallback");
    }

    [Fact]
    public void AsStringWithDefault_Should_Return_Item_When_Set()
    {
        var variable = new DomainVariableItem { Key = "SOME_KEY", Item = "value" };

        variable.AsStringWithDefault("fallback").Should().Be("value");
    }

    [Fact]
    public void AsArrayWithDefault_Should_Return_Empty_Array_When_Item_Is_Null()
    {
        var variable = new DomainVariableItem { Key = "SOME_KEY", Item = null };

        var result = variable.AsArrayWithDefault();

        result.Should().BeEmpty();
    }

    [Fact]
    public void AsArrayWithDefault_Should_Return_Empty_Array_When_Variable_Is_Null()
    {
        DomainVariableItem variable = null;

        var result = variable.AsArrayWithDefault();

        result.Should().BeEmpty();
    }

    [Fact]
    public void AsArrayWithDefault_Should_Return_Items_When_Item_Is_Set()
    {
        var variable = new DomainVariableItem { Key = "SOME_KEY", Item = "one, two,three" };

        var result = variable.AsArrayWithDefault();

        result.Should().BeEquivalentTo(["one", "two", "three"]);
    }
}
