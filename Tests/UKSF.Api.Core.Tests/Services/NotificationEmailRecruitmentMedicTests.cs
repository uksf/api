using FluentAssertions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Core.Tests.Services;

public class NotificationEmailRecruitmentMedicTests
{
    [Fact]
    public void Recruitment_board_sentence_is_built_from_role_rank_and_reason()
    {
        var sentence = NotificationEmail.Sentence(
            new DomainNotification
            {
                Kind = NotificationKind.Recruitment,
                Message = "Wrong <legacy>",
                Change = new NotificationChange
                {
                    Role = "Applicant",
                    RoleAction = NotificationChange.Assigned,
                    Rank = "Candidate",
                    RankAction = NotificationChange.Promoted,
                    Reason = "you were entered into the recruitment process"
                }
            }
        );
        sentence.Should().Be("You have been assigned as an Applicant and promoted to Candidate because you were entered into the recruitment process");
    }

    [Fact]
    public void Missing_recruitment_change_falls_back_to_the_escaped_message()
    {
        NotificationEmail.Sentence(new DomainNotification { Kind = NotificationKind.Recruitment, Message = "Stored <legacy>\nnotice" })
                         .Should()
                         .Be("Stored &lt;legacy&gt;<br>notice");
    }

    [Theory]
    [MemberData(nameof(MedicVariants))]
    public void Medic_variant_renders_the_literal_sentence(NotificationChange change, string actor, string expected)
    {
        NotificationEmail.Sentence(
                             new DomainNotification
                             {
                                 Kind = NotificationKind.MedicAttachment,
                                 Actor = actor,
                                 Change = change,
                                 Message = "Wrong <legacy>"
                             }
                         )
                         .Should()
                         .Be(expected);
    }

    public static TheoryData<NotificationChange, string, string> MedicVariants()
    {
        var data = new TheoryData<NotificationChange, string, string>();
        data.Add(
            new NotificationChange { Troop = "Air Troop", MedicAction = NotificationChange.Attached },
            null,
            "You have been attached as a medic to Air Troop"
        );
        data.Add(new NotificationChange { Troop = "a troop", MedicAction = NotificationChange.Attached }, null, "You have been attached as a medic to a troop");
        data.Add(
            new NotificationChange
            {
                Troop = "Air Troop",
                MedicAction = NotificationChange.Removed,
                Trigger = "left the unit"
            },
            null,
            "Your medic attachment to Air Troop was removed (left the unit)"
        );
        data.Add(
            new NotificationChange
            {
                Troop = "Air Troop",
                MedicAction = NotificationChange.Removed,
                Trigger = "left the unit"
            },
            "Cpl.Mercer.T",
            "<b class=\"nm\">Cpl.Mercer.T</b>'s medic attachment to Air Troop was removed (left the unit)"
        );
        data.Add(
            new NotificationChange
            {
                Troop = "their troop",
                MedicAction = NotificationChange.Removed,
                Trigger = "detached by request"
            },
            null,
            "Your medic attachment to their troop was removed (detached by request)"
        );
        return data;
    }

    [Fact]
    public void Missing_medic_change_falls_back_to_the_escaped_message()
    {
        NotificationEmail.Sentence(new DomainNotification { Kind = NotificationKind.MedicAttachment, Message = "Stored <legacy>\nnotice" })
                         .Should()
                         .Be("Stored &lt;legacy&gt;<br>notice");
    }

    [Fact]
    public void Medic_values_are_html_encoded()
    {
        var sentence = NotificationEmail.Sentence(
            new DomainNotification
            {
                Kind = NotificationKind.MedicAttachment,
                Actor = "<script>&\"'",
                Change = new NotificationChange
                {
                    Troop = "<script>&\"'",
                    MedicAction = NotificationChange.Removed,
                    Trigger = "<script>&\"'"
                }
            }
        );
        sentence.Should()
                .Be(
                    "<b class=\"nm\">&lt;script&gt;&amp;&quot;&#39;</b>'s medic attachment to &lt;script&gt;&amp;&quot;&#39; was removed (&lt;script&gt;&amp;&quot;&#39;)"
                );
        sentence.Should().NotContain("<script>");
    }
}
