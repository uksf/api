using System.Globalization;
using System.Text;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public static class PlaceNameMatcher
{
    private const int MinimumNameLength = 3;

    public static List<TerrainPlace> Mentioned(IEnumerable<TerrainPlace> places, string text)
    {
        var haystack = $" {Normalise(text)} ";
        return places.Where(IsNamedPlace)
                     .Select(place => (Place: place, Index: FirstMention(haystack, Normalise(place.Name))))
                     .Where(x => x.Index >= 0)
                     .OrderBy(x => x.Index)
                     .Select(x => x.Place)
                     .DistinctBy(place => Normalise(place.Name))
                     .ToList();
    }

    private static int FirstMention(string haystack, string name)
    {
        var spaced = haystack.IndexOf($" {name} ", StringComparison.Ordinal);
        var joined = name.Contains(' ') ? haystack.IndexOf($" {name.Replace(" ", "")} ", StringComparison.Ordinal) : -1;
        return spaced < 0 ? joined :
            joined < 0    ? spaced : Math.Min(spaced, joined);
    }

    public static string Normalise(string value)
    {
        StringBuilder builder = new(value.Length);
        var lastWasSpace = true;
        foreach (var character in value.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
                lastWasSpace = false;
            }
            else if (!lastWasSpace)
            {
                builder.Append(' ');
                lastWasSpace = true;
            }
        }

        return builder.ToString().TrimEnd();
    }

    private static bool IsNamedPlace(TerrainPlace place) =>
        Normalise(place.Name).Length >= MinimumNameLength &&
        place.Type is not null &&
        (place.Type.StartsWith("Name", StringComparison.OrdinalIgnoreCase) || place.Type.Equals("Airport", StringComparison.OrdinalIgnoreCase));
}
