using Basis.Network.Core;
using System;

namespace Basis.Network.Lan
{
    public sealed class BasisLanAnnouncement
    {
        private readonly object gate = new object();
        private readonly Func<Configuration, bool> shouldAnnounce;
        private BasisLanServerAnnouncer announcer;
        private string announced;
        private Guid instanceId;
        public BasisLanAnnouncement(Func<Configuration, bool> shouldAnnounce)
        {
            this.shouldAnnounce = shouldAnnounce;
        }
        public bool IsAnnouncing
        {
            get
            {
                lock (gate)
                {
                    return announcer != null;
                }
            }
        }
        public void Install()
        {
            NetworkServer.ServerStarted -= OnServerStarted;
            NetworkServer.ServerStarted += OnServerStarted;
            NetworkServer.ConfigurationApplied -= Refresh;
            NetworkServer.ConfigurationApplied += Refresh;
            NetworkServer.ServerStopping -= OnServerStopping;
            NetworkServer.ServerStopping += OnServerStopping;
            if (NetworkServer.Server != null && NetworkServer.Configuration != null)
            {
                OnServerStarted(NetworkServer.Configuration);
            }
        }
        public void Uninstall()
        {
            NetworkServer.ServerStarted -= OnServerStarted;
            NetworkServer.ConfigurationApplied -= Refresh;
            NetworkServer.ServerStopping -= OnServerStopping;
            OnServerStopping();
        }
        public void Refresh()
        {
            Refresh(NetworkServer.Configuration);
        }
        public void Refresh(Configuration configuration)
        {
            lock (gate)
            {
                bool wanted = configuration != null && instanceId != Guid.Empty && NetworkServer.Server != null && Wants(configuration);
                string description = wanted ? Describe(configuration) : null;
                if (string.Equals(description, announced, StringComparison.Ordinal))
                {
                    return;
                }
                StopLocked();
                if (!wanted)
                {
                    return;
                }
                try
                {
                    announcer = new BasisLanServerAnnouncer(instanceId, configuration.SetPort, StackList(configuration.NetworkStackId), configuration.ServerName, configuration.ServerMotd, RequiresPassword(configuration), configuration.CompanyName, configuration.ProductName);
                    announced = description;
                    BNL.Log($"Announcing this server on the local network (port {configuration.SetPort}).");
                }
                catch (Exception ex)
                {
                    BNL.LogWarning($"Basis LAN discovery could not announce this server: {ex.Message}");
                }
            }
        }
        public void Stop()
        {
            lock (gate)
            {
                StopLocked();
            }
        }
        public static bool RequiresPassword(Configuration configuration)
        {
            return configuration.UseAuth && !string.IsNullOrEmpty(configuration.Password);
        }
        public static string StackList(string networkStackId)
        {
            return string.Join(",", BasisNetworkStackRegistry.ParseStackList(networkStackId));
        }
        public static string Describe(Configuration configuration)
        {
            return string.Join("\n", configuration.SetPort.ToString(System.Globalization.CultureInfo.InvariantCulture), StackList(configuration.NetworkStackId), configuration.ServerName ?? string.Empty, configuration.ServerMotd ?? string.Empty, RequiresPassword(configuration) ? "1" : "0", configuration.CompanyName ?? string.Empty, configuration.ProductName ?? string.Empty);
        }
        private void OnServerStarted(Configuration configuration)
        {
            lock (gate)
            {
                StopLocked();
                instanceId = Guid.NewGuid();
            }
            Refresh(configuration);
        }
        private void OnServerStopping()
        {
            lock (gate)
            {
                instanceId = Guid.Empty;
                StopLocked();
            }
        }
        private bool Wants(Configuration configuration)
        {
            if (shouldAnnounce == null)
            {
                return true;
            }
            try
            {
                return shouldAnnounce(configuration);
            }
            catch (Exception ex)
            {
                BNL.LogWarning($"Basis LAN discovery could not read whether to announce: {ex.Message}");
                return false;
            }
        }
        private void StopLocked()
        {
            BasisLanServerAnnouncer previous = announcer;
            announcer = null;
            announced = null;
            if (previous == null)
            {
                return;
            }
            try
            {
                previous.Dispose();
            }
            catch (Exception ex)
            {
                BNL.LogWarning($"Basis LAN discovery could not stop announcing cleanly: {ex.Message}");
            }
        }
    }
}
