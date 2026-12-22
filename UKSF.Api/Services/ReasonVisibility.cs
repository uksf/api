using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Services;

public static class ReasonVisibility
{
    public static readonly string[] LoaReasonViewers = [Permissions.Nco, Permissions.Command, Permissions.Recruiter];
    public static readonly string[] DischargeReasonViewers = [Permissions.Personnel, Permissions.Nco, Permissions.Recruiter];

    private static readonly Dictionary<string, string[]> RestrictedRequestReasons = new()
    {
        [CommandRequestType.Loa] = LoaReasonViewers, [CommandRequestType.Discharge] = DischargeReasonViewers
    };

    public static bool CanViewLoaReason(IHttpContextService httpContextService, bool inChainOfCommand)
    {
        return inChainOfCommand || HasAny(httpContextService, LoaReasonViewers);
    }

    public static DomainCommandRequest WithoutReason(DomainCommandRequest request)
    {
        return new DomainCommandRequest
        {
            Id = request.Id,
            DateCreated = request.DateCreated,
            DisplayFrom = request.DisplayFrom,
            DisplayRecipient = request.DisplayRecipient,
            DisplayRequester = request.DisplayRequester,
            DisplayValue = request.DisplayValue,
            Recipient = request.Recipient,
            Requester = request.Requester,
            Reviews = request.Reviews,
            OverriddenState = request.OverriddenState,
            OverriddenBy = request.OverriddenBy,
            SecondaryValue = request.SecondaryValue,
            Type = request.Type,
            Value = request.Value
        };
    }

    public static string DisplayReason(DomainCommandRequest request, bool hidden)
    {
        return hidden                            ? null :
            string.IsNullOrEmpty(request.Reason) ? "None given" : request.Reason;
    }

    public static bool IsRestricted(string type)
    {
        return RestrictedRequestReasons.ContainsKey(type);
    }

    public static List<string> HiddenRequestReasonTypes(IHttpContextService httpContextService)
    {
        return RestrictedRequestReasons.Where(x => !HasAny(httpContextService, x.Value)).Select(x => x.Key).ToList();
    }

    private static bool HasAny(IHttpContextService httpContextService, IEnumerable<string> permissions)
    {
        return permissions.Any(httpContextService.UserHasPermission);
    }
}
