using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Npc.Models;
using UKSF.Api.ArmaServer.Npc.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Npc;

public partial class NpcBrokerServiceGuardedTests
{
    [Fact]
    public async Task GuardedStateCommand_RedactsCanonicalFactsFromClassifierDebug()
    {
        _session = MakeGuardedSession();
        var classification = Tag(NpcGuardedTags.Other);
        classification.Reason = _session.Guarded.Facts[1].Text;
        classification.Evidence = _session.Guarded.Facts[2].Text;
        SetupClassify(classification);
        SetupReply("I won't say more.", "neutral", null, null);

        string stateCommand = null;
        _commands.Setup(x => x.SendCommandAsync(5006, It.Is<string>(command => command.Contains("npc_guarded_state"))))
                 .Callback<int, string>((_, command) => stateCommand = command)
                 .Returns(Task.CompletedTask);

        await _sut.HandleTurnAsync(5006, TurnData());

        stateCommand.Should().Contain("[redacted]");
        stateCommand.Should().NotContain(_session.Guarded.Facts[1].Text);
        stateCommand.Should().NotContain(_session.Guarded.Facts[2].Text);
    }

    [Fact]
    public async Task DisclosedFactRestatement_PassesValidationOnLaterTurn()
    {
        _session = MakeGuardedSession();
        _session.GuardedState.DisclosedFactIds = ["f1"];
        _session.GuardedState.CooperationBand = NpcCooperationBands.Engaged;
        SetupClassify(Tag(NpcGuardedTags.RelevantQuestion, 2));
        SetupReply("As I said earlier — Trucks have been rolling past the farm after dark. About the mill…", "neutral", null, "f2");

        string spoken = null;
        _clacks.Setup(x => x.SpeakStreamAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Func<string, Task>>()))
               .Callback<string, string, string, Func<string, Task>>((_, text, _, _) => spoken = text)
               .Returns(async (string _, string _, string _, Func<string, Task> onFrame) => await onFrame("QQ=="));

        await _sut.HandleTurnAsync(5006, TurnData());

        spoken.Should().Be("As I said earlier — Trucks have been rolling past the farm after dark. About the mill…");
        _updates.Should().BeGreaterThan(0);
    }
}
