using System.Globalization;
using System.Net;
using System.Net.Sockets;
using MeshCore;

namespace MC1.Core.Services;

/// <summary>Parse a companion endpoint locally. No discovery, credentials or HTTP requests.</summary>
public static class CompanionAddress
{
    public static string FormatHost(string host) => host.Contains(':') ? $"[{host}]" : host;

    public static bool TryParse(string address, string portText, out ConnectionTarget target, out string error)
    {
        target = null!;
        error = L.T("Enter the radio's IP address or host name.");
        var host = address.Trim();
        if (host.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase)) host = host[6..];
        if (host.Length is 0 or > 265 || host.Any(char.IsWhiteSpace) || host.IndexOfAny(['/', '\\', '?', '#', '@', '%']) >= 0)
            return false;

        string? embedded = null;
        if (host.StartsWith('['))
        {
            int end = host.IndexOf(']');
            if (end < 2 || (end + 1 < host.Length && host[end + 1] != ':')) return false;
            if (end + 1 < host.Length) embedded = host[(end + 2)..];
            host = host[1..end];
            if (!host.Contains(':')) return false;
        }
        else if (host.IndexOf(':') is var colon && colon >= 0 && colon == host.LastIndexOf(':'))
        {
            embedded = host[(colon + 1)..];
            host = host[..colon];
        }

        if (host.Contains(':'))
        {
            if (!IPAddress.TryParse(host, out var ip) || ip.AddressFamily != AddressFamily.InterNetworkV6) return false;
            host = ip.ToString();
        }
        else if (host.Length == 0 || host.IndexOfAny(['[', ']']) >= 0) return false;
        else if (IPAddress.TryParse(host, out var ip))
        {
            // Reject abbreviated, octal and integer IPv4 forms.
            if (host != ip.ToString()) return false;
        }
        else if (host.All(c => char.IsAsciiDigit(c) || c == '.') ||
                 host.Length > 253 || Uri.CheckHostName(host) != UriHostNameType.Dns) return false;

        var port = TcpTransport.DefaultPort;
        var digits = embedded ?? portText.Trim();
        if ((embedded != null || digits.Length > 0) &&
            (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535))
        {
            error = L.T("Enter a valid port (default 5000).");
            return false;
        }
        target = RadioLinkRules.WifiTarget(host, port);
        error = "";
        return true;
    }
}
