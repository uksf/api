using UKSF.Api.Core.Context;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Core.Services;

public interface IVariablesService
{
    DomainVariableItem GetVariable(string key);
    bool GetFeatureState(string featureKey);
}

public class VariablesService(IVariablesContext context, FeatureOverrides featureOverrides, VariableOverrides variableOverrides) : IVariablesService
{
    public DomainVariableItem GetVariable(string key)
    {
        if (variableOverrides.TryGet(key, out var value))
        {
            return new DomainVariableItem { Key = key, Item = value };
        }

        return context.GetSingle(key) ?? new DomainVariableItem { Key = key };
    }

    public bool GetFeatureState(string featureKey)
    {
        return !featureOverrides.IsDisabled(featureKey) &&
               (featureOverrides.IsForcedOn(featureKey) || context.GetSingle($"FEATURE_{featureKey}").AsBoolWithDefault(false));
    }
}
