#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace FundingRadar.Api.Services;

/// <summary>
/// RFC 6238 time-based one-time codes (six digits, 30 second step, one step of
/// drift allowed). Secrets are Base32, the same format authenticator apps use.
/// </summary>
internal static class TotpService
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private const int StepSeconds = 30;

    internal static string GenerateSecret() => Encode(RandomNumberGenerator.GetBytes(20));

    internal static string OtpauthUri(string secret, string account, string issuer = "Funding Radar") =>
        $"otpauth://totp/{Uri.EscapeDataString(issuer)}%3A{Uri.EscapeDataString(account)}" +
        $"?secret={secret}&issuer={Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits=6&period={StepSeconds}";

    internal static bool Verify(string? secret, string? code, DateTimeOffset now) =>
        MatchStep(secret, code, now).HasValue;

    internal static long? MatchStep(string? secret, string? code, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(code)) return null;
        code = code.Trim();
        if (code.Length != 6 || code.Any(character => character is < '0' or > '9')) return null;
        try
        {
            var key = Decode(secret);
            var step = now.ToUnixTimeSeconds() / StepSeconds;
            for (var drift = 1; drift >= -1; drift--)
                if (string.Equals(Code(key, step + drift), code, StringComparison.Ordinal)) return step + drift;
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string Code(byte[] key, long step)
    {
        var counter = new byte[8];
        for (var i = 7; i >= 0; i--)
        {
            counter[i] = (byte)(step & 0xFF);
            step >>= 8;
        }
        using var hmac = new HMACSHA1(key);
        var hash = hmac.ComputeHash(counter);
        var offset = hash[^1] & 0x0F;
        var value = ((hash[offset] & 0x7F) << 24) | ((hash[offset + 1] & 0xFF) << 16) |
            ((hash[offset + 2] & 0xFF) << 8) | (hash[offset + 3] & 0xFF);
        return (value % 1_000_000).ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(6, '0');
    }

    private static string Encode(byte[] bytes)
    {
        var builder = new StringBuilder(bytes.Length / 5 * 8);
        var buffer = 0;
        var bits = 0;
        foreach (var value in bytes)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                builder.Append(Alphabet[(buffer >> (bits - 5)) & 0x1F]);
                bits -= 5;
            }
        }
        if (bits > 0) builder.Append(Alphabet[(buffer << (5 - bits)) & 0x1F]);
        return builder.ToString();
    }

    private static byte[] Decode(string value)
    {
        var buffer = 0;
        var bits = 0;
        var bytes = new List<byte>(value.Length / 8 + 1);
        foreach (var character in value.Trim().ToUpperInvariant())
        {
            var index = Alphabet.IndexOf(character);
            if (index < 0) throw new FormatException("Not a Base32 character.");
            buffer = (buffer << 5) | index;
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }
        return bytes.ToArray();
    }
}
