using System.Net;

namespace IridiumFrontier.AI;

/// <summary>Bound from the "LocalInference" section. Set by the administrator, never by a player.</summary>
public sealed class LocalInferenceOptions
{
    public const string Section = "LocalInference";

    public bool Enabled { get; set; }
    public string BaseUrl { get; set; } = "http://127.0.0.1:1234/v1/";
    public string Model { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 45;
    public int MaxTokens { get; set; } = 1024;
    public double Temperature { get; set; } = 0.2;
    public int MaxConcurrentRequests { get; set; } = 1;

    /// <summary>Optional. Supply through user secrets or an environment variable, never a committed file.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Hosts beyond loopback that the administrator explicitly trusts.</summary>
    public List<string> AllowedHosts { get; set; } = [];

    /// <summary>The validated endpoint, ending in a slash.</summary>
    public Uri Endpoint()
    {
        var text = BaseUrl.EndsWith('/') ? BaseUrl : BaseUrl + "/";
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || uri.UserInfo.Length > 0)
        {
            throw new InvalidOperationException("LocalInference:BaseUrl must be an http or https address.");
        }

        var host = uri.Host.Trim('[', ']');
        var local = host == "localhost" || (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip));
        if (!local && !AllowedHosts.Contains(host, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Inference host '{host}' is not local. Add it to LocalInference:AllowedHosts to permit it.");
        }

        return uri;
    }
}
