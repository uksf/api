using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;

namespace UKSF.Api.Controllers;

[Route("commandrequests/history")]
[Permissions(Permissions.Command)]
public class CommandRequestsHistoryController(
    ICommandRequestArchiveContext archiveContext,
    IAccountContext accountContext,
    IDisplayNameService displayNameService,
    IHttpContextService httpContextService
) : ControllerBase
{
    public const int DefaultPageSize = 15;
    public const int MaxPageSize = 100;
    public const int MaxOffset = 10_000;
    public const int MaxQueryLength = 100;

    private static readonly ProjectionDefinition<DomainAccount> NameFields = Builders<DomainAccount>.Projection.Include(x => x.Firstname)
                                                                                                    .Include(x => x.Lastname)
                                                                                                    .Include(x => x.Rank)
                                                                                                    .Include(x => x.MembershipState);

    [HttpGet]
    public PagedResult<CommandRequestHistoryDataset> Get([FromQuery] int page = 1, [FromQuery] int pageSize = DefaultPageSize, [FromQuery] string query = null)
    {
        var search = ValidateBudget(page, pageSize, query);
        var hiddenReasonTypes = ReasonVisibility.HiddenRequestReasonTypes(httpContextService);
        var result = archiveContext.GetHistoryPage(BuildFilter(search, hiddenReasonTypes), page, pageSize);

        var requests = result.Data.ToList();
        var names = ResolveNames(requests);
        return new PagedResult<CommandRequestHistoryDataset>(result.TotalCount, requests.Select(x => BuildItem(x, names, hiddenReasonTypes)).ToList());
    }

    private static string ValidateBudget(int page, int pageSize, string query)
    {
        if (pageSize is < 1 or > MaxPageSize)
        {
            throw new BadRequestException($"pageSize must be between 1 and {MaxPageSize}");
        }

        if (page < 1 || ((long)page - 1) * pageSize > MaxOffset)
        {
            throw new BadRequestException($"page must start at 1 and skip at most {MaxOffset} requests");
        }

        var search = query?.Trim() ?? string.Empty;
        if (search.Length > MaxQueryLength)
        {
            throw new BadRequestException($"query must be at most {MaxQueryLength} characters");
        }

        if (search.Any(char.IsControl))
        {
            throw new BadRequestException("query must not contain control characters");
        }

        return search;
    }

    private static FilterDefinition<DomainCommandRequest> BuildFilter(string search, List<string> hiddenReasonTypes)
    {
        if (search.Length == 0)
        {
            return Builders<DomainCommandRequest>.Filter.Empty;
        }

        var filter = Builders<DomainCommandRequest>.Filter;
        var regex = new BsonRegularExpression(new Regex(Regex.Escape(search), RegexOptions.IgnoreCase));
        return filter.Or(
            filter.Regex(x => x.Type, regex),
            filter.Regex(x => x.DisplayRecipient, regex),
            filter.Regex(x => x.DisplayRequester, regex),
            filter.Regex(x => x.DisplayFrom, regex),
            filter.Regex(x => x.DisplayValue, regex),
            filter.And(filter.Nin(x => x.Type, hiddenReasonTypes), filter.Regex(x => x.Reason, regex))
        );
    }

    private Dictionary<string, string> ResolveNames(List<DomainCommandRequest> requests)
    {
        var ids = requests.SelectMany(x => Votes(x).Keys.Append(x.OverriddenBy)).Where(x => !string.IsNullOrEmpty(x)).ToHashSet();
        if (ids.Count == 0)
        {
            return [];
        }

        var accounts = displayNameService.GetDisplayNames(accountContext.GetByIds(ids, NameFields));
        return ids.ToDictionary(x => x, x => accounts.GetValueOrDefault(x, x));
    }

    private CommandRequestHistoryDataset BuildItem(DomainCommandRequest request, Dictionary<string, string> names, List<string> hiddenReasonTypes)
    {
        var overridden = request.OverriddenState is ReviewState.Approved or ReviewState.Rejected;
        var reasonHidden = hiddenReasonTypes.Contains(request.Type);
        return new CommandRequestHistoryDataset
        {
            Data = new CommandRequestHistoryData
            {
                Id = request.Id,
                Type = request.Type,
                DateCreated = request.DateCreated,
                DisplayRecipient = request.DisplayRecipient,
                DisplayRequester = request.DisplayRequester,
                DisplayFrom = request.DisplayFrom,
                DisplayValue = request.DisplayValue
            },
            DisplayReason = reasonHidden             ? null :
                string.IsNullOrEmpty(request.Reason) ? "None given" : request.Reason,
            ReasonHidden = reasonHidden,
            DisplayType = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(request.Type.ToLower()),
            ColorKey = CommandRequestsController.ResolveColorKey(request.Type),
            State = ResolveOutcome(request),
            Overridden = overridden,
            OverriddenBy = overridden ? names.GetValueOrDefault(request.OverriddenBy ?? string.Empty) : null,
            Reviews = Votes(request)
                .Select(review => new CommandRequestReviewDataset
                    {
                        Id = review.Key,
                        Name = names.GetValueOrDefault(review.Key, review.Key),
                        State = review.Value
                    }
                )
                .ToList()
        };
    }

    private static Dictionary<string, ReviewState> Votes(DomainCommandRequest request)
    {
        return request.Reviews ?? [];
    }

    private static ReviewState? ResolveOutcome(DomainCommandRequest request)
    {
        if (request.Outcome is ReviewState.Approved or ReviewState.Rejected)
        {
            return request.Outcome;
        }

        if (request.OverriddenState is ReviewState.Approved or ReviewState.Rejected)
        {
            return request.OverriddenState;
        }

        var votes = Votes(request).Values.ToList();
        if (votes.Contains(ReviewState.Rejected))
        {
            return ReviewState.Rejected;
        }

        return votes.Count > 0 && votes.All(x => x == ReviewState.Approved) ? ReviewState.Approved : null;
    }
}
