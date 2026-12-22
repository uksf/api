namespace UKSF.Api.Core.Configuration;

public static class WebOrigin
{
    public static bool TryCanonicalise(string value, out string origin)
    {
        origin = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var raw = value.Trim();
        if (raw.Contains('@') ||
            raw.Contains('\\') ||
            raw.Contains('?') ||
            raw.Contains('#') ||
            raw.Contains('\0') ||
            raw.Contains("%00", StringComparison.OrdinalIgnoreCase) ||
            raw.Any(char.IsControl))
        {
            return false;
        }

        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        if (uri.AbsolutePath is not ("/" or "") || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        var https = uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        var loopbackHttp = uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) && uri.IsLoopback;
        if (!https && !loopbackHttp)
        {
            return false;
        }

        if (string.IsNullOrEmpty(uri.Host) || uri.HostNameType == UriHostNameType.Unknown)
        {
            return false;
        }

        var host = uri.HostNameType == UriHostNameType.IPv6 ? $"[{uri.Host}]" : uri.IdnHost;
        var port = uri.IsDefaultPort ? "" : $":{uri.Port}";
        origin = $"{uri.Scheme}://{host}{port}";
        return true;
    }

    public static string[] CanonicaliseAll(IEnumerable<string> values)
    {
        var origins = new List<string>();
        foreach (var value in values ?? [])
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            if (!TryCanonicalise(value, out var origin))
            {
                throw new InvalidOperationException($"Invalid web origin '{value}'.");
            }

            origins.Add(origin);
        }

        return origins.ToArray();
    }
}
