using FluentAssertions;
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

    [Fact]
    public void Substitutions_hide_quote_and_action_when_absent()
    {
        var substitutions = NotificationEmail.Substitutions(new DomainNotification { Message = "Hello" }, null);

        substitutions["title"].Should().Be("Notification");
        substitutions["sentence"].Should().Be("Hello");
        substitutions["quote"].Should().Be("");
        substitutions["quoteStyle"].Should().Be("display:none");
        substitutions["link"].Should().Be("");
        substitutions["actionStyle"].Should().Be("display:none");
    }
}
