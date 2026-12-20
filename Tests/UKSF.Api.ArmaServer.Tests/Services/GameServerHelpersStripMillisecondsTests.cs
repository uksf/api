using System;
using System.Collections.Generic;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Moq;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerHelpersStripMillisecondsTests
{
    [Fact]
    public void StripMilliseconds_Preserves_Days_For_Uptime_Over_24_Hours()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>()).Build();
        var sut = new GameServerHelpers(Mock.Of<IVariablesService>(), Mock.Of<IProcessUtilities>(), Mock.Of<IUksfLogger>(), configuration);

        var result = sut.StripMilliseconds(new TimeSpan(2, 5, 42, 17, 999));

        result.Should().Be(new TimeSpan(2, 5, 42, 17));
    }
}
