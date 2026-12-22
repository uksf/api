using MongoDB.Bson;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Services;

public interface IDocumentPermissionsService
{
    bool CanContextView(DomainMetadataWithPermissions metadataWithPermissions);
    bool CanContextCollaborate(DomainMetadataWithPermissions metadataWithPermissions);
    DocumentPermissions GetEffectivePermissions(DomainMetadataWithPermissions metadataWithPermissions);
    DocumentPermissions GetInheritedPermissions(DomainMetadataWithPermissions metadataWithPermissions);
    DocumentPermissions GetInheritedPermissionsFromHierarchy(string parentId);
}

public class DocumentPermissionsService(
    IHttpContextService httpContextService,
    IUnitsService unitsService,
    IRanksService ranksService,
    IAccountService accountService,
    IDocumentFolderMetadataContext documentFolderMetadataContext
) : IDocumentPermissionsService
{
    private readonly Dictionary<string, bool> _collaborateCache = new();
    private readonly Dictionary<string, DocumentPermissions> _effectivePermissionsCache = new();
    private readonly Dictionary<string, DocumentPermissions> _hierarchyCache = new();
    private readonly Dictionary<string, DocumentPermissions> _inheritedPermissionsCache = new();
    private readonly Dictionary<string, bool> _viewCache = new();
    private string _currentUserId;
    private bool? _isSuperadmin;

    private string CurrentUserId => _currentUserId ??= httpContextService.GetUserId();
    private bool IsSuperadmin => _isSuperadmin ??= httpContextService.UserHasPermission(Permissions.Superadmin);

    public bool CanContextView(DomainMetadataWithPermissions metadataWithPermissions)
    {
        var cacheKey = $"read:{metadataWithPermissions.Id}:{CurrentUserId}";
        if (_viewCache.TryGetValue(cacheKey, out var cachedResult))
        {
            return cachedResult;
        }

        var result = CalculateViewPermission(metadataWithPermissions);
        _viewCache[cacheKey] = result;
        return result;
    }

    public bool CanContextCollaborate(DomainMetadataWithPermissions metadataWithPermissions)
    {
        var cacheKey = $"write:{metadataWithPermissions.Id}:{CurrentUserId}";
        if (_collaborateCache.TryGetValue(cacheKey, out var cachedResult))
        {
            return cachedResult;
        }

        var result = CalculateCollaboratePermission(metadataWithPermissions);
        _collaborateCache[cacheKey] = result;
        return result;
    }

    public DocumentPermissions GetEffectivePermissions(DomainMetadataWithPermissions metadataWithPermissions)
    {
        var cacheKey = $"effective:{metadataWithPermissions.Id}";
        if (_effectivePermissionsCache.TryGetValue(cacheKey, out var cachedResult))
        {
            return cachedResult;
        }

        var result = CalculateEffectivePermissions(metadataWithPermissions);
        _effectivePermissionsCache[cacheKey] = result;
        return result;
    }

    public DocumentPermissions GetInheritedPermissions(DomainMetadataWithPermissions metadataWithPermissions)
    {
        var cacheKey = $"inherited:{metadataWithPermissions.Id}";
        if (_inheritedPermissionsCache.TryGetValue(cacheKey, out var cachedResult))
        {
            return cachedResult;
        }

        var result = CalculateInheritedPermissions(metadataWithPermissions);
        _inheritedPermissionsCache[cacheKey] = result;
        return result;
    }

    public DocumentPermissions GetInheritedPermissionsFromHierarchy(string parentId)
    {
        var cacheKey = $"hierarchy:{parentId}";
        if (_hierarchyCache.TryGetValue(cacheKey, out var cachedResult))
        {
            return cachedResult;
        }

        var result = CalculateInheritedPermissionsFromParentHierarchy(parentId);
        _hierarchyCache[cacheKey] = result;
        return result;
    }

    private bool CalculateViewPermission(DomainMetadataWithPermissions metadataWithPermissions)
    {
        if (IsSuperadmin)
        {
            return true;
        }

        if (!string.IsNullOrEmpty(metadataWithPermissions.Owner) && metadataWithPermissions.Owner == CurrentUserId)
        {
            return true;
        }

        var effectivePermissions = GetEffectivePermissions(metadataWithPermissions);

        if (HasPermission(effectivePermissions.Collaborators, CurrentUserId, true))
        {
            return true;
        }

        return HasPermission(effectivePermissions.Viewers, CurrentUserId, false);
    }

    private bool CalculateCollaboratePermission(DomainMetadataWithPermissions metadataWithPermissions)
    {
        if (IsSuperadmin)
        {
            return true;
        }

        if (!string.IsNullOrEmpty(metadataWithPermissions.Owner) && metadataWithPermissions.Owner == CurrentUserId)
        {
            return true;
        }

        var effectivePermissions = GetEffectivePermissions(metadataWithPermissions);
        return HasPermission(effectivePermissions.Collaborators, CurrentUserId, true);
    }

    private DocumentPermissions CalculateEffectivePermissions(DomainMetadataWithPermissions metadataWithPermissions)
    {
        var effectivePermissions = new DocumentPermissions();
        var inheritedPermissions = GetInheritedPermissions(metadataWithPermissions);
        effectivePermissions.Viewers = ClonePermission(inheritedPermissions.Viewers);
        effectivePermissions.Collaborators = ClonePermission(inheritedPermissions.Collaborators);

        var customPermissions = metadataWithPermissions.Permissions;
        if (customPermissions != null)
        {
            if (HasPermissionsData(customPermissions.Viewers))
            {
                effectivePermissions.Viewers = ClonePermission(customPermissions.Viewers);
            }

            if (HasPermissionsData(customPermissions.Collaborators))
            {
                effectivePermissions.Collaborators = ClonePermission(customPermissions.Collaborators);
            }
        }

        return effectivePermissions;
    }

    private DocumentPermissions CalculateInheritedPermissions(DomainMetadataWithPermissions metadataWithPermissions)
    {
        return metadataWithPermissions switch
        {
            DomainDocumentFolderMetadata folderMetadata => GetInheritedPermissionsFromHierarchy(folderMetadata.Parent),
            DomainDocumentMetadata documentMetadata     => GetInheritedPermissionsFromHierarchy(documentMetadata.Folder),
            _                                           => new DocumentPermissions()
        };
    }

    private DocumentPermissions CalculateInheritedPermissionsFromParentHierarchy(string parentId)
    {
        var viewerPermissions = GetInheritedPermissions(parentId, true);
        var collaboratorPermissions = GetInheritedPermissions(parentId, false);

        return new DocumentPermissions
        {
            Viewers = viewerPermissions ?? new DocumentPermission(), Collaborators = collaboratorPermissions ?? new DocumentPermission()
        };
    }

    private DocumentPermission GetInheritedPermissions(string parentId, bool isViewer)
    {
        if (string.IsNullOrEmpty(parentId) || parentId == ObjectId.Empty.ToString())
        {
            return null;
        }

        var parentFolder = documentFolderMetadataContext.GetSingle(parentId);
        if (parentFolder == null)
        {
            return null;
        }

        var permission = isViewer ? parentFolder.Permissions?.Viewers : parentFolder.Permissions?.Collaborators;
        return HasPermissionsData(permission) ? ClonePermission(permission) : GetInheritedPermissions(parentFolder.Parent, isViewer);
    }

    private bool HasPermission(DocumentPermission permission, string memberId, bool isCollaborator)
    {
        if (permission == null || (permission.Units.Count == 0 && string.IsNullOrEmpty(permission.Rank) && permission.Members.Count == 0))
        {
            return false;
        }

        if (permission.Members.Contains(memberId))
        {
            return true;
        }

        if (permission.Units.Count == 0 && string.IsNullOrEmpty(permission.Rank))
        {
            return false;
        }

        var hasUnitPermission = true;
        var hasRankPermission = true;

        if (permission.Units.Count > 0)
        {
            if (permission.ExpandToSubUnits)
            {
                hasUnitPermission = isCollaborator
                    ? permission.Units.Any(unitId => unitsService.AnyParentHasMember(unitId, memberId) || unitsService.AnyChildHasMember(unitId, memberId))
                    : permission.Units.Any(unitId => unitsService.AnyChildHasMember(unitId, memberId));
            }
            else
            {
                hasUnitPermission = permission.Units.Any(unitId => unitsService.HasMember(unitId, memberId));
            }
        }

        if (!string.IsNullOrEmpty(permission.Rank))
        {
            var account = accountService.GetUserAccount();
            var memberRank = account.Rank;
            hasRankPermission = ranksService.IsSuperiorOrEqual(memberRank, permission.Rank);
        }

        return hasUnitPermission && hasRankPermission;
    }

    private static bool HasPermissionsData(DocumentPermission permission)
    {
        return permission != null && (permission.Units.Count > 0 || !string.IsNullOrEmpty(permission.Rank) || permission.Members.Count > 0);
    }

    private static DocumentPermission ClonePermission(DocumentPermission permission)
    {
        if (permission == null)
        {
            return new DocumentPermission();
        }

        return new DocumentPermission
        {
            Units = [..permission.Units],
            Members = [..permission.Members],
            Rank = permission.Rank ?? string.Empty,
            ExpandToSubUnits = permission.ExpandToSubUnits
        };
    }
}
