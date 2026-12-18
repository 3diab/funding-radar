#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text;

namespace FundingRadar.Api.Services;

internal sealed record DigestOpportunity(string Title, string SourceName, string? SourceUrl,
    DateTime? Deadline, bool DeadlineDateOnly, double? MatchScore);

internal sealed record DigestContent(string Subject, string PlainText, string Html)
{
    internal const string LogoId = "funding-radar-3di-logo";
    private const string Inbox = "https://fundingradar.node2.3dinteractive.cloud/";
    private static readonly CultureInfo Swedish = CultureInfo.GetCultureInfo("sv-SE");

    internal static DigestContent Create(DateTime since, DateTime cutoff,
        IReadOnlyList<DigestOpportunity> opportunities, bool test = false,
        IReadOnlyList<DigestOpportunity>? upcoming = null)
    {
        var localStart = TimeZoneInfo.ConvertTimeFromUtc(since, DigestMail.Stockholm);
        var localEnd = TimeZoneInfo.ConvertTimeFromUtc(cutoff, DigestMail.Stockholm);
        var period = $"{localStart.ToString("d MMM", Swedish)}–{localEnd.ToString("d MMM yyyy", Swedish)}";
        var heading = test ? "Testutskick" : "Veckans utlysningar";
        var count = opportunities.Count;
        var summary = count == 1 ? "1 ny utlysning" : $"{count} nya utlysningar";
        var plain = new StringBuilder()
            .AppendLine($"3D Interactive | Funding Radar")
            .AppendLine(heading).AppendLine(period).AppendLine(summary).AppendLine();
        var cards = new StringBuilder();

        if (count == 0)
        {
            const string empty = "Inga nya utlysningar hittades under perioden.";
            plain.AppendLine(empty).AppendLine();
            cards.Append($"""
                <p style="margin:0;padding:16px;background-color:#f1f0eb;color:#1e222a">{empty}</p>
                """);
        }

        foreach (var item in opportunities)
        {
            var deadline = item.Deadline is DateTime value
                ? TimeZoneInfo.ConvertTimeFromUtc(value, DigestMail.Stockholm)
                    .ToString(item.DeadlineDateOnly ? "d MMM yyyy" : "d MMM yyyy 'kl.' HH:mm", Swedish)
                : null;
            var match = item.MatchScore is double score ? $"{Math.Round(score)} %" : null;
            var url = Uri.TryCreate(item.SourceUrl, UriKind.Absolute, out var source) &&
                source.Scheme == Uri.UriSchemeHttps && source.Host != "data.vinnova.se"
                ? source.AbsoluteUri : null;

            plain.AppendLine(item.Title).AppendLine(item.SourceName);
            if (deadline != null) plain.AppendLine($"Sista ansökningsdag: {deadline}");
            if (match != null) plain.AppendLine($"Matchning: {match}");
            if (url != null) plain.AppendLine(url);
            plain.AppendLine();

            cards.Append($"""
                <table role="presentation" width="100%" cellspacing="0" cellpadding="0" border="0" style="border-top:1px solid #dde7e6">
                  <tr><td style="padding:18px 0;color:#1e222a;font-family:Arial,sans-serif">
                    <p style="margin:0 0 5px;color:#5e5b55;font-size:13px;font-weight:bold">{Encode(item.SourceName)}</p>
                    <h3 style="margin:0 0 8px;color:#1f4e5a;font-size:19px;line-height:1.35">{Encode(item.Title)}</h3>
                """);
            if (deadline != null)
                cards.Append($"""<p style="margin:0 0 4px;font-size:14px">Sista ansökningsdag: {Encode(deadline)}</p>""");
            if (match != null)
                cards.Append($"""<p style="margin:0 0 4px;font-size:14px">Matchning: <strong>{Encode(match)}</strong></p>""");
            if (url != null)
                cards.Append($"""<p style="margin:10px 0 0;font-size:14px"><a href="{Encode(url)}" style="color:#1f4e5a;font-weight:bold">Öppna hos {Encode(item.SourceName)}</a></p>""");
            cards.Append("</td></tr></table>");
        }

        if (upcoming is { Count: > 0 })
        {
            string? When(DigestOpportunity item) => item.Deadline is DateTime value
                ? TimeZoneInfo.ConvertTimeFromUtc(value, DigestMail.Stockholm)
                    .ToString(item.DeadlineDateOnly ? "d MMM" : "d MMM 'kl.' HH:mm", Swedish)
                : null;

            plain.AppendLine("KOMMANDE DEADLINES");
            foreach (var item in upcoming)
                plain.AppendLine($"- {item.Title} ({item.SourceName}): {When(item) ?? "okänd dag"}");
            plain.AppendLine();

            cards.Append($"""
                <h2 style="margin:26px 0 10px;color:#1f4e5a;font-size:22px;line-height:1.25">Kommande deadlines</h2>
            """);
            foreach (var item in upcoming)
                cards.Append($"""
                    <table role="presentation" width="100%" cellspacing="0" cellpadding="0" border="0" style="border-top:1px solid #dde7e6">
                      <tr><td style="padding:14px 0;color:#1e222a;font-family:Arial,sans-serif">
                        <p style="margin:0;color:#5e5b55;font-size:13px;font-weight:bold">{Encode(item.SourceName)} · {Encode(When(item) ?? "okänd dag")}</p>
                        <h3 style="margin:4px 0 0;color:#1f4e5a;font-size:17px;line-height:1.35">{Encode(item.Title)}</h3>
                      </td></tr>
                    </table>
                """);
        }

        plain.AppendLine($"Öppna inkorgen: {Inbox}");
        var html = $"""
            <!doctype html>
            <html lang="sv">
            <head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Funding Radar</title></head>
            <body style="margin:0;padding:0;background-color:#f1f0eb;color:#1e222a;font-family:Arial,sans-serif">
              <table role="presentation" width="100%" cellspacing="0" cellpadding="0" border="0" bgcolor="#f1f0eb">
                <tr><td align="center" style="padding:24px 12px">
                  <table role="presentation" width="100%" cellspacing="0" cellpadding="0" border="0" bgcolor="#ffffff" style="max-width:620px">
                    <tr><td bgcolor="#1f4e5a" style="padding:28px 24px;color:#ffffff;border-top:5px solid #f7931e">
                      <table role="presentation" cellspacing="0" cellpadding="0" border="0">
                        <tr>
                          <td valign="middle"><img src="cid:{LogoId}" alt="3DI" width="48" height="33" style="display:block;border:0;border-radius:4px;background-color:#ffffff;color:#1e222a"></td>
                          <td valign="middle" style="padding-left:10px;color:#ffffff;font-family:Arial,sans-serif;font-size:15px;font-weight:bold">3D Interactive</td>
                        </tr>
                      </table>
                      <h1 style="margin:24px 0 6px;font-size:36px;line-height:1.1;color:#ffffff">Funding Radar<span style="color:#f7931e">.</span></h1>
                      <p style="margin:0;color:#dde7e6;font-size:16px">{heading} · {Encode(period)}</p>
                    </td></tr>
                    <tr><td style="padding:24px">
                      <h2 style="margin:0 0 14px;color:#1f4e5a;font-size:24px;line-height:1.25">{summary}</h2>
                      {cards}
                      <table role="presentation" cellspacing="0" cellpadding="0" border="0" style="margin-top:20px">
                        <tr><td bgcolor="#1f4e5a" style="border-radius:4px">
                          <a href="{Inbox}" style="display:inline-block;padding:12px 18px;border:1px solid #1f4e5a;color:#ffffff;font-size:15px;font-weight:bold;text-decoration:none">Öppna inkorgen</a>
                        </td></tr>
                      </table>
                    </td></tr>
                    <tr><td bgcolor="#dde7e6" style="padding:15px 24px;color:#1f4e5a;font-size:13px">Finansieringsbevakning från 3D Interactive</td></tr>
                  </table>
                </td></tr>
              </table>
            </body>
            </html>
            """;

        var subject = $"Funding Radar – {(test ? "testutskick" : "veckosammanfattning")} {localEnd:yyyy-MM-dd}";
        return new DigestContent(subject, plain.ToString(), html);
    }

    private static string Encode(string value) => WebUtility.HtmlEncode(value);
}
