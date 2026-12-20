using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Npc.Models;
using UKSF.Api.ArmaServer.Npc.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Npc;

public partial class NpcBrokerServiceTests
{
    [Fact]
    public async Task HandleTurnAsync_DynamicTurn_PushesNpcAudioCommand_AndUpdatesHistory()
    {
        _sessionsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainNpcSession, bool>>())).Returns(MakeDynamicSession());
        _brainClient.Setup(x => x.RespondAsync(It.IsAny<RespondRequest>()))
        .ReturnsAsync(
            new RespondResult
            {
                Text = "go away",
                Mood = "neutral",
                VoiceId = "bm_george"
            }
        );
        _clacks.Setup(x => x.SpeakStreamAsync("npc-voice", "go away", "bm_george", It.IsAny<Func<string, Task>>()))
               .Returns(async (string r, string t, string v, Func<string, Task> onFrame) => await onFrame("QQ=="));

        await _sut.HandleTurnAsync(5006, MakeTurnData());

        _commandSender.Verify(x => x.SendCommandAsync(5006, It.Is<string>(s => s.Contains("npc_audio_frame") && s.Contains("turn7"))), Times.Once);
        _commandSender.Verify(x => x.SendCommandAsync(5006, It.Is<string>(s => s.Contains("npc_audio_end") && s.Contains("turn7"))), Times.Once);
        _sessionsContext.Verify(
            x => x.Update(It.IsAny<Expression<Func<DomainNpcSession, bool>>>(), It.IsAny<UpdateDefinition<DomainNpcSession>>()),
            Times.Once
        );
        _sessionsContext.Verify(
            x => x.UpdateMany(It.IsAny<Expression<Func<DomainNpcSession, bool>>>(), It.IsAny<UpdateDefinition<DomainNpcSession>>()),
            Times.Once
        );
    }

    [Fact]
    public async Task HandleTurnAsync_ScriptedTurn_LooksUpClipByLineId_AndPushesIt()
    {
        _sessionsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainNpcSession, bool>>())).Returns(MakeScriptedSession());
        _brainClient.Setup(x => x.RespondAsync(It.IsAny<RespondRequest>()))
                    .ReturnsAsync(
                        new RespondResult
                        {
                            Text = "The ammo is in the basement.",
                            LineId = "ammo",
                            AudioBase64 = null,
                            DurationMs = null
                        }
                    );
        _clipsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainNpcAudioClip, bool>>()))
                     .Returns(
                         new DomainNpcAudioClip
                         {
                             VoiceId = "bm_george",
                             ClipId = "ammo",
                             FilePath = "2026-06-07/session1_npc1_ammo.wav",
                             DurationMs = 1200
                         }
                     );

        await _sut.HandleTurnAsync(5006, MakeTurnData());

        _commandSender.Verify(x => x.SendCommandAsync(5006, It.Is<string>(s => s.Contains("npc_audio") && s.Contains("QUJD"))), Times.AtLeastOnce);
        _sessionsContext.Verify(
            x => x.Update(It.IsAny<Expression<Func<DomainNpcSession, bool>>>(), It.IsAny<UpdateDefinition<DomainNpcSession>>()),
            Times.Once
        );
        _sessionsContext.Verify(
            x => x.UpdateMany(It.IsAny<Expression<Func<DomainNpcSession, bool>>>(), It.IsAny<UpdateDefinition<DomainNpcSession>>()),
            Times.Once
        );
    }

    [Fact]
    public async Task HandleTurnAsync_ScriptedDeflection_LooksUpDeflectionClipWhenLineIdNull()
    {
        _sessionsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainNpcSession, bool>>())).Returns(MakeScriptedSession());
        _brainClient.Setup(x => x.RespondAsync(It.IsAny<RespondRequest>()))
        .ReturnsAsync(
            new RespondResult
            {
                Text = "I cannot help you.",
                LineId = null,
                AudioBase64 = null,
                DurationMs = null
            }
        );

        DomainNpcAudioClip capturedClipLookup = null;
        string capturedClipId = null;
        _clipsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainNpcAudioClip, bool>>()))
                     .Returns<Func<DomainNpcAudioClip, bool>>(predicate =>
                         {
                             var deflectionClip = new DomainNpcAudioClip
                             {
                                 SessionId = "session1",
                                 NpcId = "npc1",
                                 VoiceId = "bm_george",
                                 ClipId = "__deflection__",
                                 FilePath = "2026-06-07/session1_npc1___deflection__.wav",
                                 DurationMs = 800
                             };
                             capturedClipLookup = predicate(deflectionClip) ? deflectionClip : null;
                             capturedClipId = deflectionClip.ClipId;
                             return capturedClipLookup;
                         }
                     );

        await _sut.HandleTurnAsync(5006, MakeTurnData());

        capturedClipLookup.Should().NotBeNull("deflection clip should be looked up when LineId is null");
        _commandSender.Verify(x => x.SendCommandAsync(5006, It.Is<string>(s => s.Contains("npc_audio"))), Times.AtLeastOnce);
    }

    [Fact]
    public async Task HandleTurnAsync_MissingSession_DoesNotSendCommand_AndLogsWarning()
    {
        _sessionsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainNpcSession, bool>>())).Returns((DomainNpcSession)null);

        await _sut.HandleTurnAsync(5006, MakeTurnData());

        _commandSender.Verify(x => x.SendCommandAsync(It.IsAny<int>(), It.IsAny<string>()), Times.Never);
        _sessionsContext.Verify(
            x => x.Update(It.IsAny<Expression<Func<DomainNpcSession, bool>>>(), It.IsAny<UpdateDefinition<DomainNpcSession>>()),
            Times.Never
        );
        _logger.Verify(x => x.LogWarning(It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public async Task HandleTurnAsync_BrainReturnsNull_DoesNotSendCommand_AndDoesNotUpdateHistory()
    {
        _sessionsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainNpcSession, bool>>())).Returns(MakeDynamicSession());
        _brainClient.Setup(x => x.RespondAsync(It.IsAny<RespondRequest>())).ReturnsAsync((RespondResult)null);

        await _sut.HandleTurnAsync(5006, MakeTurnData());

        _commandSender.Verify(x => x.SendCommandAsync(It.IsAny<int>(), It.Is<string>(c => c.Contains("npc_turn_cancel") && c.Contains("turn7"))), Times.Once);
        _sessionsContext.Verify(
            x => x.Update(It.IsAny<Expression<Func<DomainNpcSession, bool>>>(), It.IsAny<UpdateDefinition<DomainNpcSession>>()),
            Times.Never
        );
    }

    [Fact]
    public async Task HandleTurnAsync_UnnamedAndNotLookedAt_StaysSilent_AndCancelsTheFillerLoop()
    {
        _sessionsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainNpcSession, bool>>())).Returns(MakeDynamicSession());
        var data = MakeTurnData();
        data["gazeAddressed"] = "false";

        await _sut.HandleTurnAsync(5006, data);

        _brainClient.Verify(x => x.RespondAsync(It.IsAny<RespondRequest>()), Times.Never);
        _commandSender.Verify(x => x.SendCommandAsync(5006, It.Is<string>(c => c.Contains("npc_turn_cancel") && c.Contains("turn7"))), Times.Once);
    }

    [Fact]
    public async Task HandleTurnAsync_AllNewTurnsWhitespaceText_DropsAll_AndDoesNotCallBrain()
    {
        _sessionsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainNpcSession, bool>>())).Returns(MakeDynamicSession());

        var turnsWithWhitespace = new List<object>
        {
            new Dictionary<string, object>
            {
                ["speakerId"] = "76561",
                ["text"] = "   ",
                ["t"] = 1700000000000L
            },
            new Dictionary<string, object>
            {
                ["speakerId"] = "76562",
                ["text"] = "\t\n",
                ["t"] = 1700000000001L
            }
        };

        await _sut.HandleTurnAsync(5006, MakeTurnData(newTurns: turnsWithWhitespace));

        _brainClient.Verify(x => x.RespondAsync(It.IsAny<RespondRequest>()), Times.Never);
        _commandSender.Verify(x => x.SendCommandAsync(5006, It.Is<string>(c => c.Contains("npc_turn_cancel") && c.Contains("turn7"))), Times.Once);
    }

    [Fact]
    public async Task HandleMissionEndedAsync_DeletesBothContextsForSession()
    {
        await _sut.HandleMissionEndedAsync("sess1");

        _sessionsContext.Verify(x => x.DeleteMany(It.IsAny<Expression<Func<DomainNpcSession, bool>>>()), Times.Once);
        _clipsContext.Verify(x => x.DeleteMany(It.IsAny<Expression<Func<DomainNpcAudioClip, bool>>>()), Times.Once);
    }

    [Fact]
    public async Task HandleMissionEndedAsync_EmptySessionId_DoesNotCallDeleteMany()
    {
        await _sut.HandleMissionEndedAsync(string.Empty);

        _sessionsContext.Verify(x => x.DeleteMany(It.IsAny<Expression<Func<DomainNpcSession, bool>>>()), Times.Never);
        _clipsContext.Verify(x => x.DeleteMany(It.IsAny<Expression<Func<DomainNpcAudioClip, bool>>>()), Times.Never);
    }

    [Fact]
    public async Task HandleTurnAsync_DynamicTurn_StreamsFramesThenEnd()
    {
        _sessionsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainNpcSession, bool>>())).Returns(MakeDynamicSession());
        _brainClient.Setup(x => x.RespondAsync(It.IsAny<RespondRequest>()))
        .ReturnsAsync(
            new RespondResult
            {
                Text = "go away",
                Mood = "neutral",
                VoiceId = "bm_george"
            }
        );
        _clacks.Setup(x => x.SpeakStreamAsync("npc-voice", "go away", "bm_george", It.IsAny<Func<string, Task>>()))
               .Returns(async (string r, string t, string v, Func<string, Task> onFrame) =>
                   {
                       await onFrame("QQ==");
                       await onFrame("Qg==");
                   }
               );

        await _sut.HandleTurnAsync(5006, MakeTurnData());

        _commandSender.Verify(x => x.SendCommandAsync(5006, It.Is<string>(s => s.Contains("npc_audio_frame") && s.Contains("turn7"))), Times.Exactly(2));
        _commandSender.Verify(x => x.SendCommandAsync(5006, It.Is<string>(s => s.Contains("npc_audio_end") && s.Contains("turn7"))), Times.Once);
        _audioStore.Verify(x => x.SaveAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<byte[]>()), Times.Never);
    }

    [Fact]
    public async Task HandleTurnAsync_DynamicTurn_StreamFailureCancelsWithoutHistory()
    {
        _sessionsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainNpcSession, bool>>())).Returns(MakeDynamicSession());
        _brainClient.Setup(x => x.RespondAsync(It.IsAny<RespondRequest>()))
        .ReturnsAsync(
            new RespondResult
            {
                Text = "go away",
                Mood = "neutral",
                VoiceId = "bm_george"
            }
        );
        _clacks.Setup(x => x.SpeakStreamAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Func<string, Task>>()))
               .ThrowsAsync(new IOException("mesh down"));

        await _sut.HandleTurnAsync(5006, MakeTurnData());

        _commandSender.Verify(x => x.SendCommandAsync(5006, It.Is<string>(s => s.Contains("npc_turn_cancel") && s.Contains("turn7"))), Times.Once);
        _commandSender.Verify(x => x.SendCommandAsync(5006, It.Is<string>(s => s.Contains("npc_audio_end"))), Times.Never);
        _sessionsContext.Verify(
            x => x.Update(It.IsAny<Expression<Func<DomainNpcSession, bool>>>(), It.IsAny<UpdateDefinition<DomainNpcSession>>()),
            Times.Never
        );
    }
}
