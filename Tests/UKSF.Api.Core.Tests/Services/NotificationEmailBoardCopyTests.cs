using FluentAssertions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Core.Tests.Services;

public class NotificationEmailBoardCopyTests
{
    [Theory]
    [InlineData(NotificationKind.NewReply, "Alice", null, null, "<b class=\"nm\">Alice</b> replied to a comment")]
    [InlineData(
        NotificationKind.ReviewNeeded,
        "Alice",
        "Bob",
        "a promotion request",
        "<b class=\"nm\">Alice</b> needs your review on a promotion request for <b class=\"nm\">Bob</b>"
    )]
    [InlineData(
        NotificationKind.ReviewOverridden,
        "Alice",
        "Bob",
        "a promotion request",
        "Your review on a promotion request for <b class=\"nm\">Bob</b> was overridden by <b class=\"nm\">Alice</b>"
    )]
    [InlineData(
        NotificationKind.ReviewNoLongerNeeded,
        null,
        "Bob",
        "LOA",
        "Your review for <b class=\"nm\">Bob</b>’s LOA is no longer needed because they deleted their LOA"
    )]
    [InlineData(
        NotificationKind.AssignmentChanged,
        null,
        null,
        "You have been transferred to Air Troop as a Rifleman",
        "You have been transferred to Air Troop as a Rifleman"
    )]
    [InlineData(NotificationKind.Recruitment, null, null, "You have been assigned as an Applicant", "You have been assigned as an Applicant")]
    [InlineData(NotificationKind.Application, "Alice", "Bob", "accepted", "<b class=\"nm\">Bob</b>’s application was accepted by <b class=\"nm\">Alice</b>")]
    [InlineData(
        NotificationKind.MedicAttachment,
        null,
        null,
        "You have been attached as a medic to Air Troop",
        "You have been attached as a medic to Air Troop"
    )]
    [InlineData(NotificationKind.Membership, "Alice", "Bob", null, "<b class=\"nm\">Bob</b>’s membership was reinstated by <b class=\"nm\">Alice</b>")]
    [InlineData(NotificationKind.Test, null, null, "This comment is a test", "This comment is a test")]
    public void Structured_sentence_uses_board_copy(NotificationKind kind, string actor, string subject, string detail, string expected)
    {
        var notification = new DomainNotification
        {
            Kind = kind,
            Actor = actor,
            Subject = subject,
            Detail = detail,
            Message = "Wrong <legacy>"
        };
        NotificationEmail.Sentence(notification).Should().Be(expected);
        notification.Message.Should().Be("Wrong <legacy>");
    }

    [Theory]
    [InlineData("assigned", null, "You have been assigned <b class=\"nm\">Bob</b>’s application")]
    [InlineData("assignedOther", "Alice", "<b class=\"nm\">Alice</b> has been assigned <b class=\"nm\">Bob</b>’s application")]
    [InlineData("transferred", null, "<b class=\"nm\">Bob</b>’s application has been transferred to you")]
    [InlineData("updated", "Alice", "<b class=\"nm\">Alice</b> updated their application")]
    [InlineData("rejected", "Alice", "<b class=\"nm\">Bob</b>’s application was rejected by <b class=\"nm\">Alice</b>")]
    [InlineData("reactivated", "Alice", "<b class=\"nm\">Bob</b>’s application was reactivated by <b class=\"nm\">Alice</b>")]
    public void Application_variants_are_rendered(string detail, string actor, string expected)
    {
        var notification = new DomainNotification
        {
            Kind = NotificationKind.Application,
            Actor = actor,
            Subject = "Bob",
            Detail = detail
        };
        NotificationEmail.Sentence(notification).Should().Be(expected);
    }

    [Fact]
    public void Missing_structured_data_falls_back_to_escaped_message()
    {
        var notification = new DomainNotification
        {
            Kind = NotificationKind.ReviewNeeded,
            Actor = "Alice",
            Message = "Stored <legacy>\nnotice"
        };
        NotificationEmail.Sentence(notification).Should().Be("Stored &lt;legacy&gt;<br>notice");
    }
}
