using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Services;

public class BoardAccess(IAccountContext accountContext, IUnitsService unitsService, IPermissionsService permissionsService)
{
    public bool CanRead(DomainBoard board, string userId)
    {
        if (board is null || board.IsDeleted || string.IsNullOrEmpty(userId))
        {
            return false;
        }

        var account = accountContext.GetSingle(userId);
        if (account is not null && permissionsService.GrantPermissions(account)?.Contains(Permissions.Admin) == true)
        {
            return true;
        }

        if (board.Permissions?.Members?.Contains(userId) == true)
        {
            return true;
        }

        return board.Permissions?.Units?.Any(unitId => board.Permissions.ExpandToSubUnits
                                                 ? unitsService.AnyChildHasMember(unitId, userId)
                                                 : unitsService.HasMember(unitId, userId)
               ) ==
               true;
    }
}
