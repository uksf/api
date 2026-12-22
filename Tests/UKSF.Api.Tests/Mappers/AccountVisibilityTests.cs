using FluentAssertions;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Mappers;
using UKSF.Api.Core.Services;
using UKSF.Api.Mappers;
using Xunit;

namespace UKSF.Api.Tests.Mappers;

public class AccountVisibilityTests
{
    [Fact]
    public void A_member_does_not_receive_another_accounts_private_fields_or_service_notes()
    {
        var account = Full("member");

        var visible = AccountVisibility.ForViewer(account, "other", _ => false);

        visible.Email.Should().BeNull();
        visible.Steamname.Should().BeNull();
        visible.DiscordId.Should().BeNull();
        visible.Settings.Should().BeNull();
        visible.Application.Should().BeNull();
        visible.Background.Should().BeNull();
        visible.ServiceRecord[0].Notes.Should().BeNull();
        visible.ServiceRecord[0].Occurence.Should().Be("Discharged");
        visible.Rank.Should().Be("Private");
    }

    [Fact]
    public void The_owner_keeps_every_field()
    {
        var account = Full("member");

        var visible = AccountVisibility.ForViewer(account, "member", _ => false);

        visible.Email.Should().Be("member@uksf");
        visible.ServiceRecord[0].Notes.Should().Be("medical");
    }

    [Fact]
    public void Restricted_read_does_not_remove_notes_from_later_privileged_read()
    {
        var source = new DomainAccount { Id = "member", ServiceRecord = [new ServiceRecordEntry { Occurence = "Discharged", Notes = "medical" }] };
        var mapper = new AccountMapper(Mock.Of<IDisplayNameService>());

        var visible = AccountVisibility.ForViewer(mapper.MapToAccount(source), "other", _ => false);
        var privileged = AccountVisibility.ForViewer(mapper.MapToAccount(source), "member", _ => false);

        visible.ServiceRecord[0].Notes.Should().BeNull();
        privileged.ServiceRecord[0].Notes.Should().Be("medical");
        source.ServiceRecord[0].Notes.Should().Be("medical");
    }

    private static Account Full(string id)
    {
        return new Account
        {
            Id = id,
            Email = "member@uksf",
            Steamname = "steam",
            DiscordId = "discord",
            Settings = new AccountSettings(),
            Application = new DomainApplication(),
            Background = "private",
            Rank = "Private",
            ServiceRecord = [new ServiceRecordEntry { Occurence = "Discharged", Notes = "medical" }]
        };
    }
}
