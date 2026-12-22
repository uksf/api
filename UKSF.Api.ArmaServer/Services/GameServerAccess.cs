using System.Text.Json;
using UKSF.Api.Core.Exceptions;

namespace UKSF.Api.ArmaServer.Services;

public static class GameServerAccess
{
    public static void RejectReservedName(string value)
    {
        if (IsReservedName(value))
        {
            throw new BadRequestException($"{value} is a reserved server name");
        }
    }

    public static bool IsReservedName(string value)
    {
        return string.Equals(value, "killall", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(value, "disabled", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(value, "stopall", StringComparison.OrdinalIgnoreCase);
    }

    public static bool ReadDisabledState(JsonElement body, out bool state)
    {
        state = false;
        if (body.ValueKind != JsonValueKind.Object || body.EnumerateObject().Count() != 1)
        {
            return false;
        }

        if (!body.TryGetProperty("state", out var property) || property.ValueKind is not JsonValueKind.True and not JsonValueKind.False)
        {
            return false;
        }

        state = property.GetBoolean();
        return true;
    }
}
