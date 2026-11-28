using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace ArtCapture
{
    // Windows bus-reported user-facing number (CM_DRP_UI_NUMBER), never PCI address or enumeration order.
    sealed class SlotEvidence
    {
        internal string Resource;
        internal int Number;
        internal string BoardId, Location, InstanceId, LocationInfo, ParentId;
        internal int Bus = -1, Address = -1, ParentSlot;
        internal bool ParentIsOnlyChild;
        [DllImport("cfgmgr32.dll")]
        static extern int CM_Get_Parent(out uint parent, uint node, uint flags);
        [DllImport("cfgmgr32.dll")]
        static extern int CM_Get_Child(out uint child, uint parent, uint flags);
        [DllImport("cfgmgr32.dll")]
        static extern int CM_Get_Sibling(out uint sibling, uint node, uint flags);
        [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
        static extern int CM_Get_Device_IDW(uint node, StringBuilder buffer, uint length, uint flags);
        static int NumberAt(uint node, uint property)
        {
            uint type, value, size = 4;
            return CM_Get_DevNode_Registry_PropertyW(node, property, out type, out value, ref size, 0) == 0 &&
                type == 4 && size == 4 ? unchecked((int)value) : -1;
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Locate_DevNodeW(out uint node, string instance, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_DevNode_Registry_PropertyW(uint node, uint property, out uint type,
            out uint value, ref uint size, uint flags);

        [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_Registry_PropertyW", ExactSpelling = true)]
        static extern int GetStringList(uint node, uint property, out uint type, [Out] byte[] buffer, ref uint size, uint flags);

        internal static SlotEvidence Read(string instance, string name, List<string> notes)
        {
            uint node, value, type, size = 4;
            var evidence = new SlotEvidence { InstanceId = instance };
            string keyNames = "";
            if (CM_Locate_DevNodeW(out node, instance, 0) == 0)
            {
                if (CM_Get_DevNode_Registry_PropertyW(node, 0x11, out type, out value, ref size, 0) == 0 &&
                    type == 4 && size == 4 && value > 0 && value <= 255) evidence.Number = (int)value;
                // A location-derived instance ID can survive a board replacement in the same socket.
                size = 4;
                if (CM_Get_DevNode_Registry_PropertyW(node, 0x10, out type, out value, ref size, 0) == 0 &&
                    type == 4 && size == 4 && (value & 0x10) != 0)
                    evidence.BoardId = instance;
                evidence.Bus = NumberAt(node, 0x16);
                evidence.Address = NumberAt(node, 0x1D);
                uint parent, child, sibling;
                if (CM_Get_Parent(out parent, node, 0) == 0)
                {
                    var id = new StringBuilder(256);
                    if (CM_Get_Device_IDW(parent, id, 256, 0) == 0) evidence.ParentId = id.ToString();
                    evidence.ParentSlot = NumberAt(parent, 0x11);
                    evidence.ParentIsOnlyChild = evidence.ParentId != null && evidence.ParentId.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)
                        && CM_Get_Child(out child, parent, 0) == 0 && child == node && CM_Get_Sibling(out sibling, child, 0) == 13;
                }
                byte[] paths = new byte[8192];
                size = (uint)paths.Length;
                if (GetStringList(node, 0x0E, out type, paths, ref size, 0) == 0 && type == 1)
                    evidence.LocationInfo = Encoding.Unicode.GetString(paths, 0, (int)size).TrimEnd('\0');
                size = (uint)paths.Length;
                if (GetStringList(node, 0x24, out type, paths, ref size, 0) == 0 && type == 7 && size <= paths.Length)
                    evidence.Location = string.Join("|", Encoding.Unicode.GetString(paths, 0, (int)size)
                        .Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries).OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
            }

            var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            DmcResources.ReadRow(name, aliases);
            // Some drivers expose their resource alias under this individual device instance.
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + instance + @"\Device Parameters"))
                {
                    if (key != null) keyNames = string.Join(",", key.GetValueNames());
                    string alias = key == null ? null : key.GetValue("ResourceName") as string;
                    if (!string.IsNullOrWhiteSpace(alias)) aliases[alias.Trim()] = "";
                }
            }
            catch (UnauthorizedAccessException) { aliases.Clear(); }
            catch (System.Security.SecurityException) { aliases.Clear(); }
            catch (System.IO.IOException) { aliases.Clear(); }
            if (aliases.Count == 1) evidence.Resource = aliases.Keys.First();
            notes.Add("槽位探测：总线槽号 " + (evidence.Number > 0 ? evidence.Number.ToString() : "未报告")
                + "，设备资源 " + (evidence.Resource ?? "未能唯一关联"));
            notes.Add("InstanceId=" + instance + " UI_NUMBER=" + evidence.Number + " ParentUI=" + evidence.ParentSlot +
                " Bus/Dev/Func=" + evidence.Bus + "/" + (evidence.Address >> 16) + "/" + (evidence.Address & 65535) +
                " LocationInfo=" + evidence.LocationInfo + " LocationPaths=" + evidence.Location +
                " UniqueIdBit=" + (evidence.BoardId != null) + " DeviceParameters=[" + keyNames + "]");
            return evidence;
        }

        internal static int Resolve(List<SlotEvidence> devices, string resource)
        {
            var matches = devices.Where(d => string.Equals(d.Resource, resource, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count != 1) return 0;
            int n = matches[0].ReportedSlot;
            return n > 0 && devices.Count(d => d.Number == n || (d.ParentIsOnlyChild && d.ParentSlot == n)) == 1 ? n : 0;
        }

        int ReportedSlot { get { return Number > 0 ? Number : ParentIsOnlyChild && ParentSlot > 0 && ParentSlot <= 255 ? ParentSlot : 0; } }

        internal static string Fingerprint(List<SlotEvidence> devices, string resource, string model, string versions)
        {
            string uid = Binding(devices, resource);
            if (devices.Count == 0 || devices.Any(d => string.IsNullOrWhiteSpace(d.InstanceId)) ||
                devices.Select(d => d.InstanceId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != devices.Count ||
                devices.Any(d => string.IsNullOrWhiteSpace(d.Location) && (d.Bus < 0 || d.Address < 0)) ||
                string.IsNullOrWhiteSpace(versions) || string.IsNullOrWhiteSpace(model) || model == "待现场核对") return "";
            var inventory = devices.Select(d => string.Join(";", d.InstanceId, d.Location, d.Bus, d.Address, d.Number,
                d.ParentId, d.ParentSlot, d.BoardId)).OrderBy(s => s, StringComparer.OrdinalIgnoreCase);
            string payload = string.Join("\n", inventory) + "\n" + resource + "\n" + model + "\n" + versions + "\n" + uid;
            using (var hash = SHA256.Create())
                return (uid.Length == 0 ? "topo:" : "uid:") + Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(payload.ToUpperInvariant())));
        }

        internal static string Binding(List<SlotEvidence> devices, string resource)
        {
            var matches = devices.Where(d => string.Equals(d.Resource, resource, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1) return "";
            var card = matches[0];
            if (string.IsNullOrWhiteSpace(card.BoardId) || string.IsNullOrWhiteSpace(card.Location) ||
                devices.Count(d => string.Equals(d.BoardId, card.BoardId, StringComparison.OrdinalIgnoreCase)) != 1 ||
                devices.Count(d => string.Equals(d.Location, card.Location, StringComparison.OrdinalIgnoreCase)) != 1 ||
                (card.Number > 0 && Resolve(devices, resource) == 0)) return "";
            using (var hash = SHA256.Create())
                return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(
                    (card.BoardId + "\n" + card.Location + "\n" + card.Number).ToUpperInvariant())));
        }
    }
}
