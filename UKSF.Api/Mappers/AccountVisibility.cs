using UKSF.Api.Core;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Mappers;

public static class AccountVisibility
{
    public static Account ForViewer(Account account, string viewerId, Func<string, bool> hasPermission)
    {
        if (account is null || account.Id == viewerId)
        {
            return account;
        }

        var seesContact = hasPermission(Permissions.Nco) || hasPermission(Permissions.Admin);
        var admin = hasPermission(Permissions.Admin);
        var recruiter = hasPermission(Permissions.Recruiter) || admin;
        var seesNotes = hasPermission(Permissions.Personnel) || hasPermission(Permissions.Nco) || hasPermission(Permissions.Recruiter) || admin;

        if (!seesContact)
        {
            account.Email = null;
            account.Steamname = null;
        }

        if (!seesNotes && account.ServiceRecord is not null)
        {
            account.ServiceRecord = account.ServiceRecord.Select(entry => new ServiceRecordEntry { Occurence = entry.Occurence, Timestamp = entry.Timestamp })
                                           .ToList();
        }

        if (!admin)
        {
            account.Settings = null;
        }

        if (!recruiter)
        {
            account.Application = null;
            account.ArmaExperience = null;
            account.Background = null;
            account.MilitaryExperience = false;
            account.Reference = null;
            account.RolePreferences = null;
            account.UnitsExperience = null;
        }

        account.Dob = default;
        account.DiscordId = null;
        account.TeamspeakIdentities = null;
        return account;
    }
}
