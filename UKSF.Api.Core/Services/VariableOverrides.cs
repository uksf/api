using System.Collections;

namespace UKSF.Api.Core.Services;

public sealed class VariableOverrides(IReadOnlyDictionary<string, string> values)
{
    public const string EnvironmentPrefix = "UKSF_VAR_";

    public IReadOnlyDictionary<string, string> Values { get; } = values;

    public static VariableOverrides FromEnvironment()
    {
        return FromEntries(Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().Select(entry => ((string)entry.Key, entry.Value as string)));
    }

    public static VariableOverrides FromEntries(IEnumerable<(string Name, string? Value)> entries)
    {
        return new VariableOverrides(
            entries.Where(entry => entry.Name.StartsWith(EnvironmentPrefix, StringComparison.Ordinal) &&
                                   entry.Name.Length > EnvironmentPrefix.Length &&
                                   entry.Value is not null
                   )
                   .ToDictionary(entry => entry.Name[EnvironmentPrefix.Length..].ToUpperInvariant(), entry => entry.Value!)
        );
    }

    public bool TryGet(string key, out string value)
    {
        return Values.TryGetValue(key.ToUpperInvariant(), out value!);
    }
}
