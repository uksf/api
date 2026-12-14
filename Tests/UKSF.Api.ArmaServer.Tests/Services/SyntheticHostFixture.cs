using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.ScheduledActions;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using UKSF.Api.Tests.Common;

namespace UKSF.Api.ArmaServer.Tests.Services;

public abstract class SyntheticHostFixture : SyntheticSlotFixture
{
    protected const string ProdMain = "uksf-arma@synthetic-production-main.service";
    protected const string ProdHeadlessClient = "uksf-arma@synthetic-production-hc0.service";
    protected const string DevMain = "uksf-arma@synthetic-development-main.service";
    protected const string RegularServer = "uksf-arma@20261214211500000-0123abcd.service";

    protected readonly FakeSystemctl _systemctl = new();
    private readonly List<SyntheticRunRecoveryStartup> _recoveries = [];

    protected SyntheticHostFixture()
    {
        _devLauncher.Setup(x => x.Launch(
                               It.IsAny<string>(),
                               It.IsAny<string>(),
                               It.IsAny<IReadOnlyList<string>>(),
                               It.IsAny<string>(),
                               It.IsAny<int>(),
                               It.IsAny<string>()
                           )
                    )
                    .Returns((string _, string _, IReadOnlyList<string> _, string _, int _, string unit) =>
                        {
                            var telemetry = TelemetryLaunch.Without("dev", Executable);
                            return new SyntheticLaunchResult(
                                StartUnit(unit),
                                "profile",
                                "mission",
                                telemetry,
                                [new ProcessLaunch(Executable, "-client", "hc-0")]
                            );
                        }
                    );
        _exportLauncher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                       .Returns((string _, string _, string unit) =>
                           {
                               var server = StartUnit(unit);
                               return new GameDataExportLaunchResult(server.ProcessId, ExportOutput, "c*", "s*", "r*", server.Tracked);
                           }
                       );
    }

    protected string Executable => _temp.Combine("arma3server_x64");

    protected string HostLock => _temp.Combine("synthetic.lock");

    public override void Dispose()
    {
        _recoveries.ForEach(x => x.Dispose());
        _systemctl.Dispose();
        base.Dispose();
    }

    private LaunchedProcess StartUnit(string unit) =>
        TelemetryLaunch.Without("s", Executable).Start(Processes().Object, Executable, "-server", ProcessPriorityClass.Normal, "dedi", unit);

    private Mock<IProcessUtilities> Processes()
    {
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.Units).Returns(_systemctl.Units);
        return processes;
    }

    protected sealed record Api(ArmaSyntheticLaunchGate Gate, Mock<IUksfLogger> Logger, DevRunService DevRuns, GameDataExportService Exports)
    {
        public DevRunTriggerOutcome DevRun() => DevRuns.Trigger("diag_log 1;", [], null, null, 1).Outcome;

        public TriggerOutcome Export() => Exports.Trigger("5.0.0").Outcome;
    }

    protected Api Instance(string environment, bool open = true, LaunchUnits units = null)
    {
        var logger = new Mock<IUksfLogger>();
        var gate = new ArmaSyntheticLaunchGate(units ?? _systemctl.Units, environment, HostLock, TimeSpan.FromMilliseconds(200), logger.Object);
        if (open) gate.Open();
        var processes = Processes().Object;
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetVariable(It.IsAny<string>())).Returns(new DomainVariableItem { Item = ExportDestination });
        return new Api(
            gate,
            logger,
            new DevRunService(_devLauncher.Object, _devRuns.Object, processes, gate, variables.Object, logger.Object, 20, 30),
            new GameDataExportService(_exportLauncher.Object, _exports.Object, processes, variables.Object, logger.Object, gate, 20, 30)
        );
    }

    protected async Task<Api> RestartAsync(string environment)
    {
        var api = Instance(environment, false);
        var recovery = new SyntheticRunRecoveryStartup(api.Gate, _devRuns.Object, _exports.Object, api.Logger.Object, 20);
        _recoveries.Add(recovery);
        await recovery.StartAsync(CancellationToken.None);
        return api;
    }
}
