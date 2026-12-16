using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Tests.Controllers;

public class RanksControllerValidationTests
{
    [Fact]
    public async Task Rejected_reorder_does_not_write_any_orders()
    {
        var ranks = new Mock<IRanksContext>();
        var a = new DomainRank
        {
            Id = "a",
            Name = "Private",
            Order = 0
        };
        var b = new DomainRank
        {
            Id = "b",
            Name = "Corporal",
            Order = 1
        };
        ranks.Setup(x => x.Get()).Returns(new List<DomainRank> { a, b });
        ranks.Setup(x => x.GetSingle("Corporal")).Returns(b);
        var controller = new RanksController(
            Mock.Of<IAccountContext>(),
            ranks.Object,
            Mock.Of<IAssignmentService>(),
            Mock.Of<INotificationsService>(),
            Mock.Of<IUksfLogger>()
        );
        var order = new List<DomainRank> { new() { Id = "b", Name = "Corporal" }, new() { Id = "a", Name = "stale" } };

        var act = async () => await controller.UpdateOrder(order);

        await act.Should().ThrowAsync<BadRequestException>();
        ranks.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<Expression<Func<DomainRank, int>>>(), It.IsAny<int>()), Times.Never);
        a.Order.Should().Be(0);
        b.Order.Should().Be(1);
    }
}
