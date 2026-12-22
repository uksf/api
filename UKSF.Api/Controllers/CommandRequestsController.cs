using System.Globalization;
using AvsAnLib;
using Microsoft.AspNetCore.Mvc;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Models.Request;
using UKSF.Api.Services;

namespace UKSF.Api.Controllers;

[Route("[controller]")]
public partial class CommandRequestsController(
    ICommandRequestService commandRequestService,
    ICommandRequestCompletionService commandRequestCompletionService,
    IHttpContextService httpContextService,
    IUnitsContext unitsContext,
    ICommandRequestContext commandRequestContext,
    IDisplayNameService displayNameService,
    INotificationsService notificationsService,
    IVariablesContext variablesContext,
    IAccountService accountService,
    IUksfLogger logger,
    IAccountContext accountContext,
    IRanksService ranksService,
    ILoaService loaService,
    IChainOfCommandService chainOfCommandService,
    IMedicAttachmentService medicAttachmentService
) : ControllerBase
{
    [HttpGet]
    [Permissions(Permissions.Command)]
    public CommandRequestsDataset Get()
    {
        var allRequests = commandRequestContext.Get();
        List<DomainCommandRequest> myRequests = new();
        List<DomainCommandRequest> otherRequests = new();
        var contextId = httpContextService.GetUserId();
        var id = variablesContext.GetSingle("UNIT_ID_PERSONNEL").AsString();
        var canOverride = unitsContext.GetSingle(id).Members.Any(x => x == contextId);
        var superAdmin = httpContextService.UserHasPermission(Permissions.Superadmin);
        var now = DateTime.UtcNow;
        foreach (var commandRequest in allRequests)
        {
            var reviewers = commandRequest.Reviews.Keys;
            if (reviewers.Any(x => x == contextId))
            {
                myRequests.Add(commandRequest);
            }
            else
            {
                otherRequests.Add(commandRequest);
            }
        }

        return new CommandRequestsDataset
        {
            MyRequests = BuildCommandRequestItems(myRequests, contextId, canOverride, superAdmin, isOther: false, now),
            OtherRequests = BuildCommandRequestItems(otherRequests, contextId, canOverride, superAdmin, isOther: true, now)
        };
    }

    [HttpPatch("{id}")]
    [Permissions(Permissions.Command)]
    public async Task UpdateRequestReview([FromRoute] string id, [FromBody] UpdateCommandReviewRequest updateCommandReviewRequest)
    {
        var sessionDomainAccount = accountService.GetUserAccount();
        var request = commandRequestContext.GetSingle(id);
        if (request == null)
        {
            throw new NotFoundException($"Request with id {id} not found");
        }

        if (updateCommandReviewRequest.ReviewState is not (ReviewState.Approved or ReviewState.Rejected or ReviewState.Pending))
        {
            throw new BadRequestException("Review state is not valid");
        }

        var state = updateCommandReviewRequest.ReviewState.Value;
        if (updateCommandReviewRequest.Overriden)
        {
            var personnel = variablesContext.GetSingle("UNIT_ID_PERSONNEL");
            var personnelUnit = personnel is null ? null : unitsContext.GetSingle(personnel.AsString());
            var personnelMember = personnelUnit?.Members.Any(x => x == sessionDomainAccount.Id) == true;
            var isReviewer = request.Reviews.ContainsKey(sessionDomainAccount.Id);
            if (!CommandRequestOverride.MayOverride(
                    request,
                    sessionDomainAccount.Id,
                    personnelMember,
                    httpContextService.UserHasPermission(Permissions.Superadmin),
                    isReviewer,
                    DateTime.UtcNow
                ))
            {
                throw new AccessDeniedException("You cannot override this request");
            }

            var ownsOverride = await commandRequestService.CommitOverride(request, state, sessionDomainAccount.Id);
            request.OverriddenState = state;
            request.OverriddenBy = sessionDomainAccount.Id;

            var actor = displayNameService.GetDisplayName(sessionDomainAccount);
            foreach (var reviewerId in request.Reviews.Select(x => x.Key).Where(x => x != sessionDomainAccount.Id))
            {
                notificationsService.Add(
                    new DomainNotification
                    {
                        Owner = reviewerId,
                        Icon = ResolveIcon(request.Type),
                        Message =
                            $"Your review on {AvsAn.Query(request.Type).Article} {request.Type.ToLower()} request for {request.DisplayRecipient} was overriden by {actor}",
                        Kind = NotificationKind.ReviewOverridden,
                        Detail = $"{AvsAn.Query(request.Type).Article} {request.Type.ToLower()} request",
                        Actor = actor,
                        Subject = request.DisplayRecipient
                    }
                );
            }

            await FinishReview(request, sessionDomainAccount.Id, ownsOverride, overridden: true);
            return;
        }

        var currentState = commandRequestService.GetReviewState(request.Id, sessionDomainAccount.Id);
        if (currentState == ReviewState.Error)
        {
            throw new BadRequestException(
                $"Getting review state for {sessionDomainAccount} from {request.Id} failed. Reviews: \n{request.Reviews.Select(x => $"{x.Key}: {x.Value}").Aggregate((x, y) => $"{x}\n{y}")}"
            );
        }

        if (currentState == state)
        {
            return;
        }

        var ownsVote = await commandRequestService.CommitReview(request, sessionDomainAccount.Id, state);
        request.Reviews[sessionDomainAccount.Id] = state;
        if (!ownsVote)
        {
            logger.LogAudit(
                $"Review state of {displayNameService.GetDisplayName(sessionDomainAccount)} for {request.Type.ToLower()} request for {request.DisplayRecipient} updated to {state}"
            );
        }

        await FinishReview(request, sessionDomainAccount.Id, ownsVote, overridden: false);
    }

    private async Task FinishReview(DomainCommandRequest request, string reviewerId, bool ownsResolution, bool overridden)
    {
        if (ownsResolution)
        {
            try
            {
                await commandRequestCompletionService.ApplyCommitted(request.Id);
            }
            catch (Exception exception)
            {
                if (overridden)
                {
                    await commandRequestService.ClearRequestOverride(request);
                }
                else
                {
                    await commandRequestService.SetRequestReviewState(request, reviewerId, ReviewState.Pending);
                }

                logger.LogError("Command request resolution failed", exception);
                throw new BadRequestException(exception.Message);
            }
        }

        await commandRequestCompletionService.NotifyUpdated();
    }

    [HttpPost("exists")]
    [Permissions(Permissions.Command)]
    public bool RequestExists([FromBody] DomainCommandRequest request)
    {
        return commandRequestService.DoesEquivalentRequestExist(request);
    }

    private IEnumerable<CommandRequestDataset> BuildCommandRequestItems(
        IEnumerable<DomainCommandRequest> requests,
        string contextId,
        bool canOverride,
        bool superAdmin,
        bool isOther,
        DateTime now
    )
    {
        var hidden = ReasonVisibility.HiddenRequestReasonTypes(httpContextService);
        return requests.Select(x =>
            {
                var hideReason = hidden.Contains(x.Type);
                return new CommandRequestDataset
                {
                    Data = hideReason ? ReasonVisibility.WithoutReason(x) : x,
                    DisplayReason = ReasonVisibility.DisplayReason(x, hideReason),
                    ReasonHidden = hideReason,
                    DisplayType = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(x.Type.ToLower()),
                    IconKey = ResolveIcon(x.Type),
                    ColorKey = ResolveColorKey(x.Type),
                    CanOverride = CommandRequestOverride.MayOverride(x, contextId, canOverride, superAdmin, !isOther, now),
                    Reviews = x.Reviews.Select(y => new CommandRequestReviewDataset
                        {
                            Id = y.Key,
                            Name = displayNameService.GetDisplayName(y.Key),
                            State = y.Value
                        }
                    )
                };
            }
        );
    }

    private static string ResolveIcon(string type) =>
        type switch
        {
            CommandRequestType.Promotion                                                                                => Icons.Promotion,
            CommandRequestType.Demotion                                                                                 => Icons.Demotion,
            CommandRequestType.Loa                                                                                      => Icons.Loa,
            CommandRequestType.Transfer or CommandRequestType.AuxiliaryTransfer or CommandRequestType.SecondaryTransfer => Icons.Transfer,
            CommandRequestType.Role                                                                                     => Icons.Role,
            CommandRequestType.ChainOfCommandPosition                                                                   => Icons.ChainOfCommandPosition,
            CommandRequestType.UnitRemoval                                                                              => Icons.UnitRemoval,
            CommandRequestType.Discharge                                                                                => Icons.Discharge,
            CommandRequestType.ReinstateMember                                                                          => Icons.Reinstate,
            CommandRequestType.MedicAttachment                                                                          => Icons.MedicAttachment,
            _                                                                                                           => Icons.Request
        };

    internal static string ResolveColorKey(string type) =>
        type switch
        {
            CommandRequestType.Promotion              => "promotion",
            CommandRequestType.Demotion               => "demotion",
            CommandRequestType.Loa                    => "loa",
            CommandRequestType.Transfer               => "transfer",
            CommandRequestType.AuxiliaryTransfer      => "aux-transfer",
            CommandRequestType.SecondaryTransfer      => "sec-transfer",
            CommandRequestType.Role                   => "role",
            CommandRequestType.ChainOfCommandPosition => "cocp",
            CommandRequestType.UnitRemoval            => "unit-removal",
            CommandRequestType.Discharge              => "discharge",
            CommandRequestType.ReinstateMember        => "reinstate",
            CommandRequestType.MedicAttachment        => "medic-attachment",
            _                                         => "default"
        };
}
