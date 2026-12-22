using UKSF.Api.Core.Exceptions;

namespace UKSF.Api.Services;

public static class UniqueNames
{
    public static string Require(string kind, string name, IEnumerable<string> otherNames)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            throw new BadRequestException($"A {kind} needs a name");
        }

        if (otherNames.Any(x => string.Equals(x?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            throw new BadRequestException($"That {kind} name is already in use");
        }

        return trimmed;
    }
}
