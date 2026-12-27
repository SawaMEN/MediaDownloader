using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MediaGrabber.Models;

namespace MediaGrabber.Services;

public static partial class VetroffLinkParser
{
    [GeneratedRegex(@"vetroff://[A-Za-z0-9_\-]+", RegexOptions.IgnoreCase)]
    private static partial Regex VetroffUriRegex();

    public static string ExtractLink(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
            return string.Empty;

        var match = VetroffUriRegex().Match(rawInput.Trim());
        return match.Success ? match.Value : rawInput.Trim();
    }

    public static VetroffProfileInfo Parse(string? rawInput)
    {
        var link = ExtractLink(rawInput);
        if (string.IsNullOrWhiteSpace(link))
            return new VetroffProfileInfo { IsValid = false, ErrorMessage = "Ссылка VetrOFF не указана" };

        if (!link.StartsWith("vetroff://", StringComparison.OrdinalIgnoreCase))
            return new VetroffProfileInfo { IsValid = false, ErrorMessage = "Ссылка должна начинаться с vetroff://" };

        var payload = link["vetroff://".Length..].Trim();
        if (string.IsNullOrWhiteSpace(payload) || payload.Contains(' ') || payload.Contains('/'))
            return new VetroffProfileInfo { IsValid = false, ErrorMessage = "Некорректный формат ссылки vetroff://" };

        byte[] decodedBytes;
        try
        {
            decodedBytes = DecodeBase64Url(payload);
        }
        catch
        {
            return new VetroffProfileInfo { IsValid = false, ErrorMessage = "Ошибка декодирования Base64URL профиля" };
        }

        try
        {
            var json = Encoding.UTF8.GetString(decodedBytes);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var version = root.TryGetProperty("v", out var vProp) && vProp.TryGetInt32(out var v) ? v : 0;
            if (version != 1 && version != 2)
                return new VetroffProfileInfo { IsValid = false, ErrorMessage = $"Неподдерживаемая версия профиля (v={version})" };

            var servers = new List<string>();
            if (root.TryGetProperty("servers", out var serversProp) && serversProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in serversProp.EnumerateArray())
                {
                    if (s.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(s.GetString()))
                        servers.Add(s.GetString()!);
                }
            }

            if (servers.Count == 0)
                return new VetroffProfileInfo { IsValid = false, ErrorMessage = "В профиле не указан адрес сервера" };

            var username = GetString(root, "username");
            var password = GetString(root, "password");
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
                return new VetroffProfileInfo { IsValid = false, ErrorMessage = "В профиле отсутствуют учётные данные" };

            var transport = GetString(root, "transport");
            if (string.IsNullOrWhiteSpace(transport))
                transport = "h2-connect";

            var security = GetString(root, "security");
            if (string.IsNullOrWhiteSpace(security))
                security = "tls";

            var browserProfile = GetString(root, "browser_profile");
            var isBond = root.TryGetProperty("bond", out var bondProp) && bondProp.ValueKind == JsonValueKind.True;

            var realitySni = string.Empty;
            if (root.TryGetProperty("reality", out var realityProp) && realityProp.ValueKind == JsonValueKind.Object)
                realitySni = GetString(realityProp, "server_name");

            var primaryHost = servers[0];
            if (Uri.TryCreate(primaryHost, UriKind.Absolute, out var srvUri))
                primaryHost = srvUri.IsDefaultPort ? srvUri.Host : $"{srvUri.Host}:{srvUri.Port}";

            return new VetroffProfileInfo
            {
                IsValid = true,
                Version = version,
                Servers = servers,
                PrimaryServer = primaryHost,
                Transport = transport,
                Security = security,
                RealityServerName = realitySni,
                BrowserProfile = browserProfile,
                Username = username,
                IsBond = isBond
            };
        }
        catch
        {
            return new VetroffProfileInfo { IsValid = false, ErrorMessage = "Повреждённый JSON внутри ссылки vetroff://" };
        }
    }

    private static byte[] DecodeBase64Url(string input)
    {
        var s = input.Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
        }
        return Convert.FromBase64String(s);
    }

    private static string GetString(JsonElement element, string name)
        => element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString() ?? string.Empty
            : string.Empty;
}
