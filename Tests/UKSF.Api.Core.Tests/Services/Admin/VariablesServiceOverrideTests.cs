using FluentAssertions;
using Moq;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Core.Tests.Services.Admin;

public class VariablesServiceOverrideTests
{
    private readonly Mock<IVariablesContext> _context = new();

    public VariablesServiceOverrideTests()
    {
        _context.Setup(x => x.GetSingle("SERVER_PATH_RELEASE"))
                .Returns(new DomainVariableItem { Key = "SERVER_PATH_RELEASE", Item = "C:\\Server\\Arma\\Environments\\Release" });
        _context.Setup(x => x.GetSingle("MISSIONS_PATH")).Returns(new DomainVariableItem { Key = "MISSIONS_PATH", Item = "C:\\Missions" });
    }

    private VariablesService CreateSubject(params (string Name, string? Value)[] environment)
    {
        return new VariablesService(_context.Object, new FeatureOverrides(null), VariableOverrides.FromEntries(environment));
    }

    [Fact]
    public void GetVariable_ReturnsEnvironmentValue_WhenOverridden()
    {
        var subject = CreateSubject(("UKSF_VAR_SERVER_PATH_RELEASE", "/srv/uksf/arma/release"));

        subject.GetVariable("SERVER_PATH_RELEASE").AsString().Should().Be("/srv/uksf/arma/release");
    }

    [Fact]
    public void GetVariable_ReturnsStoredValue_ForKeysWithoutOverride()
    {
        var subject = CreateSubject(("UKSF_VAR_SERVER_PATH_RELEASE", "/srv/uksf/arma/release"));

        subject.GetVariable("MISSIONS_PATH").AsString().Should().Be("C:\\Missions");
    }

    [Fact]
    public void GetVariable_ReturnsStoredValue_WhenNoOverrides()
    {
        CreateSubject().GetVariable("SERVER_PATH_RELEASE").AsString().Should().Be("C:\\Server\\Arma\\Environments\\Release");
    }

    [Fact]
    public void GetVariable_MatchesOverrideNameCaseInsensitively()
    {
        var subject = CreateSubject(("UKSF_VAR_server_path_release", "/srv/uksf/arma/release"));

        subject.GetVariable("SERVER_PATH_RELEASE").AsString().Should().Be("/srv/uksf/arma/release");
    }

    [Fact]
    public void FromEntries_IgnoresUnrelatedAndEmptyNames()
    {
        var overrides = VariableOverrides.FromEntries([("PATH", "/usr/bin"), ("UKSF_VAR_", "x"), ("UKSF_FEATURE_OFF", "DISCORD"), ("UKSF_VAR_A", null)]);

        overrides.Values.Should().BeEmpty();
    }
}
