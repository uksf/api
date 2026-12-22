using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;

namespace UKSF.Api.Mappers;

public interface ILoaMapper
{
    Loa MapToLoa(DomainLoaWithAccount loa);
}

public class LoaMapper(IDisplayNameService displayNameService, IChainOfCommandService chainOfCommandService, IHttpContextService httpContextService)
    : ILoaMapper
{
    public Loa MapToLoa(DomainLoaWithAccount loa)
    {
        var inContextChainOfCommand = chainOfCommandService.InContextChainOfCommand(loa.Recipient);
        return new Loa
        {
            Id = loa.Id,
            Submitted = loa.Submitted,
            Start = loa.Start,
            End = loa.End,
            State = loa.State,
            Emergency = loa.Emergency,
            Late = loa.Late,
            Reason = ReasonVisibility.CanViewLoaReason(httpContextService, inContextChainOfCommand) ? loa.Reason : null,
            LongTerm = (loa.End - loa.Start).Days > 21,
            Name = displayNameService.GetDisplayName(loa.Account),
            InChainOfCommand = inContextChainOfCommand
        };
    }
}
