using Microsoft.Extensions.Hosting;
using UKSF.Api.Core;
using UKSF.Api.Core.Configuration;

namespace UKSF.Api.Services;

public class FundingConfigurationGuard(AppSettings settings, IUksfLogger logger) : IHostedService
{
    public const string SandboxInProduction = "Funding sandbox cannot run in Production";
    public const string MissingPayerKey = "Funding payer key is required when a receiver is set";

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (settings.Funding is not { } funding || !funding.HasReceiver())
        {
            return Task.CompletedTask;
        }

        if (settings.Environment == "Production" && funding.Sandbox)
        {
            throw new InvalidOperationException(SandboxInProduction);
        }

        if (string.IsNullOrWhiteSpace(funding.PayerKey))
        {
            logger.LogError(MissingPayerKey);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
