namespace UKSF.Api.Core.Configuration;

public class AppSettings
{
    public string Environment { get; set; }
    public string LogsPath { get; set; }
    public string WebUrl { get; set; }
    public string ApiUrl { get; set; }
    public string RedirectUrl { get; set; }
    public string RedirectApiUrl { get; set; }
    public string SyntheticLockPath { get; set; } = "/run/uksf-arma/synthetic.lock";
    public WebConfig Web { get; set; } = new();
    public PasskeysConfig Passkeys { get; set; } = new();
    public EmailsConfig Emails { get; set; } = new();
    public FundingConfig Funding { get; set; }
    public ConnectionStringsConfig ConnectionStrings { get; set; }
    public SecretsConfig Secrets { get; set; }

    public string WebLink(string path)
    {
        var webUrl = string.IsNullOrWhiteSpace(WebUrl) ? "http://localhost:4200" : WebUrl.TrimEnd('/');
        return $"{webUrl}/{path.TrimStart('/')}";
    }

    public string[] CorsOrigins()
    {
        string[] localFrontends = Environment switch
        {
            "Development" => ["http://localhost:4200", "http://localhost:4300"],
            "Production"  => [],
            _             => null
        };
        if (localFrontends is null)
        {
            return [];
        }

        return WebOrigin.CanonicaliseAll(localFrontends.Concat(new[] { WebUrl, ApiUrl }.Concat(Web.AllowedOrigins)));
    }

    public class WebConfig
    {
        public string[] AllowedOrigins { get; set; } = [];
    }

    public class PasskeysConfig
    {
        public string RpId { get; set; }
    }

    public class EmailsConfig
    {
        public bool UseNewTemplates { get; set; }
    }

    public class FundingConfig
    {
        public const int DefaultMonthlyTargetPence = 10000;

        public int MonthlyTargetPence { get; set; }
        public string Receiver { get; set; }
        public bool Sandbox { get; set; }
        public string DonateUrl { get; set; }
        public string PayerKey { get; set; }

        public int TargetPence()
        {
            return MonthlyTargetPence > 0 ? MonthlyTargetPence : DefaultMonthlyTargetPence;
        }

        public bool HasReceiver()
        {
            return !string.IsNullOrWhiteSpace(Receiver);
        }
    }

    public class ConnectionStringsConfig
    {
        public string Database { get; set; }
    }

    public class SecretsConfig
    {
        public string TokenKey { get; set; }
        public DiscordConfig Discord { get; set; }
        public GithubConfig Github { get; set; }
        public EmailConfig Email { get; set; }
        public SteamCmdConfig SteamCmd { get; set; }
        public TeamspeakQueryConfig TeamspeakQuery { get; set; }

        public class DiscordConfig
        {
            public string ClientId { get; set; }
            public string ClientSecret { get; set; }
            public string BotToken { get; set; }
        }

        public class GithubConfig
        {
            public string WebhookSecret { get; set; }
            public string AppPrivateKey { get; set; }
            public string AppPrivateKeyFile { get; set; }

            public string ResolveAppPrivateKey()
            {
                return string.IsNullOrWhiteSpace(AppPrivateKeyFile) ? AppPrivateKey : File.ReadAllText(AppPrivateKeyFile);
            }
        }

        public class EmailConfig
        {
            public string Username { get; set; }
            public string Password { get; set; }
        }

        public class SteamCmdConfig
        {
            public string Username { get; set; }
            public string Password { get; set; }
            public string SharedSecret { get; set; }
        }

        public class TeamspeakQueryConfig
        {
            public string Host { get; set; }
            public int? Port { get; set; }
            public int? ServerPort { get; set; }
            public string Username { get; set; }
            public string Password { get; set; }
        }
    }
}
