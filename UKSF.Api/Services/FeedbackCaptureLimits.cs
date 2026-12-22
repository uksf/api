namespace UKSF.Api.Services;

public static class FeedbackCaptureLimits
{
    public const string AccountIdsVariable = "FEEDBACK_CAPTURE_ACCOUNT_IDS";
    public const int ListMax = 200;
    public const int ScreenshotMaxBytes = 4_000_000;
    public const int PinsMax = 20;
    public const int CommentMax = 2_000;
    public const int RouteMax = 500;
    public const int CssPathMax = 500;
    public const int TextMax = 200;
    public const int NameMax = 200;
    public const int RoleMax = 80;
    public const int TestIdMax = 120;
    public const int ErrorMax = 300;
    public const int ErrorsMax = 20;
    public const int VersionMax = 80;
    public const int NoteMax = 2_000;
    public const int MethodMax = 16;
    public const int BoxLimit = 10_000_000;
}
