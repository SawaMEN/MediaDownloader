namespace MediaGrabber.Models;

public sealed class VetroffProfileInfo
{
    public bool IsValid { get; init; }
    public string ErrorMessage { get; init; } = string.Empty;
    public int Version { get; init; }
    public List<string> Servers { get; init; } = new();
    public string PrimaryServer { get; init; } = string.Empty;
    public string Transport { get; init; } = "h2-connect";
    public string Security { get; init; } = "tls";
    public string RealityServerName { get; init; } = string.Empty;
    public string BrowserProfile { get; init; } = string.Empty;
    public string Username { get; init; } = string.Empty;
    public bool IsBond { get; init; }

    public string Summary
    {
        get
        {
            if (!IsValid)
                return string.IsNullOrWhiteSpace(ErrorMessage) ? "Ссылка не задана" : ErrorMessage;

            var parts = new List<string> { $"v{Version}", PrimaryServer, Transport };
            if (!string.IsNullOrWhiteSpace(Security) && Security != "tls")
                parts.Add(Security.ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(RealityServerName))
                parts.Add($"SNI: {RealityServerName}");
            if (!string.IsNullOrWhiteSpace(BrowserProfile))
                parts.Add(BrowserProfile);
            if (Servers.Count > 1)
                parts.Add($"+{Servers.Count - 1} узл.");
            return string.Join("  •  ", parts);
        }
    }
}
