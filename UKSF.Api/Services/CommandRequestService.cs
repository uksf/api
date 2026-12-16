using AvsAnLib;
using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Services;

public interface ICommandRequestService
{
    Task Add(DomainCommandRequest request, ChainOfCommandMode mode = ChainOfCommandMode.Commander_And_One_Above);
    Task Add(DomainCommandRequest request, HashSet<string> reviewerIds);
    Task ArchiveRequest(string id);
    Task SetRequestReviewState(DomainCommandRequest request, string reviewerId, ReviewState newState);
    Task SetRequestOverride(DomainCommandRequest request, ReviewState newState, string actorId);
    Task CommitOverride(DomainCommandRequest request, ReviewState newState, string actorId);
    Task CommitReview(DomainCommandRequest request, string reviewerId, ReviewState newState);
    Task ClearRequestOverride(DomainCommandRequest request);
    ReviewState GetReviewState(string id, string reviewer);
    bool IsRequestApproved(string id);
    bool IsRequestApproved(DomainCommandRequest request);
    bool IsRequestRejected(string id);
    bool IsRequestRejected(DomainCommandRequest request);
    bool DoesEquivalentRequestExist(DomainCommandRequest request);
    bool DoesEquivalentRequestExist(DomainCommandRequest request, Func<DomainCommandRequest, bool> filter);
}

public class CommandRequestService(
    IAccountContext accountContext,
    IUnitsContext unitsContext,
    ICommandRequestContext commandRequestContext,
    ICommandRequestArchiveContext dataArchive,
    INotificationsService notificationsService,
    IDisplayNameService displayNameService,
    IAccountService accountService,
    IChainOfCommandService chainOfCommandService,
    IRanksService ranksService,
    IUksfLogger logger
) : ICommandRequestService
{
    public async Task Add(DomainCommandRequest request, ChainOfCommandMode mode = ChainOfCommandMode.Commander_And_One_Above)
    {
        var recipientDomainAccount = accountContext.GetSingle(request.Recipient);
        var ids = chainOfCommandService.ResolveChain(
            mode,
            recipientDomainAccount.Id,
            unitsContext.GetSingle(x => x.Name == recipientDomainAccount.UnitAssignment),
            unitsContext.GetSingle(request.Value)
        );
        if (request.Type == CommandRequestType.Loa && !string.IsNullOrEmpty(recipientDomainAccount.AttachedTroop))
        {
            var troopUnit = unitsContext.GetSingle(recipientDomainAccount.AttachedTroop);
            if (troopUnit is not null)
            {
                ids.UnionWith(chainOfCommandService.ResolveChain(ChainOfCommandMode.Next_Commander_Exclude_Self, recipientDomainAccount.Id, troopUnit, null));
            }
        }

        await AddWithReviewers(request, ids);
    }

    public async Task Add(DomainCommandRequest request, HashSet<string> reviewerIds)
    {
        await AddWithReviewers(request, reviewerIds);
    }

    private async Task AddWithReviewers(DomainCommandRequest request, HashSet<string> ids)
    {
        var requesterDomainAccount = accountService.GetUserAccount();
        var recipientDomainAccount = accountContext.GetSingle(request.Recipient);
        request.DisplayRequester = displayNameService.GetDisplayName(requesterDomainAccount);
        request.DisplayRecipient = displayNameService.GetDisplayName(recipientDomainAccount);

        if (ids.Count == 0)
        {
            throw new Exception(
                $"Failed to get any commanders for review for {request.Type.ToLower()} request for {request.DisplayRecipient}.\nContact an admin"
            );
        }

        request.Reviews = new Dictionary<string, ReviewState>();
        request.OverriddenState = null;
        request.OverriddenBy = null;
        request.DateCreated = DateTime.UtcNow;
        var accounts = ids.Select(accountContext.GetSingle)
                          .OrderBy(x => x.Rank, new RankComparer(ranksService))
                          .ThenBy(x => x.Lastname)
                          .ThenBy(x => x.Firstname)
                          .ToList();
        foreach (var account in accounts)
        {
            request.Reviews.Add(account.Id, ReviewState.Pending);
        }

        await commandRequestContext.Add(request);
        var because = ReasonVisibility.IsRestricted(request.Type) ? "" : $" because '{request.Reason}'";
        logger.LogAudit(
            $"{request.Type} request created for {request.DisplayRecipient} from {FormatIfDate(request.DisplayFrom)} to {FormatIfDate(request.DisplayValue)}{because}"
        );

        var selfRequest = request.DisplayRequester == request.DisplayRecipient;
        var notificationMessage =
            $"{request.DisplayRequester} requires your review on {(selfRequest ? "their" : AvsAn.Query(request.Type).Article)} {request.Type.ToLower()} request{(selfRequest ? "" : $" for {request.DisplayRecipient}")}";
        foreach (var account in accounts.Where(x => x.Id != requesterDomainAccount.Id))
        {
            notificationsService.Add(
                new DomainNotification
                {
                    Owner = account.Id,
                    Icon = Icons.Request,
                    Message = notificationMessage,
                    Link = "/command/requests",
                    Kind = NotificationKind.ReviewNeeded,
                    Detail = $"{(selfRequest ? "their" : AvsAn.Query(request.Type).Article)} {request.Type.ToLower()} request",
                    Actor = request.DisplayRequester,
                    Subject = selfRequest ? null : request.DisplayRecipient
                }
            );
        }
    }

    public async Task ArchiveRequest(string id)
    {
        var request = commandRequestContext.GetSingle(id);
        await dataArchive.Add(request);
        await commandRequestContext.Delete(id);
    }

    public async Task SetRequestReviewState(DomainCommandRequest request, string reviewerId, ReviewState newState)
    {
        await commandRequestContext.Update(request.Id, Builders<DomainCommandRequest>.Update.Set($"reviews.{reviewerId}", newState));
    }

    public async Task SetRequestOverride(DomainCommandRequest request, ReviewState newState, string actorId)
    {
        await commandRequestContext.Update(
            request.Id,
            Builders<DomainCommandRequest>.Update.Set(x => x.OverriddenState, newState).Set(x => x.OverriddenBy, actorId)
        );
    }

    public async Task CommitOverride(DomainCommandRequest request, ReviewState newState, string actorId)
    {
        var update = Builders<DomainCommandRequest>.Update.Set(x => x.OverriddenState, newState).Set(x => x.OverriddenBy, actorId);
        if (Resolves(request.Reviews, newState, out var outcome))
        {
            update = update.Set(x => x.Outcome, outcome);
        }

        await RequireOpen(request.Id, update);
    }

    public async Task CommitReview(DomainCommandRequest request, string reviewerId, ReviewState newState)
    {
        var reviews = new Dictionary<string, ReviewState>(request.Reviews) { [reviewerId] = newState };
        var update = Builders<DomainCommandRequest>.Update.Set($"reviews.{reviewerId}", newState);
        if (Resolves(reviews, request.OverriddenState, out var outcome))
        {
            update = update.Set(x => x.Outcome, outcome);
        }

        await RequireOpen(request.Id, update);
    }

    private async Task RequireOpen(string id, UpdateDefinition<DomainCommandRequest> update)
    {
        if (!await commandRequestContext.FindAndUpdate(x => x.Id == id && x.Outcome == null, update))
        {
            throw new BadRequestException("This request has already been resolved");
        }
    }

    private bool Resolves(Dictionary<string, ReviewState> reviews, ReviewState? overridden, out ReviewState outcome)
    {
        var projected = new DomainCommandRequest { Reviews = reviews, OverriddenState = overridden };
        if (IsRequestApproved(projected))
        {
            outcome = ReviewState.Approved;
            return true;
        }

        if (IsRequestRejected(projected))
        {
            outcome = ReviewState.Rejected;
            return true;
        }

        outcome = default;
        return false;
    }

    public async Task ClearRequestOverride(DomainCommandRequest request)
    {
        await commandRequestContext.Update(request.Id, Builders<DomainCommandRequest>.Update.Unset(x => x.OverriddenState).Unset(x => x.OverriddenBy));
    }

    public ReviewState GetReviewState(string id, string reviewer)
    {
        var request = commandRequestContext.GetSingle(id);
        return request == null ? ReviewState.Error : request.Reviews.GetValueOrDefault(reviewer, ReviewState.Error);
    }

    public bool IsRequestApproved(string id) => IsRequestApproved(commandRequestContext.GetSingle(id));

    public bool IsRequestApproved(DomainCommandRequest request) =>
        request?.OverriddenState switch
        {
            ReviewState.Approved => true,
            ReviewState.Rejected => false,
            _                    => request != null && request.Reviews.All(x => x.Value == ReviewState.Approved)
        };

    public bool IsRequestRejected(string id) => IsRequestRejected(commandRequestContext.GetSingle(id));

    public bool IsRequestRejected(DomainCommandRequest request) =>
        request?.OverriddenState switch
        {
            ReviewState.Approved => false,
            ReviewState.Rejected => true,
            _                    => request != null && request.Reviews.Any(x => x.Value == ReviewState.Rejected)
        };

    public bool DoesEquivalentRequestExist(DomainCommandRequest request)
    {
        return DoesEquivalentRequestExist(request, x => x.DisplayValue == request.DisplayValue && x.DisplayFrom == request.DisplayFrom);
    }

    public bool DoesEquivalentRequestExist(DomainCommandRequest request, Func<DomainCommandRequest, bool> filter)
    {
        return commandRequestContext.Get().Any(x => x.Recipient == request.Recipient && x.Type == request.Type && filter(x));
    }

    private static string FormatIfDate(string input)
    {
        return DateTime.TryParse(input, out var date) ? $"{date:dd MMM yyyy}" : input;
    }
}
