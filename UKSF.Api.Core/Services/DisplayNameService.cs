using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Core.Services;

public interface IDisplayNameService
{
    string GetDisplayName(string id);
    string GetDisplayName(DomainAccount account);
    Dictionary<string, string> GetDisplayNames(IReadOnlyCollection<DomainAccount> accounts);
    string GetDisplayNameWithoutRank(string id);
    string GetDisplayNameWithoutRank(DomainAccount account);
}

public class DisplayNameService(IAccountContext accountContext, IRanksContext ranksContext) : IDisplayNameService
{
    public string GetDisplayName(string id)
    {
        var account = accountContext.GetSingle(id);

        return account switch
        {
            null => id,
            _    => GetDisplayName(account)
        };
    }

    public string GetDisplayName(DomainAccount account)
    {
        return GetDisplayName(account, ranksContext.GetSingle);
    }

    public Dictionary<string, string> GetDisplayNames(IReadOnlyCollection<DomainAccount> accounts)
    {
        var ranks = accounts.Any(x => !string.IsNullOrEmpty(x.Rank)) ? ranksContext.Get().ToList() : [];
        return accounts.ToDictionary(x => x.Id, x => GetDisplayName(x, rank => ranks.FirstOrDefault(y => y.Id == rank || y.Name == rank)));
    }

    private static string GetDisplayName(DomainAccount account, Func<string, DomainRank> findRank)
    {
        return account switch
        {
            _ when string.IsNullOrEmpty(account?.Lastname) => "Guest",
            { MembershipState: MembershipState.Server }    => FormatDisplayName(account.Lastname, account.Firstname),
            _                                              => FormatDisplayName(account.Lastname, account.Firstname, account.Rank, findRank)
        };
    }

    public string GetDisplayNameWithoutRank(string id)
    {
        var account = accountContext.GetSingle(id);

        return account switch
        {
            null => id,
            _    => GetDisplayNameWithoutRank(account)
        };
    }

    public string GetDisplayNameWithoutRank(DomainAccount account)
    {
        return account switch
        {
            _ when string.IsNullOrEmpty(account?.Lastname) => "Guest",
            _                                              => FormatDisplayName(account.Lastname, account.Firstname)
        };
    }

    private static string FormatDisplayName(string lastName, string firstName, string rank = null, Func<string, DomainRank> findRank = null)
    {
        if (!string.IsNullOrEmpty(rank))
        {
            var rankObj = findRank(rank);
            if (rankObj == null)
            {
                return $"{lastName}.{firstName[0]}";
            }

            var rankAbbreviation = rankObj.Abbreviation;
            return $"{rankAbbreviation}.{lastName}.{firstName[0]}";
        }

        return $"{lastName}.{firstName[0]}";
    }
}
