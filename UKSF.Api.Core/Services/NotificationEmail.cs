using System.Net;
using System.Text.RegularExpressions;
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
        var quote = WebUtility.HtmlEncode(notification.Quote ?? "");
        if (notification.Kind == NotificationKind.NewReply && quote.Length > 0)
        {
            quote = $"“{quote}”";
        }

        var encodedLink = Uri.TryCreate(link, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? WebUtility.HtmlEncode(link)
            : null;
        return new Dictionary<string, string>
        {
            ["title"] = Title(notification.Kind),
            ["sentence"] = Sentence(notification),
            ["quoteBlock"] = quote.Length == 0
                ? ""
                : $"""
                   <table role="presentation" width="100%" class="qt" style="background:#f5f0e6;border:1px solid rgba(22,18,10,.18);border-radius:8px;border-spacing:0;margin:0 0 18px;">
                   <tr><td class="qt" style="padding:18px 20px;color:#16120a;font-size:16px;line-height:1.55;font-family:Archivo,Helvetica,Arial,sans-serif;">{quote}</td></tr>
                   </table>
                   """,
            ["actionBlock"] = encodedLink is null
                ? ""
                : $"""
                   <p style="margin:0 0 18px;"><a class="bt" href="{encodedLink}" style="display:inline-block;background:#fec400;color:#16120a;font-size:16px;font-weight:700;text-decoration:none;border-radius:6px;padding:14px 28px;">Open on UKSF</a></p>
                   <p class="mu" style="margin:0 0 18px;color:#6b6355;font-size:13.5px;line-height:1.5;word-break:break-all;">Or open this link: <a class="lk" href="{encodedLink}" style="color:#8a6a00;text-decoration:none;">{encodedLink}</a></p>
                   """
        };
    }

    public static string Sentence(DomainNotification notification)
    {
        if (notification.Kind is null)
        {
            return WebUtility.HtmlEncode(notification.Message ?? "").Replace("\n", "<br>");
        }

        var text = notification.Message ?? "";
        if (!string.IsNullOrEmpty(notification.Quote))
        {
            text = StripQuote(text, notification.Quote);
        }

        text = text.Trim().TrimEnd(':').Trim();
        text = notification.Kind switch
        {
            NotificationKind.ReviewNeeded         => text.Replace(" requires your review", " needs your review"),
            NotificationKind.ReviewOverridden     => text.Replace(" was overriden by ", " was overridden by "),
            NotificationKind.ReviewNoLongerNeeded => text.Replace(" is no longer required as ", " is no longer needed because "),
            NotificationKind.Application          => text.Replace(" was Accepted by ", " was accepted by ").Replace(" was Rejected by ", " was rejected by "),
            _                                     => text
        };
        if (!string.IsNullOrEmpty(notification.Subject))
        {
            text = text.Replace(notification.Subject + "'s ", notification.Subject + "’s ");
        }

        var encoded = WebUtility.HtmlEncode(text).Replace("\n", "<br>");
        var names = new[] { notification.Actor, notification.Subject }.Where(x => !string.IsNullOrEmpty(x))
                                                                      .OrderByDescending(x => x.Length)
                                                                      .Select(x => Regex.Escape(WebUtility.HtmlEncode(x)))
                                                                      .ToArray();
        return names.Length == 0 ? encoded : Regex.Replace(encoded, string.Join("|", names), match => $"<b class=\"nm\">{match.Value}</b>");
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
