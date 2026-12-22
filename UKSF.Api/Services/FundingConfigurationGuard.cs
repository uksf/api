using Microsoft.Extensions.Hosting;
using UKSF.Api.Core;
using UKSF.Api.Core.Configuration;

namespace UKSF.Api.Services;

public class FundingConfigurationGuard(AppSettings settings, IUksfLogger logger) : IHostedService
{
    public const string SandboxInProduction = "Funding sandbox cannot run in Production";
    public const string MissingPayerKey = "Funding payer key is required in Production";

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (settings.Environment == "Production" && settings.Funding is { Sandbox: true })
        {
            throw new InvalidOperationException(SandboxInProduction);
        }

        if (settings.Environment == "Production" && string.IsNullOrWhiteSpace(settings.Funding?.PayerKey))
        {
            logger.LogWarning(MissingPayerKey);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
