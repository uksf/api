using System.Net;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Core.Services;

public static class NotificationEmail
{
    public static string Title(NotificationKind? kind)
    {
        return kind switch
        {
            NotificationKind.NewReply             => "New reply",
            NotificationKind.ReviewNeeded         => "Review needed",
            NotificationKind.ReviewOverridden     => "Review overridden",
            NotificationKind.ReviewNoLongerNeeded => "Review no longer needed",
            NotificationKind.AssignmentChanged    => "Assignment changed",
            NotificationKind.Recruitment          => "Recruitment",
            NotificationKind.Application          => "Application",
            NotificationKind.MedicAttachment      => "Medic attachment",
            NotificationKind.Membership           => "Membership",
            NotificationKind.Test                 => "Test",
            _                                     => "Notification"
        };
    }

    public static Dictionary<string, string> Substitutions(DomainNotification notification, string link)
    {
        var hasQuote = !string.IsNullOrEmpty(notification.Quote);
        var hasLink = !string.IsNullOrEmpty(link);
        return new Dictionary<string, string>
        {
            ["title"] = Title(notification.Kind),
            ["sentence"] = Sentence(notification),
            ["quote"] = hasQuote ? WebUtility.HtmlEncode(notification.Quote) : "",
            ["quoteStyle"] = hasQuote ? "" : "display:none",
            ["link"] = link ?? "",
            ["actionStyle"] = hasLink ? "" : "display:none"
        };
    }

    public static string Sentence(DomainNotification notification)
    {
        var structured = notification.Kind is not null ||
                         !string.IsNullOrEmpty(notification.Actor) ||
                         !string.IsNullOrEmpty(notification.Subject) ||
                         !string.IsNullOrEmpty(notification.Quote);
        if (!structured)
        {
            return WebUtility.HtmlEncode(notification.Message ?? "").Replace("\n", "<br>");
        }

        var text = notification.Message ?? "";
        if (!string.IsNullOrEmpty(notification.Quote))
        {
            text = StripQuote(text, notification.Quote);
        }

        text = text.Trim().TrimEnd(':').Trim();
        var encoded = WebUtility.HtmlEncode(text).Replace("\n", "<br>");
        foreach (var name in new[] { notification.Actor, notification.Subject }.Where(x => !string.IsNullOrEmpty(x)).OrderByDescending(x => x.Length))
        {
            var encodedName = WebUtility.HtmlEncode(name);
            encoded = encoded.Replace(encodedName, $"<b class=\"nm\">{encodedName}</b>");
        }

        return encoded;
    }

    private static string StripQuote(string message, string quote)
    {
        var text = message.Replace($"\n\"{quote}\"", "").Replace($"\"{quote}\"", "");
        if (quote.Length > 0)
        {
            var please = ". Please " + char.ToLowerInvariant(quote[0]) + quote[1..];
            text = text.Replace(please, "");
        }

        return text;
    }
}
