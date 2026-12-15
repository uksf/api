using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Core.Models;

public class CommandRequestHistoryDataset
{
    public CommandRequestHistoryData Data { get; set; }
    public string DisplayReason { get; set; }
    public bool ReasonHidden { get; set; }
    public string DisplayType { get; set; }
    public string ColorKey { get; set; }
    public ReviewState? State { get; set; }
    public bool Overridden { get; set; }
    public string OverriddenBy { get; set; }
    public IEnumerable<CommandRequestReviewDataset> Reviews { get; set; }
}

public class CommandRequestHistoryData
{
    public string Id { get; set; }
    public string Type { get; set; }
    public DateTime DateCreated { get; set; }
    public string DisplayRecipient { get; set; }
    public string DisplayRequester { get; set; }
    public string DisplayFrom { get; set; }
    public string DisplayValue { get; set; }
}
