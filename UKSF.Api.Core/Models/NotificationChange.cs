namespace UKSF.Api.Core.Models;

public class NotificationChange
{
    public const string Assigned = "assigned";
    public const string Attached = "attached";
    public const string Cleared = "cleared";
    public const string Demoted = "demoted";
    public const string Promoted = "promoted";
    public const string Removed = "removed";
    public const string Transferred = "transferred";
    public const string Unassigned = "unassigned";

    public string MedicAction { get; set; }
    public string Position { get; set; }
    public string PositionAction { get; set; }
    public string Rank { get; set; }
    public string RankAction { get; set; }
    public string Reason { get; set; }
    public string Role { get; set; }
    public string RoleAction { get; set; }
    public string Trigger { get; set; }
    public string Troop { get; set; }
    public string Unit { get; set; }
    public string UnitAction { get; set; }
}
