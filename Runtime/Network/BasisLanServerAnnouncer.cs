using Basis.Network.Core;
using MeaMod.DNS.Model;
using MeaMod.DNS.Multicast;
using System;
using System.Net;

namespace Basis.Network.Lan
{
    public sealed class BasisLanServerAnnouncer : IDisposable
    {
        private readonly object gate = new object();
        private ServiceDiscovery discovery;
        private ServiceProfile profile;
        private bool disposed;
        public BasisLanServerAnnouncer(Guid instanceId, ushort serverPort, string networkStackId, string serverName, string motd, bool requiresPassword, string companyName, string productName)
        {
            if (instanceId == Guid.Empty)
            {
                throw new ArgumentException("LAN server instance ID cannot be empty.", nameof(instanceId));
            }
            if (serverPort == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(serverPort));
            }
            ServiceDiscovery created = null;
            try
            {
                created = new ServiceDiscovery();
                created.Mdns.IgnoreDuplicateMessages = true;
                ServiceProfile advertised = CreateProfile(instanceId, serverPort, networkStackId, serverName, motd, requiresPassword, companyName, productName, GetAdvertisedAddresses());
                created.Advertise(advertised);
                profile = advertised;
                discovery = created;
            }
            catch
            {
                created?.Dispose();
                throw;
            }
        }
        public static ServiceProfile CreateProfile(Guid instanceId, ushort serverPort, string networkStackId, string serverName, string motd, bool requiresPassword, string companyName, string productName, IPAddress[] addresses)
        {
            string id = instanceId.ToString("N");
            ServiceProfile created = new ServiceProfile(new DomainName(BasisLanDiscoveryProtocol.InstancePrefix + id), new DomainName(BasisLanDiscoveryProtocol.ServiceName), serverPort, addresses ?? Array.Empty<IPAddress>());
            created.AddProperty("protocol", BasisLanDiscoveryProtocol.ProtocolVersion);
            created.AddProperty("id", id);
            BasisLanDiscoveryProtocol.AddMetadata(created, "stack64", string.IsNullOrWhiteSpace(networkStackId) ? BasisNetworkStackRegistry.DefaultId : networkStackId, BasisLanDiscoveryProtocol.MaxStackIdBytes);
            BasisLanDiscoveryProtocol.AddMetadata(created, "name64", string.IsNullOrWhiteSpace(serverName) ? "Basis Server" : serverName, BasisLanDiscoveryProtocol.MaxServerNameBytes);
            BasisLanDiscoveryProtocol.AddMetadata(created, "motd64", motd ?? string.Empty, BasisLanDiscoveryProtocol.MaxMotdBytes);
            BasisLanDiscoveryProtocol.AddMetadata(created, "company64", string.IsNullOrEmpty(companyName) ? BasisNetworkApplication.DefaultCompanyName : companyName, BasisLanDiscoveryProtocol.MaxApplicationNameBytes);
            BasisLanDiscoveryProtocol.AddMetadata(created, "product64", string.IsNullOrEmpty(productName) ? BasisNetworkApplication.DefaultProductName : productName, BasisLanDiscoveryProtocol.MaxApplicationNameBytes);
            created.AddProperty("pwd", requiresPassword ? "1" : "0");
            return created;
        }
        private static IPAddress[] GetAdvertisedAddresses()
        {
            IPAddress[] addresses = BasisLanAddressUtility.GetPreferredAdvertisedAddresses();
            if (addresses.Length == 0)
            {
                BNL.LogWarning("Basis LAN discovery found no usable local addresses; clients will use the address the announcement came from.");
            }
            return addresses;
        }
        public void Dispose()
        {
            ServiceDiscovery current;
            ServiceProfile advertised;
            lock (gate)
            {
                if (disposed)
                {
                    return;
                }
                disposed = true;
                current = discovery;
                advertised = profile;
                discovery = null;
                profile = null;
            }
            if (current == null)
            {
                return;
            }
            try
            {
                if (advertised != null)
                {
                    current.Unadvertise(advertised);
                }
            }
            catch (Exception ex)
            {
                BNL.LogWarning($"Basis LAN discovery goodbye failed: {ex.Message}");
            }
            finally
            {
                current.Dispose();
            }
        }
    }
}
