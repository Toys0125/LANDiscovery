using Basis.Network.Core;
using MeaMod.DNS.Model;
using MeaMod.DNS.Multicast;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Basis.Network.Lan
{
    public sealed class BasisLanServerBrowser : IDisposable
    {
        public const int QueryIntervalMs = 2000, MaxRecords = 256, MaxTxtProperties = 32;
        private readonly DomainName serviceName = new DomainName(BasisLanDiscoveryProtocol.ServiceName);
        private readonly object gate = new object();
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private readonly Action<BasisLanAdvertisement, IPAddress> found;
        private readonly Action<Guid> removed;
        private readonly BasisLanIpv4Subnet[] localIpv4Subnets;
        private readonly BasisLanIpv6Subnet[] localIpv6Subnets;
        private MulticastService mdns;
        private ServiceDiscovery discovery;
        private volatile bool disposed;
        public BasisLanServerBrowser(Action<BasisLanAdvertisement, IPAddress> found, Action<Guid> removed, bool useIpv4 = true, bool useIpv6 = true)
        {
            this.found = found ?? throw new ArgumentNullException(nameof(found));
            this.removed = removed ?? throw new ArgumentNullException(nameof(removed));
            localIpv4Subnets = BasisLanAddressUtility.GetLocalIpv4Subnets();
            localIpv6Subnets = BasisLanAddressUtility.GetLocalIpv6Subnets();
            bool ipv4Enabled = useIpv4 && Socket.OSSupportsIPv4, ipv6Enabled = useIpv6 && Socket.OSSupportsIPv6;
            if (!ipv4Enabled && !ipv6Enabled)
            {
                throw new PlatformNotSupportedException("LAN discovery needs IPv4 or IPv6.");
            }
            MulticastService createdMdns = null;
            ServiceDiscovery createdDiscovery = null;
            try
            {
                createdMdns = new MulticastService { UseIpv4 = ipv4Enabled, UseIpv6 = ipv6Enabled, IgnoreDuplicateMessages = true };
                createdDiscovery = new ServiceDiscovery(createdMdns);
                createdDiscovery.ServiceInstanceDiscovered += OnServiceDiscovered;
                createdDiscovery.ServiceInstanceShutdown += OnServiceShutdown;
                mdns = createdMdns;
                discovery = createdDiscovery;
                createdMdns.Start();
                Query();
                _ = Task.Run(() => QueryLoopAsync(cancellation.Token));
            }
            catch
            {
                createdDiscovery?.Dispose();
                createdMdns?.Dispose();
                discovery = null;
                mdns = null;
                cancellation.Dispose();
                throw;
            }
        }
        public void Query()
        {
            ServiceDiscovery current;
            lock (gate)
            {
                if (disposed)
                {
                    return;
                }
                current = discovery;
            }
            try
            {
                current?.QueryServiceInstances(serviceName);
                current?.QueryUnicastServiceInstances(serviceName);
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                if (!disposed)
                {
                    BNL.LogWarning($"Basis LAN discovery query failed: {ex.Message}");
                }
            }
        }
        private async Task QueryLoopAsync(CancellationToken cancellationToken)
        {
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    await Task.Delay(QueryIntervalMs, cancellationToken).ConfigureAwait(false);
                    Query();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    BNL.LogWarning($"Basis LAN discovery stopped browsing: {ex.Message}");
                }
            }
        }
        private void OnServiceDiscovered(object sender, ServiceInstanceDiscoveryEventArgs args)
        {
            if (disposed || args == null)
            {
                return;
            }
            if (TryExtractAdvertisement(args.Message, args.ServiceInstanceName, args.RemoteEndPoint?.Address, out BasisLanAdvertisement advertisement, out IPAddress address, localIpv4Subnets, localIpv6Subnets))
            {
                found(advertisement, address);
            }
        }
        private void OnServiceShutdown(object sender, ServiceInstanceShutdownEventArgs args)
        {
            if (disposed || args == null)
            {
                return;
            }
            if (TryReadInstanceId(args.ServiceInstanceName, out Guid instanceId))
            {
                removed(instanceId);
            }
        }
        public static bool TryExtractAdvertisement(Message message, DomainName serviceInstanceName, IPAddress remoteAddress, out BasisLanAdvertisement advertisement, out IPAddress address, IReadOnlyList<BasisLanIpv4Subnet> localIpv4Subnets = null, IReadOnlyList<BasisLanIpv6Subnet> localIpv6Subnets = null)
        {
            advertisement = default;
            address = null;
            if (message == null || serviceInstanceName == null)
            {
                return false;
            }
            List<ResourceRecord> records = EnumerateRecords(message);
            SRVRecord service = null;
            TXTRecord text = null;
            foreach (ResourceRecord record in records)
            {
                if (!Equals(record.Name, serviceInstanceName))
                {
                    continue;
                }
                if (service == null && record is SRVRecord srv)
                {
                    service = srv;
                }
                else if (text == null && record is TXTRecord txt)
                {
                    text = txt;
                }
            }
            if (service == null || service.Port == 0 || service.Target == null || text?.Strings == null)
            {
                return false;
            }
            Dictionary<string, string> properties = ReadProperties(text.Strings);
            if (!properties.TryGetValue("protocol", out string protocol) || !string.Equals(protocol, BasisLanDiscoveryProtocol.ProtocolVersion, StringComparison.Ordinal) || !properties.TryGetValue("id", out string idText) || !Guid.TryParseExact(idText, "N", out Guid instanceId) || instanceId == Guid.Empty || !properties.TryGetValue("pwd", out string password) || (password != "0" && password != "1"))
            {
                return false;
            }
            address = SelectAddress(records, service.Target, remoteAddress, localIpv4Subnets, localIpv6Subnets);
            if (address == null)
            {
                return false;
            }
            string companyName = BasisLanDiscoveryProtocol.ReadMetadata(properties, "company64", BasisLanDiscoveryProtocol.MaxApplicationNameBytes), productName = BasisLanDiscoveryProtocol.ReadMetadata(properties, "product64", BasisLanDiscoveryProtocol.MaxApplicationNameBytes);
            advertisement = new BasisLanAdvertisement(instanceId, service.Port, password == "1", BasisLanDiscoveryProtocol.ReadMetadata(properties, "stack64", BasisLanDiscoveryProtocol.MaxStackIdBytes), BasisLanDiscoveryProtocol.ReadMetadata(properties, "name64", BasisLanDiscoveryProtocol.MaxServerNameBytes), BasisLanDiscoveryProtocol.ReadMetadata(properties, "motd64", BasisLanDiscoveryProtocol.MaxMotdBytes), companyName.Length == 0 ? BasisNetworkApplication.DefaultCompanyName : companyName, productName.Length == 0 ? BasisNetworkApplication.DefaultProductName : productName);
            return true;
        }
        public static bool TryReadInstanceId(DomainName serviceInstanceName, out Guid instanceId)
        {
            instanceId = Guid.Empty;
            string instance = serviceInstanceName?.ToString() ?? string.Empty;
            int separator = instance.IndexOf('.');
            if (separator >= 0)
            {
                instance = instance.Substring(0, separator);
            }
            return instance.StartsWith(BasisLanDiscoveryProtocol.InstancePrefix, StringComparison.OrdinalIgnoreCase) && Guid.TryParseExact(instance.Substring(BasisLanDiscoveryProtocol.InstancePrefix.Length), "N", out instanceId) && instanceId != Guid.Empty;
        }
        private static List<ResourceRecord> EnumerateRecords(Message message)
        {
            return message.Answers.Concat(message.AuthorityRecords).Concat(message.AdditionalRecords).Where(record => record != null).Take(MaxRecords).ToList();
        }
        private static Dictionary<string, string> ReadProperties(IList<string> values)
        {
            Dictionary<string, string> properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (values == null)
            {
                return properties;
            }
            for (int index = 0; index < values.Count && properties.Count < MaxTxtProperties; index++)
            {
                string value = values[index];
                int separator = value?.IndexOf('=') ?? -1;
                if (separator <= 0)
                {
                    continue;
                }
                string key = value.Substring(0, separator);
                if (!properties.ContainsKey(key))
                {
                    properties.Add(key, value.Substring(separator + 1));
                }
            }
            return properties;
        }
        private static IPAddress SelectAddress(List<ResourceRecord> records, DomainName hostName, IPAddress remoteAddress, IReadOnlyList<BasisLanIpv4Subnet> localIpv4Subnets, IReadOnlyList<BasisLanIpv6Subnet> localIpv6Subnets)
        {
            IPAddress selected = BasisLanAddressUtility.IsUsable(remoteAddress, allowLoopback: true) ? remoteAddress : null;
            bool selectedOnLocalSubnet = IsOnLocalSubnet(selected, localIpv4Subnets, localIpv6Subnets);
            foreach (ResourceRecord record in records)
            {
                if (!(record is AddressRecord addressRecord) || !Equals(record.Name, hostName) || !BasisLanAddressUtility.IsUsable(addressRecord.Address, allowLoopback: true))
                {
                    continue;
                }
                IPAddress candidate = RestoreScope(addressRecord.Address, remoteAddress, localIpv6Subnets);
                bool candidateOnLocalSubnet = IsOnLocalSubnet(candidate, localIpv4Subnets, localIpv6Subnets);
                if (selected == null || (candidateOnLocalSubnet && !selectedOnLocalSubnet) || (candidateOnLocalSubnet == selectedOnLocalSubnet && BasisLanAddressUtility.PreferenceRank(candidate) < BasisLanAddressUtility.PreferenceRank(selected)))
                {
                    selected = candidate;
                    selectedOnLocalSubnet = candidateOnLocalSubnet;
                }
            }
            if (selected != null && HasLocalSubnetsForFamily(selected, localIpv4Subnets, localIpv6Subnets) && !selectedOnLocalSubnet)
            {
                return null;
            }
            return selected;
        }
        private static bool HasLocalSubnetsForFamily(IPAddress address, IReadOnlyList<BasisLanIpv4Subnet> localIpv4Subnets, IReadOnlyList<BasisLanIpv6Subnet> localIpv6Subnets)
        {
            return address?.AddressFamily == AddressFamily.InterNetwork ? localIpv4Subnets?.Count > 0 : address?.AddressFamily == AddressFamily.InterNetworkV6 && localIpv6Subnets?.Count > 0;
        }
        private static bool IsOnLocalSubnet(IPAddress candidate, IReadOnlyList<BasisLanIpv4Subnet> localIpv4Subnets, IReadOnlyList<BasisLanIpv6Subnet> localIpv6Subnets)
        {
            if (candidate?.AddressFamily == AddressFamily.InterNetwork)
            {
                if (localIpv4Subnets == null)
                {
                    return false;
                }
                for (int index = 0; index < localIpv4Subnets.Count; index++)
                {
                    if (BasisLanAddressUtility.IsOnSameIpv4Subnet(candidate, localIpv4Subnets[index]))
                    {
                        return true;
                    }
                }
                return false;
            }
            if (candidate?.AddressFamily != AddressFamily.InterNetworkV6 || localIpv6Subnets == null || (candidate.IsIPv6LinkLocal && candidate.ScopeId == 0))
            {
                return false;
            }
            for (int index = 0; index < localIpv6Subnets.Count; index++)
            {
                if (BasisLanAddressUtility.IsOnSameIpv6Subnet(candidate, localIpv6Subnets[index]))
                {
                    return true;
                }
            }
            return false;
        }
        private static IPAddress RestoreScope(IPAddress address, IPAddress remoteAddress, IReadOnlyList<BasisLanIpv6Subnet> localIpv6Subnets)
        {
            if (address == null || address.AddressFamily != AddressFamily.InterNetworkV6 || !address.IsIPv6LinkLocal || address.ScopeId != 0)
            {
                return address;
            }
            if (remoteAddress != null && remoteAddress.AddressFamily == AddressFamily.InterNetworkV6 && remoteAddress.ScopeId != 0)
            {
                return new IPAddress(address.GetAddressBytes(), remoteAddress.ScopeId);
            }
            long selectedScope = 0;
            if (localIpv6Subnets != null)
            {
                for (int index = 0; index < localIpv6Subnets.Count; index++)
                {
                    BasisLanIpv6Subnet subnet = localIpv6Subnets[index];
                    if (subnet.Address == null || subnet.Address.ScopeId == 0 || !BasisLanAddressUtility.IsOnSameIpv6Subnet(address, subnet))
                    {
                        continue;
                    }
                    if (selectedScope != 0 && selectedScope != subnet.Address.ScopeId)
                    {
                        return address;
                    }
                    selectedScope = subnet.Address.ScopeId;
                }
            }
            return selectedScope == 0 ? address : new IPAddress(address.GetAddressBytes(), selectedScope);
        }
        public void Dispose()
        {
            MulticastService currentMdns;
            ServiceDiscovery currentDiscovery;
            lock (gate)
            {
                if (disposed)
                {
                    return;
                }
                disposed = true;
                try
                {
                    cancellation.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
                currentDiscovery = discovery;
                currentMdns = mdns;
                discovery = null;
                mdns = null;
                if (currentDiscovery != null)
                {
                    currentDiscovery.ServiceInstanceDiscovered -= OnServiceDiscovered;
                    currentDiscovery.ServiceInstanceShutdown -= OnServiceShutdown;
                }
            }
            currentDiscovery?.Dispose();
            currentMdns?.Dispose();
            cancellation.Dispose();
        }
    }
}
