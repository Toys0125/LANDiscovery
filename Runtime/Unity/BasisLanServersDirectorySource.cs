using Basis.BasisUI;
using Basis.Network.Core;
using Basis.Scripts.Device_Management;
using Basis.Scripts.Networking;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Basis.Network.Lan
{
    [NoAutoStaticsCleanup]
    public sealed class BasisLanServersDirectorySource : IServerDirectorySource, IDisposable
    {
        public const string Id = "lan";
        public const string EntryIdPrefix = "lan:";
        public const int EntryLifetimeMs = 5000, CleanupIntervalMs = 1000, MaxTrackedServers = 256;
        private static readonly long EntryLifetimeTicks = (long)(EntryLifetimeMs / 1000.0 * Stopwatch.Frequency);
        public static BasisLanServersDirectorySource Instance;
        private sealed class DiscoveredServer
        {
            public Guid InstanceId;
            public IPAddress Address;
            public long AddressLastSeenTicks, LastSeenTicks;
            public ushort Port;
            public bool RequiresPassword;
            public string NetworkStackId, ServerName, Motd;
        }
        private readonly object gate = new object();
        private readonly Dictionary<Guid, DiscoveredServer> servers = new Dictionary<Guid, DiscoveredServer>();
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private readonly List<BasisLanServerBrowser> browsers = new List<BasisLanServerBrowser>(2);
        private readonly string companyName, productName;
#if UNITY_ANDROID && !UNITY_EDITOR
        private AndroidJavaObject androidMulticastLock;
#endif
        private int notificationQueued;
        private volatile bool disposed;
        public string SourceId => Id;
        public string DisplayName => BasisLocalization.Get("menu.servers.source.lan");
        public bool SupportsAdd => false;
        public event Action SourceChanged;
        private BasisLanServersDirectorySource(string companyName, string productName)
        {
            this.companyName = companyName ?? string.Empty;
            this.productName = productName ?? string.Empty;
        }
        public static void Initialize()
        {
            if (Instance != null)
            {
                return;
            }
            Instance = new BasisLanServersDirectorySource(Application.companyName, Application.productName);
            BasisServerDirectoryRegistry.Register(Instance);
            Instance.StartListening();
        }
        public static void Shutdown()
        {
            BasisLanServersDirectorySource current = Instance;
            Instance = null;
            if (current == null)
            {
                return;
            }
            BasisServerDirectoryRegistry.Unregister(Id);
            current.Dispose();
        }
        public Task<IReadOnlyList<ServerDirectoryEntry>> ListAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<ServerDirectoryEntry> entries = new List<ServerDirectoryEntry>();
            bool removedExpired;
            lock (gate)
            {
                removedExpired = PruneExpiredLocked(Stopwatch.GetTimestamp());
                foreach (DiscoveredServer server in servers.Values)
                {
                    ServerDirectoryEntry entry = BuildEntry(server);
                    if (entry != null)
                    {
                        entries.Add(entry);
                    }
                }
            }
            if (removedExpired)
            {
                QueueSourceChanged();
            }
            return Task.FromResult<IReadOnlyList<ServerDirectoryEntry>>(entries);
        }
        public Task RefreshAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int index = 0; index < browsers.Count; index++)
            {
                browsers[index].Query();
            }
            if (PruneExpired())
            {
                QueueSourceChanged();
            }
            return Task.CompletedTask;
        }
        public static string PickStack(string advertisedStacks)
        {
            foreach (string stack in BasisNetworkStackRegistry.ParseStackList(advertisedStacks))
            {
                if (BasisNetworkStackRegistry.IsRegistered(stack))
                {
                    return stack;
                }
            }
            return null;
        }
        private void StartListening()
        {
            AcquireAndroidMulticastLock();
#if UNITY_ANDROID && !UNITY_EDITOR
            if (Socket.OSSupportsIPv4)
            {
                TryStartBrowser(true, false, "IPv4");
            }
            if (Socket.OSSupportsIPv6)
            {
                TryStartBrowser(false, true, "IPv6");
            }
#else
            TryStartBrowser(Socket.OSSupportsIPv4, Socket.OSSupportsIPv6, "IP");
#endif
            if (browsers.Count == 0)
            {
                ReleaseAndroidMulticastLock();
                return;
            }
            _ = Task.Run(() => CleanupLoopAsync(cancellation.Token));
        }
        private void TryStartBrowser(bool useIpv4, bool useIpv6, string familyName)
        {
            try
            {
                browsers.Add(new BasisLanServerBrowser(ProcessAdvertisement, RemoveAdvertisement, useIpv4, useIpv6));
            }
            catch (Exception ex)
            {
                BasisDebug.LogWarning($"LAN discovery could not start over {familyName}: {ex.Message}", BasisDebug.LogTag.Networking);
            }
        }
        private void AcquireAndroidMulticastLock()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using AndroidJavaClass unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using AndroidJavaObject activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
                using AndroidJavaObject applicationContext = activity.Call<AndroidJavaObject>("getApplicationContext");
                using AndroidJavaObject wifiManager = applicationContext.Call<AndroidJavaObject>("getSystemService", "wifi");
                androidMulticastLock = wifiManager.Call<AndroidJavaObject>("createMulticastLock", "BasisLanDiscovery");
                androidMulticastLock.Call("setReferenceCounted", false);
                androidMulticastLock.Call("acquire");
            }
            catch (Exception ex)
            {
                androidMulticastLock?.Dispose();
                androidMulticastLock = null;
                BasisDebug.LogWarning($"LAN discovery could not take the Android multicast lock: {ex.Message}", BasisDebug.LogTag.Networking);
            }
#endif
        }
        private void ReleaseAndroidMulticastLock()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (androidMulticastLock == null)
            {
                return;
            }
            try
            {
                if (androidMulticastLock.Call<bool>("isHeld"))
                {
                    androidMulticastLock.Call("release");
                }
            }
            catch (Exception ex)
            {
                BasisDebug.LogWarning($"LAN discovery could not release the Android multicast lock: {ex.Message}", BasisDebug.LogTag.Networking);
            }
            finally
            {
                androidMulticastLock.Dispose();
                androidMulticastLock = null;
            }
#endif
        }
        private void ProcessAdvertisement(BasisLanAdvertisement advertisement, IPAddress address)
        {
            if (disposed || address == null || !BasisNetworkApplication.Matches(companyName, productName, advertisement.CompanyName, advertisement.ProductName))
            {
                return;
            }
            bool changed;
            long nowTicks = Stopwatch.GetTimestamp();
            lock (gate)
            {
                if (disposed)
                {
                    return;
                }
                changed = PruneExpiredLocked(nowTicks);
                bool isNew = !servers.TryGetValue(advertisement.InstanceId, out DiscoveredServer existing);
                if (isNew)
                {
                    if (servers.Count >= MaxTrackedServers)
                    {
                        RemoveOldestServerLocked();
                    }
                    existing = new DiscoveredServer { InstanceId = advertisement.InstanceId };
                    servers.Add(advertisement.InstanceId, existing);
                    changed = true;
                }
                changed |= UpdateAddressLocked(existing, address, nowTicks);
                if (!isNew)
                {
                    changed |= existing.Port != advertisement.ServerPort || existing.RequiresPassword != advertisement.RequiresPassword || !string.Equals(existing.NetworkStackId, advertisement.NetworkStackId, StringComparison.Ordinal) || !string.Equals(existing.ServerName, advertisement.ServerName, StringComparison.Ordinal) || !string.Equals(existing.Motd, advertisement.Motd, StringComparison.Ordinal);
                }
                existing.Port = advertisement.ServerPort;
                existing.RequiresPassword = advertisement.RequiresPassword;
                existing.NetworkStackId = advertisement.NetworkStackId;
                existing.ServerName = advertisement.ServerName;
                existing.Motd = advertisement.Motd;
                existing.LastSeenTicks = nowTicks;
            }
            if (changed)
            {
                QueueSourceChanged();
            }
        }
        private void RemoveAdvertisement(Guid instanceId)
        {
            bool removed;
            lock (gate)
            {
                removed = servers.Remove(instanceId);
            }
            if (removed)
            {
                QueueSourceChanged();
            }
        }
        private async Task CleanupLoopAsync(CancellationToken cancellationToken)
        {
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    await Task.Delay(CleanupIntervalMs, cancellationToken).ConfigureAwait(false);
                    if (PruneExpired())
                    {
                        QueueSourceChanged();
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }
        private bool PruneExpired()
        {
            lock (gate)
            {
                return PruneExpiredLocked(Stopwatch.GetTimestamp());
            }
        }
        private bool PruneExpiredLocked(long nowTicks)
        {
            List<Guid> expired = null;
            foreach (KeyValuePair<Guid, DiscoveredServer> pair in servers)
            {
                if (nowTicks - pair.Value.LastSeenTicks > EntryLifetimeTicks)
                {
                    (expired ??= new List<Guid>()).Add(pair.Key);
                }
            }
            if (expired == null)
            {
                return false;
            }
            foreach (Guid id in expired)
            {
                servers.Remove(id);
            }
            return true;
        }
        private static bool UpdateAddressLocked(DiscoveredServer server, IPAddress address, long nowTicks)
        {
            if (server.Address == null || (!Equals(server.Address, address) && nowTicks - server.AddressLastSeenTicks > EntryLifetimeTicks))
            {
                server.Address = address;
                server.AddressLastSeenTicks = nowTicks;
                return true;
            }
            if (Equals(server.Address, address))
            {
                server.AddressLastSeenTicks = nowTicks;
            }
            return false;
        }
        private void RemoveOldestServerLocked()
        {
            Guid oldestId = Guid.Empty;
            long oldestTicks = long.MaxValue;
            foreach (KeyValuePair<Guid, DiscoveredServer> pair in servers)
            {
                if (pair.Value.LastSeenTicks < oldestTicks)
                {
                    oldestTicks = pair.Value.LastSeenTicks;
                    oldestId = pair.Key;
                }
            }
            if (oldestId != Guid.Empty)
            {
                servers.Remove(oldestId);
            }
        }
        private static ServerDirectoryEntry BuildEntry(DiscoveredServer server)
        {
            string stackId = PickStack(server.NetworkStackId);
            if (stackId == null || server.Address == null)
            {
                return null;
            }
            string address = server.Address.ToString(), port = server.Port.ToString(CultureInfo.InvariantCulture);
            string password = server.RequiresPassword ? SavedServersDirectorySource.DefaultServerPassword : string.Empty;
            ConnectionTarget target = new ConnectionTarget(stackId, server.Address.AddressFamily == AddressFamily.InterNetworkV6 ? "[" + address + "]:" + port : address + ":" + port);
            target.Set(ConnectionTarget.Keys.Address, address);
            target.Set(ConnectionTarget.Keys.Port, port);
            target.Set(ConnectionTarget.Keys.Password, password);
            return new ServerDirectoryEntry
            {
                Id = EntryIdPrefix + server.InstanceId.ToString("N"),
                SourceId = Id,
                DisplayName = string.IsNullOrWhiteSpace(server.ServerName) ? address : server.ServerName,
                Description = server.Motd ?? string.Empty,
                Password = password,
                HasPassword = server.RequiresPassword,
                Target = target,
                CanEdit = false,
                CanRemove = false,
                CanAutoConnect = false,
            };
        }
        private void QueueSourceChanged()
        {
            if (Interlocked.Exchange(ref notificationQueued, 1) != 0)
            {
                return;
            }
            BasisDeviceManagement.EnqueueOnMainThread(() =>
            {
                Interlocked.Exchange(ref notificationQueued, 0);
                if (disposed)
                {
                    return;
                }
                try
                {
                    SourceChanged?.Invoke();
                }
                catch (Exception ex)
                {
                    BasisDebug.LogError($"LAN discovery SourceChanged handler threw: {ex.Message}", BasisDebug.LogTag.Networking);
                }
            });
        }
        public void Dispose()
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
            for (int index = 0; index < browsers.Count; index++)
            {
                try
                {
                    browsers[index].Dispose();
                }
                catch (Exception ex)
                {
                    BasisDebug.LogWarning($"LAN discovery could not stop cleanly: {ex.Message}", BasisDebug.LogTag.Networking);
                }
            }
            browsers.Clear();
            ReleaseAndroidMulticastLock();
            cancellation.Dispose();
            lock (gate)
            {
                servers.Clear();
            }
        }
    }
}
