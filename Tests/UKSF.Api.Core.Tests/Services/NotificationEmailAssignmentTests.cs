using FluentAssertions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Core.Tests.Services;

public class NotificationEmailAssignmentTests
{
    [Theory]
    [MemberData(nameof(Variants))]
    public void Assignment_variant_renders_the_literal_sentence(NotificationChange change, string expected)
    {
        NotificationEmail.Sentence(Notice(NotificationKind.AssignmentChanged, change)).Should().Be(expected);
    }

    public static TheoryData<NotificationChange, string> Variants()
    {
        var data = new TheoryData<NotificationChange, string>();
        data.Add(
            new NotificationChange
            {
                Unit = "Air Troop, Sabre Squadron, UKSF",
                UnitAction = NotificationChange.Transferred,
                Role = "Rifleman",
                RoleAction = NotificationChange.Assigned,
                Rank = "Lance Corporal",
                RankAction = NotificationChange.Promoted
            },
            "You have been transferred to Air Troop, Sabre Squadron, UKSF as a Rifleman and promoted to Lance Corporal"
        );
        data.Add(
            new NotificationChange
            {
                Position = "Section Leader",
                PositionAction = NotificationChange.Unassigned,
                Unit = "Air Troop, Sabre Squadron, UKSF"
            },
            "You have been unassigned as a Section Leader in Air Troop, Sabre Squadron, UKSF"
        );
        data.Add(
            new NotificationChange
            {
                Position = "Section Leader",
                PositionAction = NotificationChange.Assigned,
                Unit = "Air Troop, Sabre Squadron, UKSF"
            },
            "You have been assigned as a Section Leader in Air Troop, Sabre Squadron, UKSF"
        );
        data.Add(
            new NotificationChange { PositionAction = NotificationChange.Cleared },
            "You have been unassigned from all chain of command positions in all units"
        );
        data.Add(new NotificationChange { Rank = "Corporal", RankAction = NotificationChange.Promoted }, "You have been promoted to Corporal");
        data.Add(new NotificationChange { Rank = "Private", RankAction = NotificationChange.Demoted }, "You have been demoted to Private");
        data.Add(new NotificationChange { Rank = "Corporal", RankAction = NotificationChange.Removed }, "You have been demoted from Corporal");
        data.Add(new NotificationChange { Role = "Rifleman", RoleAction = NotificationChange.Assigned }, "You have been assigned as a Rifleman");
        data.Add(new NotificationChange { Role = "Applicant", RoleAction = NotificationChange.Assigned }, "You have been assigned as an Applicant");
        data.Add(new NotificationChange { Role = "Medic", RoleAction = NotificationChange.Unassigned }, "You have been unassigned as a Medic");
        data.Add(new NotificationChange { RoleAction = NotificationChange.Cleared }, "You have been unassigned from your role");
        data.Add(
            new NotificationChange { Unit = "Air Troop, Sabre Squadron, UKSF", UnitAction = NotificationChange.Removed },
            "You have been removed from Air Troop, Sabre Squadron, UKSF"
        );
        data.Add(
            new NotificationChange
            {
                Unit = "NewUnit",
                UnitAction = NotificationChange.Transferred,
                Role = "Medic",
                RoleAction = NotificationChange.Unassigned
            },
            "You have been transferred to NewUnit and unassigned as a Medic"
        );
        data.Add(
            new NotificationChange
            {
                Unit = "NewUnit",
                UnitAction = NotificationChange.Transferred,
                RoleAction = NotificationChange.Cleared
            },
            "You have been transferred to NewUnit and unassigned from your role"
        );
        data.Add(
            new NotificationChange
            {
                Unit = "NewUnit",
                UnitAction = NotificationChange.Transferred,
                Role = "Rifleman",
                RoleAction = NotificationChange.Assigned,
                Rank = "Private",
                RankAction = NotificationChange.Demoted
            },
            "You have been transferred to NewUnit as a Rifleman and demoted to Private"
        );
        data.Add(
            new NotificationChange
            {
                Rank = "Corporal",
                RankAction = NotificationChange.Promoted,
                Reason = "you earned it"
            },
            "You have been promoted to Corporal because you earned it"
        );
        data.Add(
            new NotificationChange
            {
                Unit = "Basic Training Unit",
                UnitAction = NotificationChange.Removed,
                Role = "Applicant",
                RoleAction = NotificationChange.Assigned,
                Rank = "Candidate",
                RankAction = NotificationChange.Promoted,
                Reason = "your application was reactivated"
            },
            "You have been removed from Basic Training Unit as an Applicant and promoted to Candidate because your application was reactivated"
        );
        data.Add(
            new NotificationChange
            {
                Unit = "NewUnit",
                UnitAction = NotificationChange.Transferred,
                Rank = "Corporal",
                RankAction = NotificationChange.Removed
            },
            "You have been transferred to NewUnit and demoted from Corporal"
        );
        return data;
    }

    [Fact]
    public void Missing_assignment_change_falls_back_to_the_escaped_message()
    {
        NotificationEmail.Sentence(new DomainNotification { Kind = NotificationKind.AssignmentChanged, Message = "Stored <legacy>\nnotice" })
                         .Should()
                         .Be("Stored &lt;legacy&gt;<br>notice");
    }

    [Fact]
    public void Assignment_values_are_html_encoded()
    {
        var sentence = NotificationEmail.Sentence(
            Notice(
                NotificationKind.AssignmentChanged,
                new NotificationChange
                {
                    Unit = "<script>&\"'",
                    UnitAction = NotificationChange.Transferred,
                    Reason = "<script>&\"'"
                }
            )
        );
        sentence.Should().Be("You have been transferred to &lt;script&gt;&amp;&quot;&#39; because &lt;script&gt;&amp;&quot;&#39;");
        sentence.Should().NotContain("<script>");
    }

    private static DomainNotification Notice(NotificationKind kind, NotificationChange change)
    {
        return new DomainNotification
        {
            Kind = kind,
            Change = change,
            Message = "Wrong <legacy>"
        };
    }
}
