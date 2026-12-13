namespace UKSF.Api.Models.Response;

public class FundingMonthResponse
{
    public int RaisedPence { get; set; }
    public int TargetPence { get; set; }
    public int Percentage { get; set; }
    public int PayerCount { get; set; }
    public int DaysLeft { get; set; }
    public string MonthName { get; set; }
    public string DonateUrl { get; set; }
}
