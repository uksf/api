using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Options;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;

namespace UKSF.Api.Core.Queries;

public interface IGetEmailTemplateQuery
{
    Task<string> ExecuteAsync(GetEmailTemplateQueryArgs args);
}

public class GetEmailTemplateQueryArgs
{
    public GetEmailTemplateQueryArgs(string templateName, Dictionary<string, string> substitutions, DateTime? renderedAt = null)
    {
        TemplateName = templateName;
        Substitutions = substitutions;
        RenderedAt = renderedAt;
    }

    public DateTime? RenderedAt { get; }
    public string TemplateName { get; }
    public Dictionary<string, string> Substitutions { get; }
}

public class GetEmailTemplateQuery : IGetEmailTemplateQuery
{
    private readonly IOptions<AppSettings> _appSettings;
    private readonly IFileContext _fileContext;
    private readonly ConcurrentDictionary<string, string> _templateCache = new();

    public GetEmailTemplateQuery(IFileContext fileContext, IOptions<AppSettings> appSettings = null)
    {
        _fileContext = fileContext;
        _appSettings = appSettings;
    }

    public async Task<string> ExecuteAsync(GetEmailTemplateQueryArgs args)
    {
        var useNew = _appSettings?.Value.Emails?.UseNewTemplates == true;
        var cacheKey = useNew ? $"{args.TemplateName}:new" : args.TemplateName;
        if (!_templateCache.TryGetValue(cacheKey, out var templateContent))
        {
            templateContent = await GetTemplateContent(args.TemplateName, useNew);
            _templateCache[cacheKey] = templateContent;
        }

        var substitutions = new Dictionary<string, string>(args.Substitutions)
        {
            ["randomness"] = (args.RenderedAt ?? DateTime.UtcNow).ToString(CultureInfo.InvariantCulture)
        };

        return substitutions.Aggregate(templateContent, (current, substitution) => current.Replace($"${substitution.Key}$", substitution.Value));
    }

    private async Task<string> GetTemplateContent(string templateName, bool useNew)
    {
        var fileName = useNew ? $"{templateName}NewTemplatePremailed.html" : $"{templateName}TemplatePremailed.html";
        var templatePath = _fileContext.AppDirectory + $"/EmailHtmlTemplates/Premailed/{fileName}";

        if (!_fileContext.Exists(templatePath))
        {
            throw new ArgumentException($"Cannot find an email template named {templateName}");
        }

        return await _fileContext.ReadAllText(templatePath);
    }
}

public class TemplatedEmailNames
{
    public static string ResetPasswordTemplate = "ResetPassword";
    public static string AccountConfirmationTemplate = "AccountConfirmation";
    public static string NotificationTemplate = "Notification";
}
