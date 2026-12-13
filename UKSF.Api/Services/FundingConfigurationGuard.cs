using Microsoft.Extensions.Hosting;
using UKSF.Api.Core.Configuration;

namespace UKSF.Api.Services;

public class FundingConfigurationGuard(AppSettings settings) : IHostedService
{
    public const string SandboxInProduction = "Funding sandbox cannot run in Production";

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (settings.Environment == "Production" && settings.Funding is { Sandbox: true })
        {
            throw new InvalidOperationException(SandboxInProduction);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
