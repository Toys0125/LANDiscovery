using System.IO;
using System.Xml;
using UnityEditor.Android;
using UnityEngine;

namespace Basis.Network.Lan.Editor
{
    public class BasisLanDiscoveryAndroidPermissions : IPostGenerateGradleAndroidProject
    {
        public const string AndroidNamespace = "http://schemas.android.com/apk/res/android";
        public static readonly string[] Permissions = { "android.permission.ACCESS_WIFI_STATE", "android.permission.CHANGE_WIFI_MULTICAST_STATE" };
        public int callbackOrder => 52;
        public void OnPostGenerateGradleAndroidProject(string gradlePath)
        {
            string manifestPath = Path.Combine(gradlePath, "src", "main", "AndroidManifest.xml");
            if (!File.Exists(manifestPath))
            {
                return;
            }
            XmlDocument document = new XmlDocument();
            document.Load(manifestPath);
            XmlElement manifest = document.DocumentElement;
            if (manifest == null || manifest.Name != "manifest")
            {
                return;
            }
            XmlNode application = manifest.SelectSingleNode("application");
            bool changed = false;
            foreach (string permission in Permissions)
            {
                if (HasPermission(manifest, permission))
                {
                    continue;
                }
                XmlElement element = document.CreateElement("uses-permission");
                element.SetAttribute("name", AndroidNamespace, permission);
                if (application != null)
                {
                    manifest.InsertBefore(element, application);
                }
                else
                {
                    manifest.AppendChild(element);
                }
                changed = true;
            }
            if (!changed)
            {
                return;
            }
            document.Save(manifestPath);
            Debug.Log($"[Basis LAN Discovery] Added the Wi-Fi multicast permissions to {manifestPath}");
        }
        public static bool HasPermission(XmlElement manifest, string permission)
        {
            foreach (XmlNode node in manifest.ChildNodes)
            {
                if (node is XmlElement element && element.Name == "uses-permission" && element.GetAttribute("name", AndroidNamespace) == permission)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
