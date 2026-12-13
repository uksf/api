using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using System.Text.RegularExpressions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Core.Tests.Services;

public class NotificationEmailTests
{
    [Fact]
    public void Sentence_bolds_actor_and_subject_and_strips_quote()
    {
        var notification = new DomainNotification
        {
            Kind = NotificationKind.NewReply,
            Actor = "Sgt.Holloway.P",
            Message = "Sgt.Holloway.P replied to a comment:\n\"Welcome aboard\"",
            Quote = "Welcome aboard"
        };

        NotificationEmail.Sentence(notification).Should().Be("<b class=\"nm\">Sgt.Holloway.P</b> replied to a comment");
        NotificationEmail.Title(notification.Kind).Should().Be("New reply");
    }

    [Fact]
    public void Sentence_strips_name_change_reminder_into_the_quote()
    {
        var notification = new DomainNotification
        {
            Kind = NotificationKind.Recruitment,
            Message =
                "You have been assigned as an Applicant and promoted to Candidate because you were entered into the recruitment process. Please change your TeamSpeak and Arma name to Cdt.Mercer.T",
            Quote = "Change your TeamSpeak and Arma name to Cdt.Mercer.T"
        };

        NotificationEmail.Sentence(notification)
                         .Should()
                         .Be("You have been assigned as an Applicant and promoted to Candidate because you were entered into the recruitment process");
    }

    [Fact]
    public void Sentence_uses_flat_message_when_no_structured_fields()
    {
        var notification = new DomainNotification { Message = "Plain <note>" };

        NotificationEmail.Sentence(notification).Should().Be("Plain &lt;note&gt;");
        NotificationEmail.Title(null).Should().Be("Notification");
    }

    [Theory]
    [InlineData(
        NotificationKind.ReviewNeeded,
        "Alice requires your review on a promotion request for Bob",
        "<b class=\"nm\">Alice</b> needs your review on a promotion request for <b class=\"nm\">Bob</b>"
    )]
    [InlineData(
        NotificationKind.ReviewOverridden,
        "Your review on a promotion request for Bob was overriden by Alice",
        "Your review on a promotion request for <b class=\"nm\">Bob</b> was overridden by <b class=\"nm\">Alice</b>"
    )]
    [InlineData(
        NotificationKind.ReviewNoLongerNeeded,
        "Your review for Bob's LOA is no longer required as they deleted their LOA",
        "Your review for <b class=\"nm\">Bob</b>’s LOA is no longer needed because they deleted their LOA"
    )]
    [InlineData(
        NotificationKind.Application,
        "Bob's application was Accepted by Alice",
        "<b class=\"nm\">Bob</b>’s application was accepted by <b class=\"nm\">Alice</b>"
    )]
    public void Sentence_uses_board_copy(NotificationKind kind, string message, string expected)
    {
        var notification = new DomainNotification
        {
            Kind = kind,
            Actor = "Alice",
            Subject = "Bob",
            Message = message
        };
        NotificationEmail.Sentence(notification).Should().Be(expected);
        notification.Message.Should().Be(message);
    }

    [Theory]
    [InlineData("Actor")]
    [InlineData("Subject")]
    [InlineData("Quote")]
    public void Structured_fields_are_html_encoded(string field)
    {
        const string input = "<script>&\"'";
        var notification = new DomainNotification { Kind = NotificationKind.NewReply, Message = input };
        if (field == "Actor") notification.Actor = input;
        if (field == "Subject") notification.Subject = input;
        if (field == "Quote") notification.Quote = input;
        var substitutions = NotificationEmail.Substitutions(notification, null);
        var value = field == "Quote" ? substitutions["quoteBlock"] : substitutions["sentence"];
        value.Should().Contain("&lt;script&gt;&amp;&quot;&#39;");
        value.Should().NotContain("<script>");
        if (field != "Quote")
        {
            Regex.Replace(value, "<b class=\"nm\">|</b>|<br>", "").Should().NotContain("<").And.NotContain(">");
        }
    }

    [Fact]
    public void Names_that_match_markup_are_not_inserted_into_tags()
    {
        var notification = new DomainNotification
        {
            Kind = NotificationKind.Application,
            Actor = "nm",
            Subject = "class",
            Message = "nm assigned class"
        };
        NotificationEmail.Sentence(notification).Should().Be("<b class=\"nm\">nm</b> assigned <b class=\"nm\">class</b>");
    }

    [Fact]
    public void Notification_kind_is_stored_as_string()
    {
        var bson = new DomainNotification { Kind = NotificationKind.ReviewNeeded }.ToBsonDocument();
        var elementName = BsonClassMap.LookupClassMap(typeof(DomainNotification)).GetMemberMap(nameof(DomainNotification.Kind)).ElementName;
        bson[elementName].Should().Be(new BsonString("ReviewNeeded"));
        bson[elementName] = 1;
        BsonSerializer.Deserialize<DomainNotification>(bson).Kind.Should().Be(NotificationKind.ReviewNeeded);
    }

    [Fact]
    public void Action_rejects_unsafe_scheme_and_encodes_url()
    {
        NotificationEmail.Substitutions(new DomainNotification(), "javascript:alert(1)")["actionBlock"].Should().BeEmpty();
        var action = NotificationEmail.Substitutions(new DomainNotification(), "https://example.com/?x=\"value\"")["actionBlock"];
        action.Should().Contain("&quot;value&quot;");
        action.Should().NotContain("x=\"value\"");
    }
}
