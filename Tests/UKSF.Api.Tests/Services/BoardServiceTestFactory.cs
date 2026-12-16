using System.Collections.Generic;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;

namespace UKSF.Api.Tests.Services;

public static class BoardServiceTestFactory
{
    public static BoardService Create(
        IBoardContext boards,
        Mock<IHttpContextService> http,
        IUnitsService units,
        IUnitsContext unitsContext,
        IDisplayNameService names,
        ICommentThreadContext threads,
        Mock<IAccountContext> accounts,
        string userId
    )
    {
        accounts.Setup(x => x.GetSingle(userId)).Returns(new DomainAccount { Id = userId, MembershipState = MembershipState.Member });
        var permissions = new Mock<IPermissionsService>();
        permissions.Setup(x => x.GrantPermissions(It.IsAny<DomainAccount>()))
                   .Returns(() => http.Object.UserHasPermission(Permissions.Admin)
                                ? new HashSet<string> { Permissions.Member, Permissions.Admin }
                                : new HashSet<string> { Permissions.Member }
                   );
        return new BoardService(
            boards,
            http.Object,
            units,
            unitsContext,
            names,
            threads,
            accounts.Object,
            new BoardAccess(accounts.Object, units, permissions.Object)
        );
    }
}
