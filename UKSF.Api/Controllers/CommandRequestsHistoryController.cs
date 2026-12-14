using System.Globalization;
using System.Linq.Expressions;
using Microsoft.AspNetCore.Mvc;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;

namespace UKSF.Api.Controllers;

[Route("commandrequests/history")]
[Permissions(Permissions.Command)]
public class CommandRequestsHistoryController(
    ICommandRequestArchiveContext archiveContext,
    ICommandRequestService commandRequestService,
    IDisplayNameService displayNameService
) : ControllerBase
{
    private static readonly IEnumerable<Expression<Func<DomainCommandRequest, object>>> FilterProperties =
    [
        x => x.Type, x => x.DisplayRecipient, x => x.DisplayRequester, x => x.DisplayFrom, x => x.DisplayValue, x => x.Reason
    ];

    [HttpGet]
    public PagedResult<CommandRequestHistoryDataset> Get([FromQuery] int page, [FromQuery] int pageSize, [FromQuery] string query)
    {
        var result = archiveContext.GetPaged(Math.Max(page, 1), Math.Clamp(pageSize, 1, 100), SortDirection.Descending, "dateCreated", FilterProperties, query);
        return new PagedResult<CommandRequestHistoryDataset>(result.TotalCount, result.Data.Select(BuildItem).ToList());
    }

    private CommandRequestHistoryDataset BuildItem(DomainCommandRequest request)
    {
        var overridden = request.OverriddenState is ReviewState.Approved or ReviewState.Rejected;
        return new CommandRequestHistoryDataset
        {
            Data = request,
            DisplayReason = string.IsNullOrEmpty(request.Reason) ? "None given" : request.Reason,
            DisplayType = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(request.Type.ToLower()),
            ColorKey = CommandRequestsController.ResolveColorKey(request.Type),
            State = commandRequestService.IsRequestApproved(request) ? ReviewState.Approved : ReviewState.Rejected,
            Overridden = overridden,
            OverriddenBy = overridden ? displayNameService.GetDisplayName(request.OverriddenBy) : null,
            Reviews = request.Reviews.Select(review => new CommandRequestReviewDataset
                                 {
                                     Id = review.Key,
                                     Name = displayNameService.GetDisplayName(review.Key),
                                     State = review.Value
                                 }
                             )
                             .ToList()
        };
    }
}
