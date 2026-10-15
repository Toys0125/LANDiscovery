using Basis.Network.Core;
using Basis.Network.Lan;
using System;
using System.IO;
using System.Xml.Serialization;

[assembly: BasisNetworkPackage(typeof(BasisLanDiscoveryServerPackage))]

namespace Basis.Network.Lan
{
    public sealed class BasisLanDiscoveryServerPackage : IBasisNetworkPackage
    {
        public static BasisLanAnnouncement Announcement;
        public void Initialize()
        {
            BasisLanDiscoveryConfig.RegisterDocs();
            Announcement?.Uninstall();
            Announcement = new BasisLanAnnouncement(configuration => BasisLanDiscoveryConfig.Load(configuration).Enabled);
            Announcement.Install();
        }
    }
    [Serializable]
    public class BasisLanDiscoveryConfig
    {
        public const int CurrentConfigVersion = 1;
        public const string FileName = "landiscovery.xml";
        public int ConfigVersion = 0;
        public bool Enabled = true;
        public static void RegisterDocs()
        {
            BasisConfigXmlDocs.Register(typeof(BasisLanDiscoveryConfig), " Basis LAN Discovery (com.basis.landiscovery). Announces this server to Basis clients on the same local network over mDNS/DNS-SD, so it shows up in their Servers panel without typing an address. ", new BasisConfigXmlDocs.FieldDoc("ConfigVersion", " Config schema version, managed automatically. Don't edit by hand. "), new BasisConfigXmlDocs.FieldDoc("Enabled", " Announce this server on the local network. true|false. Default true. The announcement carries the server name, MOTD, port, network stacks, company and product names and whether a password is needed; never the password itself. Read when the server starts and whenever the configuration is applied again. "));
        }
        public static string DefaultPath()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Configuration.ConfigFolderName, FileName);
        }
        public static BasisLanDiscoveryConfig Load(Configuration configuration)
        {
            return configuration != null && configuration.HasFileSupport ? Load(DefaultPath()) : new BasisLanDiscoveryConfig();
        }
        public static BasisLanDiscoveryConfig Load(string path)
        {
            XmlSerializer serializer = new XmlSerializer(typeof(BasisLanDiscoveryConfig));
            try
            {
                if (File.Exists(path))
                {
                    BasisLanDiscoveryConfig loaded;
                    using (StreamReader reader = new StreamReader(path))
                    {
                        loaded = (BasisLanDiscoveryConfig)serializer.Deserialize(reader);
                    }
                    if (BasisConfigXmlDocs.NeedsUpgrade(path, typeof(BasisLanDiscoveryConfig), loaded))
                    {
                        Save(serializer, loaded, path);
                    }
                    return loaded;
                }
                BasisLanDiscoveryConfig created = new BasisLanDiscoveryConfig();
                Save(serializer, created, path);
                return created;
            }
            catch (Exception ex)
            {
                BNL.LogWarning($"Basis LAN discovery could not read {path}: {ex.Message}. Using the defaults.");
                return new BasisLanDiscoveryConfig();
            }
        }
        private static void Save(XmlSerializer serializer, BasisLanDiscoveryConfig config, string path)
        {
            BasisConfigXmlDocs.StampVersion(config);
            string folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }
            using (StreamWriter writer = new StreamWriter(path))
            {
                BasisConfigXmlDocs.Serialize(serializer, typeof(BasisLanDiscoveryConfig), config, writer);
            }
        }
    }
}
