using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Models.Response;

namespace UKSF.Api.Mappers;

public static class RecruitmentAccountProjection
{
    public static RecruitmentActiveResponse Active(ActiveApplication source)
    {
        return new RecruitmentActiveResponse
        {
            Account = ListAccount(source.Account),
            DaysProcessing = source.DaysProcessing,
            ProcessingDifference = source.ProcessingDifference,
            Recruiter = source.Recruiter,
            SteamProfile = source.SteamProfile
        };
    }

    public static RecruitmentDetailResponse Detail(DetailedApplication source)
    {
        return new RecruitmentDetailResponse
        {
            AcceptableAge = source.AcceptableAge,
            Account = DetailAccount(source.Account),
            Age = source.Age,
            AverageProcessingTime = source.AverageProcessingTime,
            DaysProcessed = source.DaysProcessed,
            DaysProcessing = source.DaysProcessing,
            DisplayName = source.DisplayName,
            NextCandidateOp = source.NextCandidateOp,
            Recruiter = source.Recruiter,
            RecruiterId = source.RecruiterId,
            SteamProfile = source.SteamProfile
        };
    }

    public static RecruitmentCompletedResponse Completed(CompletedApplication source)
    {
        return new RecruitmentCompletedResponse
        {
            Account = ListAccount(source.Account),
            DaysProcessed = source.DaysProcessed,
            DisplayName = source.DisplayName,
            Recruiter = source.Recruiter
        };
    }

    private static RecruitmentAccount ListAccount(Account account)
    {
        return new RecruitmentAccount
        {
            Id = account.Id,
            Firstname = account.Firstname,
            Lastname = account.Lastname,
            Email = account.Email,
            Nation = account.Nation,
            MembershipState = account.MembershipState,
            Application = CopyApplication(account.Application)
        };
    }

    private static RecruitmentDetailAccount DetailAccount(Account account)
    {
        return new RecruitmentDetailAccount
        {
            Id = account.Id,
            Firstname = account.Firstname,
            Lastname = account.Lastname,
            Email = account.Email,
            Nation = account.Nation,
            MembershipState = account.MembershipState,
            Application = CopyApplication(account.Application),
            Dob = account.Dob,
            Reference = account.Reference,
            Background = account.Background,
            ArmaExperience = account.ArmaExperience,
            UnitsExperience = account.UnitsExperience,
            MilitaryExperience = account.MilitaryExperience,
            RolePreferences = account.RolePreferences?.ToList() ?? []
        };
    }

    private static RecruitmentApplication CopyApplication(DomainApplication application)
    {
        if (application is null)
        {
            return null;
        }

        return new RecruitmentApplication
        {
            ApplicationCommentThread = application.ApplicationCommentThread,
            DateAccepted = application.DateAccepted,
            DateCreated = application.DateCreated,
            Recruiter = application.Recruiter,
            RecruiterCommentThread = application.RecruiterCommentThread,
            State = application.State
        };
    }
}
