using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Core.Models;

public class CommandRequestHistoryDataset
{
    public DomainCommandRequest Data { get; set; }
    public string DisplayReason { get; set; }
    public string DisplayType { get; set; }
    public string ColorKey { get; set; }
    public ReviewState State { get; set; }
    public bool Overridden { get; set; }
    public string OverriddenBy { get; set; }
    public IEnumerable<CommandRequestReviewDataset> Reviews { get; set; }
}
