using System.Net;

namespace PatientBooking.Api.Common.Models.Config;

// Bound from "ForwardedHeaders". Outside Development an empty list fails startup; Development trusts every proxy.
public class ForwardedHeadersSettings
{
    private const string SettingName = "ForwardedHeaders:TrustedProxies";

    // CIDR networks such as "10.0.0.0/8" or a single address such as "172.18.0.2" whose X-Forwarded-* headers are honored.
    public IReadOnlyList<string> TrustedProxies { get; set; } = [];

    // A scalar value (ForwardedHeaders__TrustedProxies=...) binds to nothing, so reject it instead of reading it as an empty list.
    public static void ThrowIfScalar(string? configuredValue)
    {
        if (configuredValue is not null)
        {
            throw new InvalidOperationException(
                $"{SettingName} must be an array, not the scalar value '{configuredValue}'. Set ForwardedHeaders__TrustedProxies__0 (then __1, ...) instead."
            );
        }
    }

    // Throws InvalidOperationException naming the first entry that is not a valid CIDR network or address.
    public IReadOnlyList<IPNetwork> ParseTrustedNetworks()
    {
        List<IPNetwork> networks = [];
        foreach (var entry in TrustedProxies)
        {
            var text = entry?.Trim();
            if (!string.IsNullOrEmpty(text) && IPNetwork.TryParse(text, out var network))
            {
                networks.Add(network);
                continue;
            }

            if (!string.IsNullOrEmpty(text) && IPAddress.TryParse(text, out var address))
            {
                networks.Add(new IPNetwork(address, address.GetAddressBytes().Length * 8));
                continue;
            }

            throw new InvalidOperationException(
                $"{SettingName} entry '{entry}' is not a valid CIDR network (for example 10.0.0.0/8) or IP address."
            );
        }

        return networks;
    }

    // Same as ParseTrustedNetworks, but an empty list throws so a deployed host never trusts every forwarded header.
    public IReadOnlyList<IPNetwork> ParseRequiredTrustedNetworks()
    {
        var networks = ParseTrustedNetworks();
        if (networks.Count == 0)
        {
            throw new InvalidOperationException(
                $"{SettingName} is empty. Outside Development at least one proxy network is required; set ForwardedHeaders__TrustedProxies__0 to the reverse proxy's CIDR (for example 172.18.0.0/16)."
            );
        }

        return networks;
    }
}
