using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.BuildProcess.Steps;
using UKSF.Api.Modpack.BuildProcess.Steps.Common;
using Xunit;

namespace UKSF.Api.Modpack.Tests;

public class BuildStepListTests
{
    [Fact]
    public void Rc_RunsSmokeImmediatelyAfterDeploy()
    {
        var names = Names(GameEnvironment.Rc);

        names.Should().Contain(BuildStepRcSmoke.Name);
        names[names.IndexOf(BuildStepDeploy.Name) + 1].Should().Be(BuildStepRcSmoke.Name);
    }

    [Theory]
    [InlineData(GameEnvironment.Development)]
    [InlineData(GameEnvironment.Release)]
    public void DevAndRelease_DoNotRunSmoke(GameEnvironment environment)
    {
        Names(environment).Should().NotContain(BuildStepRcSmoke.Name);
    }

    [Fact]
    public void RcSmoke_DeclaresBuildStepAttribute()
    {
        var attributes = typeof(BuildStepRcSmoke).GetCustomAttributes(typeof(BuildStepAttribute), false).Cast<BuildStepAttribute>().ToList();

        attributes.Should().ContainSingle().Which.Name.Should().Be(BuildStepRcSmoke.Name);
    }

    private static List<string> Names(GameEnvironment environment)
    {
        return new BuildStepService().GetSteps(environment).Select(step => step.Name).ToList();
    }
}
