using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Services;

public static class CommandRequestOverride
{
    public static bool MayOverride(DomainCommandRequest request, string contextId, bool personnelMember, bool superAdmin, bool isReviewer, DateTime now)
    {
        if (!request.Reviews.Keys.Any(reviewer => reviewer != contextId))
        {
            return false;
        }

        if (superAdmin)
        {
            return true;
        }

        if (!personnelMember || request.DateCreated.AddDays(1) >= now)
        {
            return false;
        }

        if (!isReviewer)
        {
            return true;
        }

        return request.Reviews.Count > 1 && request.Reviews.Any(review => review.Value == ReviewState.Pending && review.Key != contextId);
    }
}
