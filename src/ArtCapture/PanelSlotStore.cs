using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ArtCapture
{
    // One atomic file per resource, scoped to the local Windows user.
    sealed class PanelSlotStore
    {
        readonly string directory;
        internal PanelSlotStore(string directory) { this.directory = directory; }

        string FileFor(string resource)
        {
            using (var hash = SHA256.Create())
                return Path.Combine(directory, BitConverter.ToString(hash.ComputeHash(
                    Encoding.UTF8.GetBytes(resource.ToUpperInvariant()))).Replace("-", "") + ".txt");
        }

        internal int Read(string resource, out string binding)
        {
            binding = "";
            string path = FileFor(resource);
            string[] fields;
            try { fields = File.ReadAllLines(path); }
            catch (FileNotFoundException) { return 0; }
            catch (DirectoryNotFoundException) { return 0; }
            int slot;
            if (fields.Length < 1 || fields.Length > 2 || !int.TryParse(fields[0], NumberStyles.None,
                CultureInfo.InvariantCulture, out slot) || slot < 1 || slot > 255)
                throw new InvalidDataException("槽位登记格式异常，请重新登记。");
            if (fields.Length == 2) binding = fields[1];
            return slot;
        }

        internal void Save(string resource, int slot, string binding)
        {
            string path = FileFor(resource);
            if (slot == 0) { if (Directory.Exists(directory)) File.Delete(path); return; }
            Directory.CreateDirectory(directory);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllLines(temp, new[] { slot.ToString(CultureInfo.InvariantCulture), binding ?? "" });
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
