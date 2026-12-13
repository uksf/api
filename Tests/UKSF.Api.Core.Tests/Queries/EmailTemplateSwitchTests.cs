using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Queries;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Core.Tests.Queries;

public class EmailTemplateSwitchTests
{
    private static readonly DateTime RenderedAt = new(2026, 3, 14, 12, 30, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Setting_off_matches_old_template_byte_for_byte()
    {
        var oldPath = RepoFile("UKSF.Api.Core/EmailHtmlTemplates/Premailed/NotificationTemplatePremailed.html");
        var oldTemplate = await File.ReadAllTextAsync(oldPath);
        var message = "Hi<br><a href='https://uk-sf.co.uk/units'>https://uk-sf.co.uk/units</a>";
        var substitutions = new Dictionary<string, string> { { "message", message } };
        var files = new Mock<IFileContext>();
        files.Setup(x => x.AppDirectory).Returns("/app");
        files.Setup(x => x.Exists("/app/EmailHtmlTemplates/Premailed/NotificationTemplatePremailed.html")).Returns(true);
        files.Setup(x => x.ReadAllText("/app/EmailHtmlTemplates/Premailed/NotificationTemplatePremailed.html")).ReturnsAsync(oldTemplate);
        var query = new GetEmailTemplateQuery(files.Object, Options.Create(new AppSettings()));

        var rendered = await query.ExecuteAsync(new GetEmailTemplateQueryArgs("Notification", substitutions, RenderedAt));

        var expected = new Dictionary<string, string>(substitutions) { ["randomness"] = RenderedAt.ToString(CultureInfo.InvariantCulture) }.Aggregate(
            oldTemplate,
            (current, pair) => current.Replace($"${pair.Key}$", pair.Value)
        );
        rendered.Should().Be(expected);
        rendered.Should().Contain(message);
        files.Verify(x => x.Exists("/app/EmailHtmlTemplates/Premailed/NotificationNewTemplatePremailed.html"), Times.Never);
    }

    [Fact]
    public async Task Setting_on_renders_title_names_quote_button_and_written_url()
    {
        var template = await File.ReadAllTextAsync(RepoFile("UKSF.Api.Core/EmailHtmlTemplates/Premailed/NotificationNewTemplatePremailed.html"));
        var link = "https://uk-sf.co.uk/recruitment/6758a3f1c2e94b0d1a7f3e52";
        var notification = new DomainNotification
        {
            Kind = NotificationKind.NewReply,
            Actor = "Sgt.Holloway.P",
            Message = "Sgt.Holloway.P replied to a comment:\n\"Welcome aboard\"",
            Quote = "Welcome aboard"
        };
        var files = new Mock<IFileContext>();
        files.Setup(x => x.AppDirectory).Returns("/app");
        files.Setup(x => x.Exists("/app/EmailHtmlTemplates/Premailed/NotificationNewTemplatePremailed.html")).Returns(true);
        files.Setup(x => x.ReadAllText("/app/EmailHtmlTemplates/Premailed/NotificationNewTemplatePremailed.html")).ReturnsAsync(template);
        var query = new GetEmailTemplateQuery(
            files.Object,
            Options.Create(new AppSettings { Emails = new AppSettings.EmailsConfig { UseNewTemplates = true } })
        );

        var rendered = await query.ExecuteAsync(new GetEmailTemplateQueryArgs("Notification", NotificationEmail.Substitutions(notification, link), RenderedAt));

        rendered.Should().Contain("New reply");
        rendered.Should().Contain("<b class=\"nm\">Sgt.Holloway.P</b>");
        rendered.Should().Contain("Welcome aboard");
        rendered.Should().Contain($"href=\"{link}\"");
        rendered.Should().Contain($">{link}</a>");
        rendered.Should().NotContain("$");
        rendered.Should().Contain("prefers-color-scheme: dark");
        rendered.Should().NotContain("facebook");
    }

    [Fact]
    public async Task Setting_on_reset_and_confirm_include_expiry_and_ignore_copy()
    {
        var renderedAt = RenderedAt.ToString(CultureInfo.InvariantCulture);
        var reset = await RenderNew(
            "ResetPassword",
            new Dictionary<string, string> { { "reset", "https://uk-sf.co.uk/login?reset=6758a3f1c2e94b0d1a7f3e52" } }
        );
        var confirm = await RenderNew("AccountConfirmation", new Dictionary<string, string> { { "code", "6758a3f1c2e94b0d1a7f3e52" } });

        reset.Should().Contain("Reset your password");
        reset.Should().Contain("We received a request to reset the password");
        reset.Should().Contain("Choose a new password");
        reset.Should().Contain("href=\"https://uk-sf.co.uk/login?reset=6758a3f1c2e94b0d1a7f3e52\"");
        reset.Should().Contain(">https://uk-sf.co.uk/login?reset=6758a3f1c2e94b0d1a7f3e52</a>");
        reset.Should().Contain("This link expires in 30 minutes");
        reset.Should().Contain("ignore this email and nothing changes");
        reset.Should().Contain(renderedAt);
        reset.Should().NotContain("$");
        confirm.Should().Contain("Paste this code into the Email step");
        confirm.Should().Contain("6758a3f1c2e94b0d1a7f3e52");
        confirm.Should().Contain("This code expires in 30 minutes");
        confirm.Should().Contain("ignore this email and nothing changes");
        confirm.Should().NotContain("$");

        var samples = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".agent-scratch", "email-samples");
        Directory.CreateDirectory(samples);
        await File.WriteAllTextAsync(Path.Combine(samples, "reset.html"), reset);
        await File.WriteAllTextAsync(Path.Combine(samples, "confirm.html"), confirm);
        await File.WriteAllTextAsync(
            Path.Combine(samples, "notification-reply.html"),
            await RenderNew(
                "Notification",
                NotificationEmail.Substitutions(
                    new DomainNotification
                    {
                        Kind = NotificationKind.NewReply,
                        Actor = "Sgt.Holloway.P",
                        Message = "Sgt.Holloway.P replied to a comment:\n\"Welcome aboard\"",
                        Quote = "Welcome aboard"
                    },
                    "https://uk-sf.co.uk/recruitment/6758a3f1c2e94b0d1a7f3e52"
                )
            )
        );
        await File.WriteAllTextAsync(
            Path.Combine(samples, "notification-plain.html"),
            await RenderNew("Notification", NotificationEmail.Substitutions(new DomainNotification { Message = "A plain notice" }, null))
        );
    }

    private static async Task<string> RenderNew(string name, Dictionary<string, string> substitutions)
    {
        var template = await File.ReadAllTextAsync(RepoFile($"UKSF.Api.Core/EmailHtmlTemplates/Premailed/{name}NewTemplatePremailed.html"));
        var files = new Mock<IFileContext>();
        files.Setup(x => x.AppDirectory).Returns("/app");
        files.Setup(x => x.Exists($"/app/EmailHtmlTemplates/Premailed/{name}NewTemplatePremailed.html")).Returns(true);
        files.Setup(x => x.ReadAllText($"/app/EmailHtmlTemplates/Premailed/{name}NewTemplatePremailed.html")).ReturnsAsync(template);
        var query = new GetEmailTemplateQuery(
            files.Object,
            Options.Create(new AppSettings { Emails = new AppSettings.EmailsConfig { UseNewTemplates = true } })
        );
        return await query.ExecuteAsync(new GetEmailTemplateQueryArgs(name, substitutions, RenderedAt));
    }

    private static string RepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "UKSF.Api.sln")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir!.FullName, relative.Replace('/', Path.DirectorySeparatorChar));
    }
}
