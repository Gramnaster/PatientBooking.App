using System.Net;
using PatientBooking.Api.Common.Models.Config;
using Xunit;

namespace PatientBooking.Api.Tests;

// Parser seam for ForwardedHeaders:TrustedProxies; Program.cs fails startup when it throws.
public sealed class ForwardedHeadersSettingsTests
{
    [Fact]
    public void ParseTrustedNetworks_NoEntries_ReturnsEmpty()
    {
        ForwardedHeadersSettings settings = new();

        Assert.Empty(settings.ParseTrustedNetworks());
    }

    [Fact]
    public void ParseRequiredTrustedNetworks_NoEntries_ThrowsNamingKeyAndEnvironmentVariable()
    {
        ForwardedHeadersSettings settings = new();

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(settings.ParseRequiredTrustedNetworks);

        Assert.Contains("ForwardedHeaders:TrustedProxies", ex.Message, StringComparison.Ordinal);
        Assert.Contains("ForwardedHeaders__TrustedProxies__0", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseRequiredTrustedNetworks_OneEntry_ReturnsNetwork()
    {
        ForwardedHeadersSettings settings = new() { TrustedProxies = ["172.18.0.0/16"] };

        IPNetwork network = Assert.Single(settings.ParseRequiredTrustedNetworks());

        Assert.True(network.Contains(IPAddress.Parse("172.18.5.9")));
        Assert.False(network.Contains(IPAddress.Parse("172.19.0.1")));
    }

    [Fact]
    public void ThrowIfScalar_ScalarValue_ThrowsNamingKeyAndEnvironmentVariable()
    {
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => ForwardedHeadersSettings.ThrowIfScalar("10.0.0.0/8")
        );

        Assert.Contains("ForwardedHeaders:TrustedProxies", ex.Message, StringComparison.Ordinal);
        Assert.Contains("ForwardedHeaders__TrustedProxies__0", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ThrowIfScalar_NoScalarValue_DoesNotThrow()
    {
        Exception? thrown = Record.Exception(() => ForwardedHeadersSettings.ThrowIfScalar(null));

        Assert.Null(thrown);
    }

    [Fact]
    public void ParseTrustedNetworks_CidrEntries_ParsesPrefixAndLength()
    {
        ForwardedHeadersSettings settings = new() { TrustedProxies = ["10.0.0.0/8", " 2001:db8::/64 "] };

        IReadOnlyList<IPNetwork> networks = settings.ParseTrustedNetworks();

        Assert.Equal(2, networks.Count);
        Assert.Equal(IPNetwork.Parse("10.0.0.0/8"), networks[0]);
        Assert.Equal(IPNetwork.Parse("2001:db8::/64"), networks[1]);
        Assert.True(networks[0].Contains(IPAddress.Parse("10.200.1.2")));
        Assert.False(networks[0].Contains(IPAddress.Parse("11.0.0.1")));
    }

    [Theory]
    [InlineData("192.168.1.5", "192.168.1.5", "192.168.1.6")]
    [InlineData("2001:db8::1", "2001:db8::1", "2001:db8::2")]
    public void ParseTrustedNetworks_BareAddress_TrustsOnlyThatHost(string entry, string inside, string outside)
    {
        ForwardedHeadersSettings settings = new() { TrustedProxies = [entry] };

        IPNetwork network = Assert.Single(settings.ParseTrustedNetworks());

        Assert.True(network.Contains(IPAddress.Parse(inside)));
        Assert.False(network.Contains(IPAddress.Parse(outside)));
    }

    [Theory]
    [InlineData("not-a-cidr")]
    [InlineData("10.0.0.0/99")]
    [InlineData("10.0.0.0/")]
    [InlineData("")]
    [InlineData("   ")]
    public void ParseTrustedNetworks_MalformedEntry_ThrowsNamingTheSetting(string entry)
    {
        ForwardedHeadersSettings settings = new() { TrustedProxies = ["10.0.0.0/8", entry] };

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(settings.ParseTrustedNetworks);

        Assert.Contains("ForwardedHeaders:TrustedProxies", ex.Message, StringComparison.Ordinal);
        Assert.Contains($"'{entry}'", ex.Message, StringComparison.Ordinal);
    }
}
