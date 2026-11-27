using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;

namespace ArtCapture
{
    [DataContract]
    sealed class CsvTimingMetadata
    {
        [DataMember(IsRequired = true)] public int FormatVersion;
        [DataMember(IsRequired = true)] public int CardIndex;
        [DataMember(IsRequired = true)] public int RoundNumber;
        [DataMember(IsRequired = true)] public int[] Channels;
        [DataMember(IsRequired = true)] public int TotalPoints;
        [DataMember(IsRequired = true)] public int SampleRateHertz;
        [DataMember(IsRequired = true)] public int PreTriggerPoints;
        [DataMember(IsRequired = true)] public string CsvSha256;

        static bool ValidTiming(int hz, int preTrigger, int n)
        {
            return hz >= RoundController.MinimumRateHz && hz <= RoundController.MaximumRateHz &&
                preTrigger >= 0 && preTrigger <= n;
        }

        static string Hex(byte[] hash) { return BitConverter.ToString(hash).Replace("-", ""); }

        public static SHA256 CreateHash()
        {
            try { return new SHA256CryptoServiceProvider(); }
            catch (CryptographicException) { return null; }
        }

        // The CSV is authoritative. Publish the optional file only after its CSV was committed.
        public static void TrySave(string csv, StoredRecord record, byte[] digest)
        {
            if (digest == null || !ValidTiming(record.SampleRateHertz, record.PreTriggerPoints, record.TotalPoints)) return;
            string temp = null;
            try
            {
                var data = new CsvTimingMetadata {
                    FormatVersion = 1, CardIndex = record.CardIndex, RoundNumber = record.RoundNumber,
                    Channels = record.Channels.ToArray(), TotalPoints = record.TotalPoints,
                    SampleRateHertz = record.SampleRateHertz, PreTriggerPoints = record.PreTriggerPoints,
                    CsvSha256 = Hex(digest)
                };
                string path = Path.ChangeExtension(Path.GetFullPath(csv), ".artcapture.json");
                string candidate = Path.Combine(Path.GetDirectoryName(path), Path.GetRandomFileName() + ".partial");
                using (var stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    temp = candidate;
                    new DataContractJsonSerializer(typeof(CsvTimingMetadata)).WriteObject(stream, data);
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                temp = null;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SerializationException) { }
            catch (System.Security.SecurityException) { }
            finally
            {
                if (temp != null)
                    try { File.Delete(temp); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    catch (System.Security.SecurityException) { }
            }
        }

        // Missing or mismatched metadata leaves SampleRateHertz at zero for manual confirmation.
        public static void TryRestore(string csv, StoredRecord record, byte[] digest)
        {
            if (digest == null) return;
            try
            {
                string path = Path.ChangeExtension(csv, ".artcapture.json");
                using (var stream = File.OpenRead(path))
                {
                    if (stream.Length > 16384) return;
                    // Version 1 is a flat object (numbers, a channel array and a hex digest).
                    // The framework deserializer otherwise accepts another object after it.
                    string json;
                    using (var reader = new StreamReader(stream, new UTF8Encoding(false, true)))
                        json = reader.ReadToEnd().Trim();
                    if (json.Length < 2 || json[0] != '{' || json.IndexOf('{', 1) >= 0 || json.IndexOf('}') != json.Length - 1) return;
                    CsvTimingMetadata data;
                    using (var input = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                        data = (CsvTimingMetadata)new DataContractJsonSerializer(typeof(CsvTimingMetadata)).ReadObject(input);
                    if (data == null || data.FormatVersion != 1 || data.CardIndex != record.CardIndex ||
                        data.RoundNumber != record.RoundNumber || data.TotalPoints != record.TotalPoints ||
                        data.Channels == null || !record.Channels.SequenceEqual(data.Channels) ||
                        !string.Equals(data.CsvSha256, Hex(digest), StringComparison.OrdinalIgnoreCase) ||
                        !ValidTiming(data.SampleRateHertz, data.PreTriggerPoints, record.TotalPoints)) return;
                    record.SampleRateHertz = data.SampleRateHertz;
                    record.PreTriggerPoints = data.PreTriggerPoints;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SerializationException) { }
            catch (System.Xml.XmlException) { }
            catch (DecoderFallbackException) { }
            catch (System.Security.SecurityException) { }
        }
    }
}
