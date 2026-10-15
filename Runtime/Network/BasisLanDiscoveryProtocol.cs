using MeaMod.DNS.Multicast;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Basis.Network.Lan
{
    public readonly struct BasisLanAdvertisement
    {
        public readonly Guid InstanceId;
        public readonly ushort ServerPort;
        public readonly bool RequiresPassword;
        public readonly string NetworkStackId, ServerName, Motd, CompanyName, ProductName;
        public BasisLanAdvertisement(Guid instanceId, ushort serverPort, bool requiresPassword, string networkStackId, string serverName, string motd, string companyName, string productName)
        {
            InstanceId = instanceId;
            ServerPort = serverPort;
            RequiresPassword = requiresPassword;
            NetworkStackId = networkStackId ?? string.Empty;
            ServerName = serverName ?? string.Empty;
            Motd = motd ?? string.Empty;
            CompanyName = companyName ?? string.Empty;
            ProductName = productName ?? string.Empty;
        }
    }
    public readonly struct BasisLanIpv4Subnet
    {
        public readonly IPAddress Address, Mask;
        public BasisLanIpv4Subnet(IPAddress address, IPAddress mask)
        {
            Address = address;
            Mask = mask;
        }
    }
    public readonly struct BasisLanIpv6Subnet
    {
        public readonly IPAddress Address;
        public readonly int PrefixLength;
        public BasisLanIpv6Subnet(IPAddress address, int prefixLength)
        {
            Address = address;
            PrefixLength = prefixLength;
        }
    }
    public static class BasisLanAddressUtility
    {
        public delegate bool UnicastSelector<T>(UnicastIPAddressInformation unicast, out T value);
        public static bool IsUsable(IPAddress address, bool allowLoopback = false)
        {
            if (address == null || (!allowLoopback && IPAddress.IsLoopback(address)))
            {
                return false;
            }
            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                byte firstOctet = address.GetAddressBytes()[0];
                return !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.Broadcast) && (firstOctet < 224 || firstOctet > 239);
            }
            return address.AddressFamily == AddressFamily.InterNetworkV6 && !address.Equals(IPAddress.IPv6Any) && !address.IsIPv6Multicast;
        }
        public static int PreferenceRank(IPAddress address)
        {
            if (address?.AddressFamily == AddressFamily.InterNetwork)
            {
                byte[] bytes = address.GetAddressBytes();
                return bytes[0] == 169 && bytes[1] == 254 ? 2 : 0;
            }
            return address?.AddressFamily == AddressFamily.InterNetworkV6 ? address.IsIPv6LinkLocal ? 3 : 1 : int.MaxValue;
        }
        public static IPAddress[] GetPreferredAdvertisedAddresses()
        {
            return Collect<IPAddress>(SelectAddress).Distinct().OrderBy(PreferenceRank).ToArray();
        }
        public static BasisLanIpv4Subnet[] GetLocalIpv4Subnets()
        {
            return Collect<BasisLanIpv4Subnet>(SelectIpv4).ToArray();
        }
        public static BasisLanIpv6Subnet[] GetLocalIpv6Subnets()
        {
            return Collect<BasisLanIpv6Subnet>(SelectIpv6).ToArray();
        }
        public static List<T> Collect<T>(UnicastSelector<T> select)
        {
            List<T> gatewayValues = new List<T>(), fallbackValues = new List<T>();
            NetworkInterface[] interfaces;
            try
            {
                interfaces = NetworkInterface.GetAllNetworkInterfaces();
            }
            catch
            {
                return fallbackValues;
            }
            foreach (NetworkInterface networkInterface in interfaces)
            {
                try
                {
                    if (networkInterface.OperationalStatus != OperationalStatus.Up || networkInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback || networkInterface.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                    {
                        continue;
                    }
                    IPInterfaceProperties properties = networkInterface.GetIPProperties();
                    bool hasUsableGateway = false;
                    foreach (GatewayIPAddressInformation gateway in properties.GatewayAddresses)
                    {
                        if (IsUsable(gateway?.Address))
                        {
                            hasUsableGateway = true;
                            break;
                        }
                    }
                    foreach (UnicastIPAddressInformation unicast in properties.UnicastAddresses)
                    {
                        if (unicast == null || !select(unicast, out T value))
                        {
                            continue;
                        }
                        fallbackValues.Add(value);
                        if (hasUsableGateway)
                        {
                            gatewayValues.Add(value);
                        }
                    }
                }
                catch
                {
                }
            }
            return gatewayValues.Count > 0 ? gatewayValues : fallbackValues;
        }
        private static bool SelectAddress(UnicastIPAddressInformation unicast, out IPAddress address)
        {
            address = unicast.Address;
            return IsUsable(address);
        }
        private static bool SelectIpv4(UnicastIPAddressInformation unicast, out BasisLanIpv4Subnet subnet)
        {
            subnet = default;
            if (unicast.Address?.AddressFamily != AddressFamily.InterNetwork || !IsUsable(unicast.Address))
            {
                return false;
            }
            IPAddress mask;
            try
            {
                mask = unicast.IPv4Mask;
            }
            catch
            {
                return false;
            }
            if (mask?.AddressFamily != AddressFamily.InterNetwork)
            {
                return false;
            }
            subnet = new BasisLanIpv4Subnet(unicast.Address, mask);
            return true;
        }
        private static bool SelectIpv6(UnicastIPAddressInformation unicast, out BasisLanIpv6Subnet subnet)
        {
            subnet = default;
            if (unicast.Address?.AddressFamily != AddressFamily.InterNetworkV6 || !IsUsable(unicast.Address))
            {
                return false;
            }
            int prefixLength;
            try
            {
                prefixLength = unicast.PrefixLength;
            }
            catch
            {
                prefixLength = 0;
            }
            subnet = new BasisLanIpv6Subnet(unicast.Address, prefixLength <= 0 || prefixLength > 128 ? 64 : prefixLength);
            return true;
        }
        public static bool IsOnSameIpv4Subnet(IPAddress candidate, BasisLanIpv4Subnet subnet)
        {
            if (candidate?.AddressFamily != AddressFamily.InterNetwork || subnet.Address?.AddressFamily != AddressFamily.InterNetwork || subnet.Mask?.AddressFamily != AddressFamily.InterNetwork)
            {
                return false;
            }
            byte[] candidateBytes = candidate.GetAddressBytes(), localBytes = subnet.Address.GetAddressBytes(), maskBytes = subnet.Mask.GetAddressBytes();
            for (int index = 0; index < candidateBytes.Length; index++)
            {
                if ((candidateBytes[index] & maskBytes[index]) != (localBytes[index] & maskBytes[index]))
                {
                    return false;
                }
            }
            return true;
        }
        public static bool IsOnSameIpv6Subnet(IPAddress candidate, BasisLanIpv6Subnet subnet)
        {
            if (candidate?.AddressFamily != AddressFamily.InterNetworkV6 || subnet.Address?.AddressFamily != AddressFamily.InterNetworkV6 || subnet.PrefixLength <= 0 || subnet.PrefixLength > 128)
            {
                return false;
            }
            if (candidate.IsIPv6LinkLocal && candidate.ScopeId != 0 && subnet.Address.ScopeId != 0 && candidate.ScopeId != subnet.Address.ScopeId)
            {
                return false;
            }
            byte[] candidateBytes = candidate.GetAddressBytes(), localBytes = subnet.Address.GetAddressBytes();
            int wholeBytes = subnet.PrefixLength / 8, remainingBits = subnet.PrefixLength % 8;
            for (int index = 0; index < wholeBytes; index++)
            {
                if (candidateBytes[index] != localBytes[index])
                {
                    return false;
                }
            }
            if (remainingBits == 0)
            {
                return true;
            }
            int mask = 0xFF << (8 - remainingBits);
            return (candidateBytes[wholeBytes] & mask) == (localBytes[wholeBytes] & mask);
        }
    }
    public static class BasisLanDiscoveryProtocol
    {
        public const string ServiceName = "_basisvr._udp";
        public const string ProtocolVersion = "1";
        public const string InstancePrefix = "Basis-";
        public const int MaxStackIdBytes = 64, MaxServerNameBytes = 128, MaxMotdBytes = 384, MaxApplicationNameBytes = 64;
        public static string LimitUtf8(string value, int maxBytes)
        {
            if (string.IsNullOrEmpty(value) || maxBytes <= 0)
            {
                return string.Empty;
            }
            int bytes = 0, length = 0;
            while (length < value.Length)
            {
                char current = value[length];
                bool pair = char.IsHighSurrogate(current) && length + 1 < value.Length && char.IsLowSurrogate(value[length + 1]);
                int size = pair ? 4 : current < 0x80 ? 1 : current < 0x800 ? 2 : 3;
                if (bytes + size > maxBytes)
                {
                    break;
                }
                bytes += size;
                length += pair ? 2 : 1;
            }
            return length == value.Length ? value : value.Substring(0, length);
        }
        public static void AddMetadata(ServiceProfile profile, string encodedKey, string value, int maxBytes)
        {
            if (profile == null)
            {
                throw new ArgumentNullException(nameof(profile));
            }
            if (string.IsNullOrEmpty(encodedKey))
            {
                throw new ArgumentException("TXT key is required.", nameof(encodedKey));
            }
            string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(LimitUtf8(value, maxBytes)));
            for (int index = 0, offset = 0; offset < encoded.Length; index++)
            {
                string chunkKey = encodedKey + "-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
                int chunkLength = Math.Min(TxtValueBudget(chunkKey), encoded.Length - offset);
                profile.AddProperty(chunkKey, encoded.Substring(offset, chunkLength));
                offset += chunkLength;
            }
        }
        public static string ReadMetadata(Dictionary<string, string> properties, string encodedKey, int maxBytes)
        {
            int maxEncodedLength = ((maxBytes + 2) / 3) * 4;
            StringBuilder encoded = new StringBuilder(maxEncodedLength);
            for (int index = 0; properties.TryGetValue(encodedKey + "-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), out string chunk); index++)
            {
                if (chunk.Length > maxEncodedLength - encoded.Length)
                {
                    return string.Empty;
                }
                encoded.Append(chunk);
            }
            if (encoded.Length == 0)
            {
                return string.Empty;
            }
            try
            {
                byte[] bytes = Convert.FromBase64String(encoded.ToString());
                return bytes.Length <= maxBytes ? new UTF8Encoding(false, true).GetString(bytes) : string.Empty;
            }
            catch (Exception ex) when (ex is FormatException || ex is DecoderFallbackException)
            {
                return string.Empty;
            }
        }
        private static int TxtValueBudget(string key)
        {
            return 254 - Encoding.ASCII.GetByteCount(key);
        }
    }
}
