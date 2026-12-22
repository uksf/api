using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Models.Request;

public class CreateCommandRequest
{
    public string Recipient { get; set; }
    public string Value { get; set; }
    public string SecondaryValue { get; set; }
    public string Reason { get; set; }

    public static implicit operator CreateCommandRequest(DomainCommandRequest request) =>
        request is null
            ? null
            : new CreateCommandRequest
            {
                Recipient = request.Recipient,
                Value = request.Value,
                SecondaryValue = request.SecondaryValue,
                Reason = request.Reason
            };

    public DomainCommandRequest ToRequest() =>
        new()
        {
            Recipient = Recipient,
            Value = Value,
            SecondaryValue = SecondaryValue,
            Reason = Reason
        };
}
