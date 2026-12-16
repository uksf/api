using System;
using MongoDB.Bson;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Tests.Http;

public static class RecruitmentProjectionAccounts
{
    public static DomainAccount Applicant(
        string id,
        string lastname,
        string email,
        DateTime dob,
        string discord,
        string note,
        string password,
        int teamspeak,
        string steam,
        string background,
        string role,
        string recruiterId,
        ApplicationState state
    )
    {
        return new DomainAccount
        {
            Id = id,
            Firstname = "Taylor",
            Lastname = lastname,
            Email = email,
            Password = password,
            Dob = dob,
            DiscordId = discord,
            Steamname = steam,
            Nation = "GBR",
            Background = background,
            ArmaExperience = $"arma-{lastname}",
            UnitsExperience = $"units-{lastname}",
            MilitaryExperience = true,
            Reference = $"reference-{lastname}",
            RolePreferences = [role],
            MembershipState = MembershipState.Confirmed,
            Settings = new AccountSettings
            {
                NotificationsEmail = false,
                NotificationsTeamspeak = false,
                Sr1Enabled = false
            },
            TeamspeakIdentities = [teamspeak],
            ServiceRecord =
            [
                new ServiceRecordEntry
                {
                    Occurence = "Applied",
                    Notes = note,
                    Timestamp = new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc)
                }
            ],
            Application = new DomainApplication
            {
                State = state,
                Recruiter = recruiterId,
                DateCreated = new DateTime(2024, 3, 11, 0, 0, 0, DateTimeKind.Utc),
                DateAccepted = new DateTime(2024, 3, 20, 0, 0, 0, DateTimeKind.Utc),
                ApplicationCommentThread = ObjectId.GenerateNewId().ToString(),
                RecruiterCommentThread = ObjectId.GenerateNewId().ToString()
            }
        };
    }
}
