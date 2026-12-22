using System;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Npc.Models;
using UKSF.Api.ArmaServer.Npc.Services;
using UKSF.Api.Core;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Npc;

public partial class NpcBrainServiceTests
{
    [Fact]
    public async Task Dynamic_turn_with_an_unregistered_variant_falls_back_to_base_voice()
    {
        var clacks = new Mock<IClacksClient>();
        var voices = new Mock<INpcVoicesContext>();
        var logger = new Mock<IUksfLogger>();

        clacks.Setup(x => x.ChatAsync("npc", It.IsAny<string>(), It.IsAny<string>(), false, It.IsAny<int>(), It.IsAny<double>(), It.IsAny<object>()))
              .ReturnsAsync(
                  new ClacksChatResult
                  {
                      Text = "[mood:sad] They're gone.",
                      Node = "ultron",
                      Model = "qwen3.5-9b"
                  }
              );
        voices.Setup(x => x.GetSingle(It.IsAny<Func<DomainNpcVoice, bool>>())).Returns((DomainNpcVoice)null);
        clacks.Setup(x => x.SpeakAsync("npc-voice", "They're gone.", "smuggler"))
              .ReturnsAsync(new ClacksSpeakResult { AudioBase64 = "AA==", DurationMs = 400 });

        var service = new NpcBrainService(clacks.Object, voices.Object, logger.Object);
        var result = await service.RespondAsync(
            new RespondRequest
            {
                Mode = "dynamic",
                NpcId = "n1",
                VoiceId = "smuggler"
            }
        );

        result.Mood.Should().Be("sad");
        clacks.Verify(x => x.SpeakAsync("npc-voice", "They're gone.", "smuggler"), Times.Once);
    }

    [Fact]
    public async Task Neutral_mood_speaks_its_generated_variant_when_one_is_registered()
    {
        var clacks = new Mock<IClacksClient>();
        var voices = new Mock<INpcVoicesContext>();
        var logger = new Mock<IUksfLogger>();

        clacks.Setup(x => x.ChatAsync("npc", It.IsAny<string>(), It.IsAny<string>(), false, It.IsAny<int>(), It.IsAny<double>(), It.IsAny<object>()))
              .ReturnsAsync(
                  new ClacksChatResult
                  {
                      Text = "Move along.",
                      Node = "ultron",
                      Model = "qwen3.5-9b"
                  }
              );
        clacks.Setup(x => x.SpeakAsync("npc-voice", "Move along.", "smuggler_neutral"))
              .ReturnsAsync(new ClacksSpeakResult { AudioBase64 = "AA==", DurationMs = 300 });
        voices.Setup(x => x.GetSingle(It.IsAny<Func<DomainNpcVoice, bool>>())).Returns(new DomainNpcVoice { VoiceId = "smuggler_neutral" });

        var service = new NpcBrainService(clacks.Object, voices.Object, logger.Object);
        var result = await service.RespondAsync(
            new RespondRequest
            {
                Mode = "dynamic",
                NpcId = "n1",
                VoiceId = "smuggler"
            }
        );

        result.Mood.Should().Be("neutral");
        clacks.Verify(x => x.SpeakAsync("npc-voice", "Move along.", "smuggler_neutral"), Times.Once);
    }
}
