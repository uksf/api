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

    public static bool ReadDisabledState(JsonElement body, out bool state) => ReadOnlyFlag(body, "state", out state);

    public static bool ConfirmsStopAll(JsonElement body) => ReadOnlyFlag(body, "confirm", out var confirmed) && confirmed;

    private static bool ReadOnlyFlag(JsonElement body, string name, out bool value)
    {
        value = false;
        if (body.ValueKind != JsonValueKind.Object || body.EnumerateObject().Count() != 1)
        {
            return false;
        }

        if (!body.TryGetProperty(name, out var property) || property.ValueKind is not JsonValueKind.True and not JsonValueKind.False)
        {
            return false;
        }

        value = property.GetBoolean();
        return true;
    }
}
