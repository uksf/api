using System.Text.Json.Serialization;

namespace UKSF.Api.ArmaServer.Models.Persistence;

public static class SaveCommitStatus
{
    public const string Committed = "committed";
    public const string Duplicate = "duplicate";
    public const string Superseded = "superseded";
    public const string Conflict = "conflict";
}

public sealed class SaveCommitResult
{
    public string Status { get; init; } = string.Empty;
    public string SaveId { get; init; } = string.Empty;
    public string Sha256 { get; init; } = string.Empty;

    public bool IsReceipt => Status is SaveCommitStatus.Committed or SaveCommitStatus.Duplicate;

    public static SaveCommitResult Of(string status, string saveId, string sha256) =>
        new()
        {
            Status = status,
            SaveId = saveId,
            Sha256 = sha256
        };
}

public sealed record SaveReceipt(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("saveId")] string SaveId,
    [property: JsonPropertyName("sha256")] string Sha256
);
