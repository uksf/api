using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Core.Tests.Services;

public class ChainOfCommandPositionTests
{
    private readonly Mock<IUnitsContext> _mockUnitsContext = new();
    private readonly ChainOfCommandService _subject;

    public ChainOfCommandPositionTests()
    {
        _subject = new ChainOfCommandService(_mockUnitsContext.Object, new Mock<IHttpContextService>().Object, new Mock<IAccountService>().Object);
    }

    [Fact]
    public void GetChainOfCommandPositionOrder_returns_max_value_for_unknown_position()
    {
        _subject.GetChainOfCommandPositionOrder("Unknown").Should().Be(int.MaxValue);
    }

    [Fact]
    public async Task SetMemberChainOfCommandPosition_reassignment_performs_single_update()
    {
        var unit = new DomainUnit { Id = "u1", ChainOfCommand = new ChainOfCommand { First = "m1" } };

        await _subject.SetMemberChainOfCommandPosition("m1", unit, "2iC");

        _mockUnitsContext.Verify(x => x.Update("u1", It.IsAny<UpdateDefinition<DomainUnit>>()), Times.Once);
    }
}
