using System.Text;
using System.Text.Json;

namespace UKSF.Api.ArmaServer.Services;

public static class WarnoText
{
    public static string FromDelta(string warno)
    {
        if (string.IsNullOrWhiteSpace(warno))
        {
            return "";
        }

        try
        {
            using var document = JsonDocument.Parse(warno);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("ops", out var ops) ||
                ops.ValueKind != JsonValueKind.Array)
            {
                return warno;
            }

            StringBuilder text = new();
            foreach (var op in ops.EnumerateArray())
            {
                if (op.ValueKind == JsonValueKind.Object && op.TryGetProperty("insert", out var insert) && insert.ValueKind == JsonValueKind.String)
                {
                    text.Append(insert.GetString());
                }
            }

            return text.ToString();
        }
        catch (JsonException)
        {
            return warno;
        }
    }
}
