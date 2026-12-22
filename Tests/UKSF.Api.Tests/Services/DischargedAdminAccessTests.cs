using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Moq;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using UKSF.Api.Signalr;
using UKSF.Api.Signalr.Clients;
using UKSF.Api.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class DischargedAdminAccessTests
{
    private readonly DomainAccount _admin = new()
    {
        Id = "admin",
        MembershipState = MembershipState.Member,
        Admin = true,
        SuperAdmin = true
    };

    private readonly DomainBoard _board = new() { Id = "board", Permissions = new BoardPermissions() };
    private readonly Mock<ICommentThreadClient> _commentClient = new();
    private readonly BoardAccess _boardAccess;
    private readonly CommentThreadAccess _commentAccess;
    private readonly LiveDelivery _delivery;

    public DischargedAdminAccessTests()
    {
        var applicant = new DomainAccount { Id = "applicant", Application = new DomainApplication { RecruiterCommentThread = "internal" } };
        var accounts = new Mock<IAccountContext>();
        accounts.Setup(x => x.GetSingle("admin")).Returns(_admin);
        accounts.Setup(x => x.GetSingle(It.IsAny<Func<DomainAccount, bool>>()))
                .Returns<Func<DomainAccount, bool>>(predicate => new[] { applicant }.FirstOrDefault(predicate));
        var threads = new Mock<ICommentThreadContext>();
        threads.Setup(x => x.GetSingle("internal")).Returns(new DomainCommentThread { Id = "internal" });
        threads.Setup(x => x.GetSingle("unowned")).Returns(new DomainCommentThread { Id = "unowned" });
        var boards = new Mock<IBoardContext>();
        boards.Setup(x => x.Get()).Returns([]);
        var permissions = PermissionsServiceFactory();
        _boardAccess = new BoardAccess(accounts.Object, Mock.Of<IUnitsService>(), permissions);
        _commentAccess = new CommentThreadAccess(
            threads.Object,
            boards.Object,
            _boardAccess,
            accounts.Object,
            Mock.Of<IAccountService>(),
            Mock.Of<IRanksService>(),
            Mock.Of<IHttpContextService>(),
            permissions
        );
        var connections = new LiveConnections();
        connections.Join(LiveDelivery.Comment, "admin-conn", _admin.Id, "internal");
        var commentClients = new Mock<IHubClients<ICommentThreadClient>>();
        commentClients.Setup(x => x.Client("admin-conn")).Returns(_commentClient.Object);
        var commentHub = new Mock<IHubContext<CommentThreadHub, ICommentThreadClient>>();
        commentHub.Setup(x => x.Clients).Returns(commentClients.Object);
        _delivery = new LiveDelivery(
            connections,
            Mock.Of<IBoardService>(),
            _boardAccess,
            _commentAccess,
            Mock.Of<IHubContext<BoardHub, IBoardClient>>(),
            commentHub.Object
        );
    }

    [Fact]
    public async Task Discharging_an_admin_stops_internal_comment_delivery_on_the_existing_connection()
    {
        await _delivery.SendComment("internal", client => client.ReceiveComment(new { content = "zx-before" }));

        _admin.MembershipState = MembershipState.Discharged;
        await _delivery.SendComment("internal", client => client.ReceiveComment(new { content = "zx-after" }));

        _commentClient.Invocations.Select(x => x.Arguments[0].ToString()).Should().Equal("{ content = zx-before }");
    }

    [Fact]
    public void Discharging_an_admin_removes_board_and_unowned_thread_access()
    {
        var before = (_boardAccess.CanRead(_board, _admin.Id), _commentAccess.ReadersFor("unowned")(_admin.Id));

        _admin.MembershipState = MembershipState.Discharged;
        var after = (_boardAccess.CanRead(_board, _admin.Id), _commentAccess.ReadersFor("unowned")(_admin.Id));

        before.Should().Be((true, true));
        after.Should().Be((false, false));
    }

    private static IPermissionsService PermissionsServiceFactory()
    {
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetVariable(It.IsAny<string>())).Returns(new DomainVariableItem { Item = "" });
        var units = new Mock<IUnitsContext>();
        units.Setup(x => x.Get(It.IsAny<Func<DomainUnit, bool>>())).Returns([]);
        return new PermissionsService(
            Mock.Of<IRanksService>(),
            units.Object,
            Mock.Of<IChainOfCommandService>(),
            Mock.Of<IRecruitmentService>(),
            variables.Object
        );
    }
}
