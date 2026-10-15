using Basis.BasisUI;
using Basis.Scripts.Common;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Basis.Network.Lan
{
    [NoAutoStaticsCleanup]
    public static class BasisLanDiscoveryClient
    {
        public const string ShowToLanFile = "HostShowToLan.BAS";
        public static BasisLanAnnouncement Announcement;
        private static volatile bool showToLan;
        public static bool ShowToLan => showToLan;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Boot()
        {
            Shutdown();
            Announcement = new BasisLanAnnouncement(ShouldAnnounce);
            Announcement.Install();
            Application.quitting -= Shutdown;
            Application.quitting += Shutdown;
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Start()
        {
            showToLan = BasisDataStore.LoadInt(ShowToLanFile, 0) != 0;
#if BASIS_SERVERS_PROVIDER
            ServersProvider.HostSettingsBuilders.Remove(BuildHostSettings);
            ServersProvider.HostSettingsBuilders.Add(BuildHostSettings);
#endif
#if !UNITY_SERVER
            BasisLanServersDirectorySource.Initialize();
#endif
        }
        public static void SetShowToLan(bool value)
        {
            showToLan = value;
            BasisDataStore.SaveInt(value ? 1 : 0, ShowToLanFile);
            Announcement?.Refresh();
        }
        public static void BuildHostSettings(RectTransform container)
        {
            PanelToggle toggle = PanelToggle.CreateNewEntry(container);
            toggle.Descriptor.SetTitle(BasisLocalization.Get("menu.servers.hostShowToLan"));
            toggle.Descriptor.SetTooltip(BasisLocalization.Get("menu.servers.hostShowToLan.description"));
            toggle.SetValueWithoutNotify(showToLan);
            toggle.OnValueChanged = SetShowToLan;
        }
        private static bool ShouldAnnounce(Configuration configuration)
        {
            return showToLan;
        }
        private static void Shutdown()
        {
            Application.quitting -= Shutdown;
            Announcement?.Uninstall();
            Announcement = null;
            BasisLanServersDirectorySource.Shutdown();
        }
    }
}
