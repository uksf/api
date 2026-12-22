using UKSF.Api.Core.Exceptions;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager
{
    public async Task DeleteServerAsync(string id)
    {
        var deleted = await WithCurrentServerAsync(
            id,
            async server =>
            {
                if (Tracked(server) || server.Status is { Launching: true } or { Running: true })
                {
                    throw new BadRequestException($"Server '{server.Name}' is still running. Stop or kill it before deleting");
                }

                logger.LogAudit($"Game server deleted '{server.Name}'");
                await gameServersContext.Delete(id);
            }
        );
        if (!deleted)
        {
            throw new BadRequestException("The server no longer exists. Reload the page");
        }
    }
}
