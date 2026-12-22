using MongoDB.Driver;
using UKSF.Api.Core;

namespace UKSF.Api.Services;

public static class FundingFailureLog
{
    public static void LogFundingFailure(this IUksfLogger logger, string failure, Exception exception)
    {
        int? serverCode = exception switch
        {
            MongoCommandException command          => command.Code,
            MongoWriteException write              => write.WriteError?.Code,
            MongoExecutionTimeoutException timeout => timeout.Code,
            _                                      => null
        };
        var reason = exception.GetType().Name;
        logger.LogError(serverCode is null ? $"{failure}: {reason}" : $"{failure}: {reason} {serverCode}");
    }
}
