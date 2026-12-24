using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaServer.Controllers;

[Route("accounts/{id}/deployments")]
[Authorize]
public class AccountDeploymentsController(IMongoDatabase database, IAccountContext accountContext, IHttpContextService httpContextService) : ControllerBase
{
    private static readonly ProjectionDefinition<PlayerMissionStats> StatsFields = Builders<PlayerMissionStats>.Projection.Include(x => x.MissionSessionId)
        .Include(x => x.BallisticShots)
        .Include(x => x.BallisticHits)
        .Include(x => x.DistanceOnFoot)
        .Include(x => x.TimesWounded)
        .Include(x => x.TimesUnconscious)
        .Include(x => x.ExplosivesPlaced);

    private static readonly ProjectionDefinition<MissionSession> SessionFields = Builders<MissionSession>.Projection.Include(x => x.SessionId)
                                                                                                         .Include(x => x.Map)
                                                                                                         .Include(x => x.Server)
                                                                                                         .Include(x => x.MissionStarted)
                                                                                                         .Include(x => x.MissionEnded)
                                                                                                         .Include(x => x.FirstEventReceived)
                                                                                                         .Include(x => x.LastEventReceived)
                                                                                                         .Include(x => x.PlayerPresence);

    [HttpGet]
    public async Task<DeploymentRecord> GetDeployments([FromRoute] string id)
    {
        if (!ObjectId.TryParse(id, out var accountId))
        {
            throw new BadRequestException("Invalid account ID");
        }

        id = accountId.ToString();
        if (httpContextService.GetUserId() != id && !httpContextService.UserHasPermission(Permissions.Command))
        {
            throw new AccessDeniedException();
        }

        var account = accountContext.GetSingle(id) ?? throw new NotFoundException("Account not found");
        if (string.IsNullOrEmpty(account.Steamname))
        {
            return DeploymentRecordBuilder.Build(null, [], []);
        }

        var stats = await database.GetCollection<PlayerMissionStats>("playerMissionStats")
                                  .Find(x => x.PlayerUid == account.Steamname)
                                  .Project<PlayerMissionStats>(StatsFields)
                                  .ToListAsync();
        if (stats.Count == 0)
        {
            return DeploymentRecordBuilder.Build(account.Steamname, [], []);
        }

        var sessionIds = stats.Select(x => x.MissionSessionId).ToList();
        var sessions = await database.GetCollection<MissionSession>("missionSessions")
                                     .Find(Builders<MissionSession>.Filter.In(x => x.SessionId, sessionIds))
                                     .Project<MissionSession>(SessionFields)
                                     .ToListAsync();
        var mainOps = sessions.Where(MainOpSession.Is).ToList();
        var mainOpIds = mainOps.Select(x => x.SessionId).ToHashSet();
        return DeploymentRecordBuilder.Build(account.Steamname, stats.Where(x => mainOpIds.Contains(x.MissionSessionId)).ToList(), mainOps);
    }
}
