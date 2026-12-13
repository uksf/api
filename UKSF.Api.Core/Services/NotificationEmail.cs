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
        var actor = Name(notification.Actor);
        var subject = Name(notification.Subject);
        var detail = string.IsNullOrEmpty(notification.Detail) ? null : Encode(notification.Detail);
        var sentence = notification.Kind switch
        {
            NotificationKind.NewReply when actor != null => $"{actor} replied to a comment",
            NotificationKind.ReviewNeeded when actor != null && detail != null =>
                $"{actor} needs your review on {detail}{(subject == null ? "" : $" for {subject}")}",
            NotificationKind.ReviewOverridden when actor != null && subject != null && detail != null =>
                $"Your review on {detail} for {subject} was overridden by {actor}",
            NotificationKind.ReviewNoLongerNeeded when subject != null && notification.Detail == "LOA" =>
                $"Your review for {subject}’s LOA is no longer needed because they deleted their LOA",
            NotificationKind.Membership when subject != null && actor != null => $"{subject}’s membership was reinstated by {actor}",
            NotificationKind.Application => ApplicationSentence(actor, subject, notification.Detail),
            NotificationKind.AssignmentChanged or NotificationKind.Recruitment or NotificationKind.MedicAttachment or NotificationKind.Test => detail,
            _ => null
        };
        return sentence ?? Encode(notification.Message ?? "");
    }

    private static string ApplicationSentence(string actor, string subject, string detail)
    {
        return detail switch
        {
            "assigned" when subject != null                                                 => $"You have been assigned {subject}’s application",
            "assignedOther" when actor != null && subject != null                           => $"{actor} has been assigned {subject}’s application",
            "transferred" when subject != null                                              => $"{subject}’s application has been transferred to you",
            "updated" when actor != null                                                    => $"{actor} updated their application",
            "accepted" or "rejected" or "reactivated" when actor != null && subject != null => $"{subject}’s application was {detail} by {actor}",
            _                                                                               => null
        };
    }

    private static string Name(string value) => string.IsNullOrEmpty(value) ? null : $"<b class=\"nm\">{Encode(value)}</b>";

    private static string Encode(string value) => value == null ? null : WebUtility.HtmlEncode(value).Replace("\n", "<br>");
}
