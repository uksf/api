using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Models.Response;

public class RecruitmentAccount
{
    public string Id { get; set; }
    public string Firstname { get; set; }
    public string Lastname { get; set; }
    public string Email { get; set; }
    public string Nation { get; set; }
    public MembershipState MembershipState { get; set; }
    public RecruitmentApplication Application { get; set; }
}

public class RecruitmentDetailAccount : RecruitmentAccount
{
    public DateTime Dob { get; set; }
    public string Reference { get; set; }
    public string Background { get; set; }
    public string ArmaExperience { get; set; }
    public string UnitsExperience { get; set; }
    public bool MilitaryExperience { get; set; }
    public List<string> RolePreferences { get; set; } = [];
}

public class RecruitmentApplication
{
    public string ApplicationCommentThread { get; set; }
    public DateTime DateAccepted { get; set; }
    public DateTime DateCreated { get; set; }
    public string Recruiter { get; set; }
    public string RecruiterCommentThread { get; set; }
    public ApplicationState State { get; set; }
}

public class RecruitmentActiveResponse
{
    public RecruitmentAccount Account { get; set; }
    public double DaysProcessing { get; set; }
    public double ProcessingDifference { get; set; }
    public string Recruiter { get; set; }
    public string SteamProfile { get; set; }
}

public class RecruitmentDetailResponse
{
    public int AcceptableAge { get; set; }
    public RecruitmentDetailAccount Account { get; set; }
    public ApplicationAge Age { get; set; }
    public double AverageProcessingTime { get; set; }
    public double DaysProcessed { get; set; }
    public double DaysProcessing { get; set; }
    public string DisplayName { get; set; }
    public string NextCandidateOp { get; set; }
    public string Recruiter { get; set; }
    public string RecruiterId { get; set; }
    public string SteamProfile { get; set; }
}

public class RecruitmentCompletedResponse
{
    public RecruitmentAccount Account { get; set; }
    public double DaysProcessed { get; set; }
    public string DisplayName { get; set; }
    public string Recruiter { get; set; }
}
