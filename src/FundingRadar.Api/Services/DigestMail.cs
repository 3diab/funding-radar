#nullable enable

using System;
using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;

namespace FundingRadar.Api.Services;

public class DigestMail(IConfiguration configuration)
{
    internal static readonly TimeZoneInfo Stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");
    private readonly IConfigurationSection _smtp = configuration.GetSection("Smtp");

    public bool Configured => !string.IsNullOrWhiteSpace(_smtp["Host"]) &&
        MailAddress.TryCreate(_smtp["From"], out _) &&
        int.TryParse(_smtp["Port"], NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and <= 65535 &&
        (string.IsNullOrEmpty(_smtp["Username"]) || !string.IsNullOrEmpty(_smtp["Password"]));

    public static DateTime LatestCutoff(DateTime utcNow)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(utcNow, Stockholm);
        var sunday = local.Date.AddDays(-(int)local.DayOfWeek).AddHours(20);
        if (sunday > local) sunday = sunday.AddDays(-7);
        return TimeZoneInfo.ConvertTimeToUtc(sunday, Stockholm);
    }

    public static DateTime PreviousCutoff(DateTime utcCutoff) => ShiftCutoff(utcCutoff, -7);
    public static DateTime NextCutoff(DateTime utcNow) => ShiftCutoff(LatestCutoff(utcNow), 7);

    private static DateTime ShiftCutoff(DateTime utcCutoff, int days) =>
        TimeZoneInfo.ConvertTimeToUtc(TimeZoneInfo.ConvertTimeFromUtc(utcCutoff, Stockholm).AddDays(days), Stockholm);

    internal async Task SendAsync(string recipient, DigestContent content, CancellationToken cancellationToken)
    {
        using var message = new MailMessage(_smtp["From"]!, recipient)
        {
            Subject = content.Subject,
            SubjectEncoding = Encoding.UTF8
        };
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(
            content.PlainText, Encoding.UTF8, MediaTypeNames.Text.Plain));
        var html = AlternateView.CreateAlternateViewFromString(content.Html, Encoding.UTF8, MediaTypeNames.Text.Html);
        message.AlternateViews.Add(html);
        var logo = typeof(DigestMail).Assembly.GetManifestResourceStream("FundingRadar.EmailLogo")
            ?? throw new InvalidOperationException("Funding Radar email logo is missing.");
        html.LinkedResources.Add(new LinkedResource(logo, "image/png")
        {
            ContentId = DigestContent.LogoId,
            TransferEncoding = TransferEncoding.Base64
        });
        await SendMessageAsync(message, cancellationToken);
    }

    internal virtual async Task SendGuestInvitationAsync(string recipient, Uri link, bool recovery, CancellationToken token)
    {
        using var message = new MailMessage(_smtp["From"]!, recipient)
        {
            Subject = recovery ? "Återställ ditt gästkonto i Funding Radar" : "Inbjudan till Funding Radar",
            SubjectEncoding = Encoding.UTF8,
            Body = $"Öppna länken inom 48 timmar och ställ in lösenord och autentiseringsapp:\n\n{link.AbsoluteUri}",
            BodyEncoding = Encoding.UTF8,
        };
        await SendMessageAsync(message, token);
    }

    private async Task SendMessageAsync(MailMessage message, CancellationToken cancellationToken)
    {
        using var client = new SmtpClient(_smtp["Host"]!,
            int.Parse(_smtp["Port"]!, CultureInfo.InvariantCulture)) { EnableSsl = true };
        if (!string.IsNullOrWhiteSpace(_smtp["Username"]))
            client.Credentials = new NetworkCredential(_smtp["Username"], _smtp["Password"]);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        await client.SendMailAsync(message, timeout.Token);
    }
}
