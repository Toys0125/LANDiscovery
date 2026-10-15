using Basis.Network.Core;
using Basis.Network.Lan;
using MeaMod.DNS.Model;
using MeaMod.DNS.Multicast;
using System.Net;
using System.Text;
using Xunit;

namespace BasisServerTests;

public sealed class BasisLanDiscoveryTests
{
    [Fact]
    public void LimitUtf8_DoesNotSplitSurrogatePair()
    {
        string limited = BasisLanDiscoveryProtocol.LimitUtf8("abc😀def", 6);
        Assert.Equal("abc", limited);
        Assert.True(Encoding.UTF8.GetByteCount(limited) <= 6);
    }

    [Fact]
    public void LimitUtf8_KeepsWholeStringsAndCutsMultiByteCharactersCleanly()
    {
        Assert.Equal("héllo", BasisLanDiscoveryProtocol.LimitUtf8("héllo", 6));
        Assert.Equal("h", BasisLanDiscoveryProtocol.LimitUtf8("hé", 2));
        Assert.Equal("世", BasisLanDiscoveryProtocol.LimitUtf8("世界", 5));
        Assert.Equal(string.Empty, BasisLanDiscoveryProtocol.LimitUtf8("abc", 0));
        string longText = new string('x', 100000);
        Assert.Equal(BasisLanDiscoveryProtocol.MaxMotdBytes, BasisLanDiscoveryProtocol.LimitUtf8(longText, BasisLanDiscoveryProtocol.MaxMotdBytes).Length);
    }

    [Fact]
    public void LongAsciiMotd_UsesOnlyEncodedChunksAndRoundTripsAtFullLimit()
    {
        string motd = new string('M', BasisLanDiscoveryProtocol.MaxMotdBytes);
        Guid id = Guid.NewGuid();
        ServiceProfile profile = CreateProfile(id, "ASCII Server", motd, requiresPassword: false);
        Dictionary<string, string> properties = ReadProperties(profile);
        Assert.DoesNotContain("motd", properties.Keys);
        Assert.Equal(3, properties.Keys.Count(key => key.StartsWith("motd64-", StringComparison.Ordinal)));
        BasisLanAdvertisement advertisement = Extract(profile);
        Assert.Equal(id, advertisement.InstanceId);
        Assert.Equal(motd, advertisement.Motd);
        Assert.False(advertisement.RequiresPassword);
    }

    [Fact]
    public void UnicodeMetadata_RoundTripsWithinUtf8Limits()
    {
        string rawName = string.Concat(Enumerable.Repeat("世界🌐", 20));
        string rawMotd = string.Concat(Enumerable.Repeat("こんにちは世界🌐", 50));
        string expectedName = BasisLanDiscoveryProtocol.LimitUtf8(rawName, BasisLanDiscoveryProtocol.MaxServerNameBytes);
        string expectedMotd = BasisLanDiscoveryProtocol.LimitUtf8(rawMotd, BasisLanDiscoveryProtocol.MaxMotdBytes);
        BasisLanAdvertisement advertisement = Extract(CreateProfile(Guid.NewGuid(), rawName, rawMotd, requiresPassword: true));
        Assert.Equal(expectedName, advertisement.ServerName);
        Assert.Equal(expectedMotd, advertisement.Motd);
        Assert.True(advertisement.RequiresPassword);
        Assert.True(Encoding.UTF8.GetByteCount(advertisement.ServerName) <= BasisLanDiscoveryProtocol.MaxServerNameBytes);
        Assert.True(Encoding.UTF8.GetByteCount(advertisement.Motd) <= BasisLanDiscoveryProtocol.MaxMotdBytes);
    }

    [Fact]
    public void MalformedEncodedMetadata_ReturnsEmpty()
    {
        Dictionary<string, string> properties = new(StringComparer.OrdinalIgnoreCase) { ["name64-0"] = "not valid base64!" };
        Assert.Empty(BasisLanDiscoveryProtocol.ReadMetadata(properties, "name64", BasisLanDiscoveryProtocol.MaxServerNameBytes));
    }

    [Fact]
    public void StackAndApplication_RoundTrip()
    {
        ServiceProfile profile = BasisLanServerAnnouncer.CreateProfile(Guid.NewGuid(), 4296, "litenetlib,websocket", "Stacks", string.Empty, false, "Acme Studio", "Acme VR", new[] { IPAddress.Parse("192.168.1.25") });
        BasisLanAdvertisement advertisement = Extract(profile);
        Assert.Equal("litenetlib,websocket", advertisement.NetworkStackId);
        Assert.Equal("Acme Studio", advertisement.CompanyName);
        Assert.Equal("Acme VR", advertisement.ProductName);
    }

    [Fact]
    public void EmptyApplicationNames_AreAdvertisedAsTheBasisDefaults()
    {
        ServiceProfile profile = BasisLanServerAnnouncer.CreateProfile(Guid.NewGuid(), 4296, string.Empty, string.Empty, string.Empty, false, null!, string.Empty, new[] { IPAddress.Parse("192.168.1.25") });
        BasisLanAdvertisement advertisement = Extract(profile);
        Assert.Equal(BasisNetworkStackRegistry.DefaultId, advertisement.NetworkStackId);
        Assert.Equal("Basis Server", advertisement.ServerName);
        Assert.Equal(BasisNetworkApplication.DefaultCompanyName, advertisement.CompanyName);
        Assert.Equal(BasisNetworkApplication.DefaultProductName, advertisement.ProductName);
    }

    [Fact]
    public void MissingApplicationNames_ReadAsTheBasisDefaults()
    {
        ServiceProfile profile = CreateProfile(Guid.NewGuid(), "Old", string.Empty, requiresPassword: false);
        Message message = CreateMessage(profile, text => !text.StartsWith("company64", StringComparison.Ordinal) && !text.StartsWith("product64", StringComparison.Ordinal));
        Assert.True(BasisLanServerBrowser.TryExtractAdvertisement(message, profile.FullyQualifiedName, IPAddress.Parse("192.168.1.25"), out BasisLanAdvertisement advertisement, out _));
        Assert.Equal(BasisNetworkApplication.DefaultCompanyName, advertisement.CompanyName);
        Assert.Equal(BasisNetworkApplication.DefaultProductName, advertisement.ProductName);
    }

    [Fact]
    public void WrongProtocolOrBadPasswordFlag_IsIgnored()
    {
        ServiceProfile profile = CreateProfile(Guid.NewGuid(), "Future", string.Empty, requiresPassword: false);
        Message future = CreateMessage(profile, text => !text.StartsWith("protocol=", StringComparison.Ordinal), "protocol=2");
        Assert.False(BasisLanServerBrowser.TryExtractAdvertisement(future, profile.FullyQualifiedName, IPAddress.Parse("192.168.1.25"), out _, out _));
        Message badFlag = CreateMessage(profile, text => !text.StartsWith("pwd=", StringComparison.Ordinal), "pwd=yes");
        Assert.False(BasisLanServerBrowser.TryExtractAdvertisement(badFlag, profile.FullyQualifiedName, IPAddress.Parse("192.168.1.25"), out _, out _));
    }

    [Fact]
    public void InstanceNames_ParseBackToTheirIds()
    {
        Guid id = Guid.NewGuid();
        Assert.True(BasisLanServerBrowser.TryReadInstanceId(new DomainName(BasisLanDiscoveryProtocol.InstancePrefix + id.ToString("N") + "." + BasisLanDiscoveryProtocol.ServiceName + ".local"), out Guid parsed));
        Assert.Equal(id, parsed);
        Assert.False(BasisLanServerBrowser.TryReadInstanceId(new DomainName("Printer._ipp._tcp.local"), out _));
        Assert.False(BasisLanServerBrowser.TryReadInstanceId(new DomainName(BasisLanDiscoveryProtocol.InstancePrefix + Guid.Empty.ToString("N") + ".local"), out _));
    }

    [Fact]
    public void EmptyAddressRecords_UseResponseSourceAddress()
    {
        Guid id = Guid.NewGuid();
        ServiceProfile profile = BasisLanServerAnnouncer.CreateProfile(id, 4296, BasisNetworkStackRegistry.LiteNetLibId, "Address fallback", string.Empty, false, null!, null!, Array.Empty<IPAddress>());
        IPAddress responseSource = IPAddress.Parse("192.168.1.25");
        BasisLanAdvertisement advertisement = Extract(profile, responseSource, out IPAddress address);
        Assert.Equal(id, advertisement.InstanceId);
        Assert.Equal(responseSource, address);
        Assert.DoesNotContain(profile.Resources, resource => resource is AddressRecord);
    }

    [Fact]
    public void AdvertisedIpv4_IsPreferredOverIpv6ResponseSource()
    {
        IPAddress advertisedIpv4 = IPAddress.Parse("192.168.1.25");
        IPAddress responseSource = new IPAddress(IPAddress.Parse("fe80::1234").GetAddressBytes(), 7);
        Extract(Profile("Android host", advertisedIpv4), responseSource, out IPAddress address);
        Assert.Equal(advertisedIpv4, address);
    }

    [Fact]
    public void Ipv4ResponseSource_IsPreferredOverOtherAdvertisedIpv4()
    {
        IPAddress responseSource = IPAddress.Parse("192.168.1.25");
        Extract(Profile("Wi-Fi host", IPAddress.Parse("10.0.0.5")), responseSource, out IPAddress address);
        Assert.Equal(responseSource, address);
    }

    [Fact]
    public void SameSubnetIpv4_IsPreferredOverHyperVAddress()
    {
        IPAddress lanAddress = IPAddress.Parse("192.168.50.10");
        BasisLanIpv4Subnet[] localSubnets = { new BasisLanIpv4Subnet(IPAddress.Parse("192.168.50.25"), IPAddress.Parse("255.255.255.0")) };
        Extract(Profile("Multi-homed PC", IPAddress.Parse("172.24.32.1"), lanAddress), IPAddress.Parse("224.0.0.251"), out IPAddress address, localSubnets);
        Assert.Equal(lanAddress, address);
    }

    [Fact]
    public void UnrelatedOnlyIpv4_IsIgnoredWhenLocalSubnetIsKnown()
    {
        ServiceProfile profile = Profile("Partial Hyper-V response", IPAddress.Parse("172.24.32.1"));
        BasisLanIpv4Subnet[] localSubnets = { new BasisLanIpv4Subnet(IPAddress.Parse("192.168.50.25"), IPAddress.Parse("255.255.255.0")) };
        Assert.False(BasisLanServerBrowser.TryExtractAdvertisement(CreateMessage(profile), profile.FullyQualifiedName, IPAddress.Parse("224.0.0.251"), out _, out _, localSubnets));
    }

    [Fact]
    public void SubnetMatch_UsesReportedMask()
    {
        BasisLanIpv4Subnet subnet = new BasisLanIpv4Subnet(IPAddress.Parse("10.20.31.40"), IPAddress.Parse("255.255.240.0"));
        Assert.True(BasisLanAddressUtility.IsOnSameIpv4Subnet(IPAddress.Parse("10.20.16.5"), subnet));
        Assert.False(BasisLanAddressUtility.IsOnSameIpv4Subnet(IPAddress.Parse("10.20.32.5"), subnet));
    }

    [Fact]
    public void SameSubnetSlaacIpv6_IsPreferredOverOtherIpv6Prefix()
    {
        IPAddress slaacAddress = IPAddress.Parse("2001:db8:50:1::10");
        BasisLanIpv6Subnet[] localSubnets = { new BasisLanIpv6Subnet(IPAddress.Parse("2001:db8:50:1::25"), 64) };
        Extract(Profile("IPv6-only host", IPAddress.Parse("fd12:3456:789a:2::10"), slaacAddress), IPAddress.Parse("ff02::fb"), out IPAddress address, localIpv6Subnets: localSubnets);
        Assert.Equal(slaacAddress, address);
    }

    [Fact]
    public void UnrelatedOnlyIpv6_IsIgnoredWhenLocalPrefixIsKnown()
    {
        ServiceProfile profile = Profile("Unrelated IPv6 response", IPAddress.Parse("fd12:3456:789a:2::10"));
        BasisLanIpv6Subnet[] localSubnets = { new BasisLanIpv6Subnet(IPAddress.Parse("2001:db8:50:1::25"), 64) };
        Assert.False(BasisLanServerBrowser.TryExtractAdvertisement(CreateMessage(profile), profile.FullyQualifiedName, IPAddress.Parse("ff02::fb"), out _, out _, localIpv6Subnets: localSubnets));
    }

    [Fact]
    public void Ipv6SubnetMatch_UsesReportedPrefixLength()
    {
        BasisLanIpv6Subnet subnet = new BasisLanIpv6Subnet(IPAddress.Parse("2001:db8:1234:5600::25"), 56);
        Assert.True(BasisLanAddressUtility.IsOnSameIpv6Subnet(IPAddress.Parse("2001:db8:1234:56ff::10"), subnet));
        Assert.False(BasisLanAddressUtility.IsOnSameIpv6Subnet(IPAddress.Parse("2001:db8:1234:5700::10"), subnet));
    }

    [Fact]
    public void LinkLocalIpv6_RestoresInterfaceScope()
    {
        BasisLanIpv6Subnet[] localSubnets = { new BasisLanIpv6Subnet(new IPAddress(IPAddress.Parse("fe80::25").GetAddressBytes(), 7), 64) };
        Extract(Profile("Link-local IPv6 host", IPAddress.Parse("fe80::10")), IPAddress.Parse("ff02::fb"), out IPAddress address, localIpv6Subnets: localSubnets);
        Assert.True(address.IsIPv6LinkLocal);
        Assert.Equal(7, address.ScopeId);
    }

    [Fact]
    public void AmbiguousLinkLocalIpv6WithoutScope_IsIgnored()
    {
        ServiceProfile profile = Profile("Ambiguous link-local host", IPAddress.Parse("fe80::10"));
        BasisLanIpv6Subnet[] localSubnets = { new BasisLanIpv6Subnet(new IPAddress(IPAddress.Parse("fe80::25").GetAddressBytes(), 7), 64), new BasisLanIpv6Subnet(new IPAddress(IPAddress.Parse("fe80::35").GetAddressBytes(), 9), 64) };
        Assert.False(BasisLanServerBrowser.TryExtractAdvertisement(CreateMessage(profile), profile.FullyQualifiedName, IPAddress.Parse("ff02::fb"), out _, out _, localIpv6Subnets: localSubnets));
    }

    [Fact]
    public void AddressPreference_PrioritizesRoutableAddressesOverLinkLocal()
    {
        Assert.True(BasisLanAddressUtility.PreferenceRank(IPAddress.Parse("192.168.1.10")) < BasisLanAddressUtility.PreferenceRank(IPAddress.Parse("2001:db8::10")));
        Assert.True(BasisLanAddressUtility.PreferenceRank(IPAddress.Parse("2001:db8::10")) < BasisLanAddressUtility.PreferenceRank(IPAddress.Parse("169.254.10.20")));
        Assert.True(BasisLanAddressUtility.PreferenceRank(IPAddress.Parse("169.254.10.20")) < BasisLanAddressUtility.PreferenceRank(IPAddress.Parse("fe80::10")));
        Assert.False(BasisLanAddressUtility.IsUsable(IPAddress.Parse("239.255.42.99")));
        Assert.False(BasisLanAddressUtility.IsUsable(IPAddress.Loopback));
        Assert.True(BasisLanAddressUtility.IsUsable(IPAddress.Loopback, allowLoopback: true));
    }

    [Fact]
    public void LocalAddressDiscovery_ReturnsOnlyUsableAddresses()
    {
        foreach (IPAddress address in BasisLanAddressUtility.GetPreferredAdvertisedAddresses())
        {
            Assert.True(BasisLanAddressUtility.IsUsable(address));
        }
        foreach (BasisLanIpv6Subnet subnet in BasisLanAddressUtility.GetLocalIpv6Subnets())
        {
            Assert.InRange(subnet.PrefixLength, 1, 128);
        }
    }

    [Fact]
    public void StackList_NormalizesTheConfiguredStacks()
    {
        Assert.Equal(BasisNetworkStackRegistry.DefaultId, BasisLanAnnouncement.StackList(string.Empty));
        Assert.Equal("litenetlib,websocket", BasisLanAnnouncement.StackList(" litenetlib ; websocket,litenetlib"));
    }

    [Fact]
    public void PasswordFlag_FollowsUseAuthAndThePassword()
    {
        Assert.True(BasisLanAnnouncement.RequiresPassword(new Configuration { UseAuth = true, Password = "secret" }));
        Assert.False(BasisLanAnnouncement.RequiresPassword(new Configuration { UseAuth = true, Password = string.Empty }));
        Assert.False(BasisLanAnnouncement.RequiresPassword(new Configuration { UseAuth = false, Password = "secret" }));
    }

    [Fact]
    public void Description_ChangesOnlyWhenTheAdvertisementWould()
    {
        Configuration configuration = new Configuration { ServerName = "One", ServerMotd = "Hi", Password = "secret", UseAuth = true };
        string before = BasisLanAnnouncement.Describe(configuration);
        configuration.PeerLimit = 12;
        Assert.Equal(before, BasisLanAnnouncement.Describe(configuration));
        configuration.ServerName = "Two";
        Assert.NotEqual(before, BasisLanAnnouncement.Describe(configuration));
        configuration.ServerName = "One";
        configuration.Password = "other";
        Assert.Equal(before, BasisLanAnnouncement.Describe(configuration));
        configuration.UseAuth = false;
        Assert.NotEqual(before, BasisLanAnnouncement.Describe(configuration));
    }

    [Fact]
    public void Config_IsCreatedEnabledAndDocumented_AndReadBack()
    {
        BasisLanDiscoveryConfig.RegisterDocs();
        string folder = Path.Combine(Path.GetTempPath(), "BasisLanDiscoveryTests", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(folder, BasisLanDiscoveryConfig.FileName);
        try
        {
            BasisLanDiscoveryConfig created = BasisLanDiscoveryConfig.Load(path);
            Assert.True(created.Enabled);
            Assert.True(File.Exists(path));
            string written = File.ReadAllText(path);
            Assert.Contains("Basis LAN Discovery", written);
            Assert.Contains("<ConfigVersion>1</ConfigVersion>", written);
            File.WriteAllText(path, written.Replace("<Enabled>true</Enabled>", "<Enabled>false</Enabled>"));
            Assert.False(BasisLanDiscoveryConfig.Load(path).Enabled);
            Assert.True(BasisLanDiscoveryConfig.Load(new Configuration { HasFileSupport = false }).Enabled);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
        }
    }

    [Fact]
    public void ServerPackage_DeclaresItsEntryPoint()
    {
        object[] entries = typeof(BasisLanDiscoveryServerPackage).Assembly.GetCustomAttributes(typeof(BasisNetworkPackageAttribute), false);
        Assert.Contains(entries, entry => ((BasisNetworkPackageAttribute)entry).Entry == typeof(BasisLanDiscoveryServerPackage));
    }

    private static ServiceProfile Profile(string name, params IPAddress[] addresses)
    {
        return BasisLanServerAnnouncer.CreateProfile(Guid.NewGuid(), 4296, BasisNetworkStackRegistry.LiteNetLibId, name, string.Empty, false, null!, null!, addresses);
    }

    private static ServiceProfile CreateProfile(Guid id, string serverName, string motd, bool requiresPassword)
    {
        return BasisLanServerAnnouncer.CreateProfile(id, 4296, BasisNetworkStackRegistry.LiteNetLibId, serverName, motd, requiresPassword, null!, null!, new[] { IPAddress.Parse("192.168.1.25") });
    }

    private static BasisLanAdvertisement Extract(ServiceProfile profile)
    {
        IPAddress expectedAddress = IPAddress.Parse("192.168.1.25");
        BasisLanAdvertisement advertisement = Extract(profile, expectedAddress, out IPAddress address);
        Assert.Equal(expectedAddress, address);
        return advertisement;
    }

    private static BasisLanAdvertisement Extract(ServiceProfile profile, IPAddress responseSource, out IPAddress address, IReadOnlyList<BasisLanIpv4Subnet>? localIpv4Subnets = null, IReadOnlyList<BasisLanIpv6Subnet>? localIpv6Subnets = null)
    {
        Assert.True(BasisLanServerBrowser.TryExtractAdvertisement(CreateMessage(profile), profile.FullyQualifiedName, responseSource, out BasisLanAdvertisement advertisement, out IPAddress? selectedAddress, localIpv4Subnets, localIpv6Subnets));
        address = Assert.IsType<IPAddress>(selectedAddress);
        return advertisement;
    }

    private static Message CreateMessage(ServiceProfile profile, Func<string, bool>? keepText = null, string? extraText = null)
    {
        Message message = new Message();
        foreach (ResourceRecord resource in profile.Resources)
        {
            ResourceRecord record = resource;
            if (keepText != null && resource is TXTRecord text)
            {
                TXTRecord filtered = new TXTRecord { Name = text.Name, TTL = text.TTL, Strings = text.Strings.Where(keepText).ToList() };
                if (extraText != null)
                {
                    filtered.Strings.Add(extraText);
                }
                record = filtered;
            }
            if (record is PTRRecord)
            {
                message.Answers.Add(record);
            }
            else
            {
                message.AdditionalRecords.Add(record);
            }
        }
        return message;
    }

    private static Dictionary<string, string> ReadProperties(ServiceProfile profile)
    {
        TXTRecord text = Assert.Single(profile.Resources.OfType<TXTRecord>());
        Dictionary<string, string> properties = new(StringComparer.OrdinalIgnoreCase);
        foreach (string entry in text.Strings)
        {
            int separator = entry.IndexOf('=');
            Assert.True(separator > 0);
            properties[entry[..separator]] = entry[(separator + 1)..];
        }
        return properties;
    }
}
