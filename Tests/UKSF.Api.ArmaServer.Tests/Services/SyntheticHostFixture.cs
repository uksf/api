using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Driver;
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
        _exports.Setup(x => x.UpdateAllMatched(It.IsAny<Expression<Func<DomainGameDataExport, bool>>>(), It.IsAny<UpdateDefinition<DomainGameDataExport>>()))
                .Returns(Task.CompletedTask);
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
        TelemetryLaunch.Without("s").Start(Processes().Object, Executable, "-server", ProcessPriorityClass.Normal, "dedi", unit);

    private Mock<IProcessUtilities> Processes()
    {
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.Units).Returns(_systemctl.Units);
        return processes;
    }

    protected sealed record Api(ArmaSyntheticLaunchGate Gate, Mock<IUksfLogger> Logger, GameDataExportService Exports)
    {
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
            new GameDataExportService(_exportLauncher.Object, _exports.Object, processes, variables.Object, logger.Object, gate, 20, 30)
        );
    }

    protected async Task<Api> RestartAsync(string environment)
    {
        var api = Instance(environment, false);
        var recovery = new SyntheticRunRecoveryStartup(api.Gate, _exports.Object, api.Logger.Object, 20);
        _recoveries.Add(recovery);
        await recovery.StartAsync(CancellationToken.None);
        return api;
    }
}
