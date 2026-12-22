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
            Change = new NotificationChange
            {
                Role = "Applicant",
                RoleAction = NotificationChange.Assigned,
                Rank = "Candidate",
                RankAction = NotificationChange.Promoted,
                Reason = "you were entered into the recruitment process"
            },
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
    [InlineData("Actor")]
    [InlineData("Subject")]
    [InlineData("Quote")]
    [InlineData("Detail")]
    public void Structured_fields_are_html_encoded(string field)
    {
        const string input = "<script>&\"'";
        var notification = new DomainNotification
        {
            Kind = NotificationKind.Membership,
            Actor = "Alice",
            Subject = "Bob",
            Message = input
        };
        if (field == "Actor") notification.Actor = input;
        if (field == "Subject") notification.Subject = input;
        if (field == "Quote") notification.Quote = input;
        if (field == "Detail")
        {
            notification.Kind = NotificationKind.ReviewNeeded;
            notification.Detail = input;
        }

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
            Detail = "assignedOther",
            Message = "nm assigned class"
        };
        NotificationEmail.Sentence(notification).Should().Be("<b class=\"nm\">nm</b> has been assigned <b class=\"nm\">class</b>’s application");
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
