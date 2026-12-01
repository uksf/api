using System.IO;
using FluentAssertions;
using UKSF.Api.Core.Configuration;
using Xunit;

namespace UKSF.Api.Core.Tests.Configuration;

public class GithubAppPrivateKeyTests
{
    private const string Pem = "-----BEGIN RSA PRIVATE KEY-----\nAAAA\nBBBB\n-----END RSA PRIVATE KEY-----\n";

    [Fact]
    public void WithoutFile_UsesInlineKey()
    {
        var github = new AppSettings.SecretsConfig.GithubConfig { AppPrivateKey = "inline" };

        github.ResolveAppPrivateKey().Should().Be("inline");
    }

    [Fact]
    public void WithFile_ReadsMultiLineKeyFromFile()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, Pem);
            var github = new AppSettings.SecretsConfig.GithubConfig { AppPrivateKey = "inline", AppPrivateKeyFile = path };

            github.ResolveAppPrivateKey().Should().Be(Pem);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WithMissingFile_Throws()
    {
        var github = new AppSettings.SecretsConfig.GithubConfig { AppPrivateKeyFile = Path.Combine(Path.GetTempPath(), "uksf-missing-key.pem") };

        var act = () => github.ResolveAppPrivateKey();

        act.Should().Throw<FileNotFoundException>();
    }
}
