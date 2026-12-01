using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;

namespace ArtCapture
{
    [DataContract]
    sealed class CardPreset
    {
        [DataMember] public string DeviceId, Model, Range, Source, Edge;
        [DataMember] public int Channel;
        [DataMember] public decimal Threshold;
        [DataMember] public bool Participating;
        [DataMember(EmitDefaultValue = false)] public int InvertedChannels;
    }

    [DataContract]
    sealed class AcquisitionPreset
    {
        [DataMember] public int Mode, Channels, Hertz, Points, PreTrigger, WaitSeconds;
        [DataMember] public string Unit, Target;
        [DataMember] public CardPreset[] Cards;

        public void Validate()
        {
            if (Mode < 0 || Mode > 2 || !AcquisitionChannels.IsValidMask(Channels) ||
                Hertz < RoundController.MinimumRateHz || Hertz > RoundController.MaximumRateHz ||
                (Unit != "Hz" && Unit != "kHz" && Unit != "MHz") ||
                Points < 1 || Points > 100000000 || PreTrigger < 0 || PreTrigger > 100000000 ||
                WaitSeconds < 1 || WaitSeconds > 3600 || Cards == null || Cards.Length > 5)
                throw new InvalidDataException("方案中的公共设置无效。");
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var card in Cards)
                if (card == null || string.IsNullOrWhiteSpace(card.DeviceId) || !ids.Add(card.DeviceId) ||
                    card.InvertedChannels < 0 || card.InvertedChannels > 255 || card.Channel < 0 || card.Channel > 7 || Math.Abs(card.Threshold) > 1000000m ||
                    (card.Source != "模拟边沿" && card.Source != "数字 PFI" && card.Source != "软件触发") ||
                    (card.Edge != "上升沿" && card.Edge != "下降沿"))
                    throw new InvalidDataException("方案中的采集卡设置无效。");
        }
    }

    sealed class PresetStore
    {
        [DataContract]
        sealed class Named
        {
            [DataMember] public string Name;
            [DataMember] public AcquisitionPreset Settings;
        }

        [DataContract]
        sealed class Document
        {
            [DataMember] public List<Named> Presets = new List<Named>();
            [DataMember] public AcquisitionPreset Last;
        }

        readonly string path;
        readonly Document memory = new Document();

        // A null path keeps manual presets local to this simulation.
        public PresetStore(string path) { this.path = path; }

        Document Read()
        {
            if (path == null) return memory;
            if (!File.Exists(path)) return new Document();
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                var doc = (Document)new DataContractJsonSerializer(typeof(Document)).ReadObject(input);
                if (doc == null || doc.Presets == null || doc.Presets.Any(n => n == null || string.IsNullOrWhiteSpace(n.Name) || n.Settings == null))
                    throw new InvalidDataException("参数方案文件格式无效。");
                foreach (var entry in doc.Presets) MigrateChannels(entry.Settings);
                if (doc.Last != null) MigrateChannels(doc.Last);
                return doc;
            }
        }

        static void MigrateChannels(AcquisitionPreset preset)
        {
            if (preset.Channels >= 0 && preset.Channels <= 255)
                preset.Channels = AcquisitionChannels.NormalizeChannelMask(preset.Channels);
        }

        void Change(Action<Document> edit)
        {
            if (path == null) { edit(memory); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            // Serialize read-modify-replace across simultaneous ArtCapture instances.
            using (var mutex = new Mutex(false, @"Local\ArtCapture.ParameterPresets"))
            {
                try
                {
                    if (!mutex.WaitOne(2000)) throw new IOException("参数方案文件正在使用。");
                }
                catch (AbandonedMutexException) { }
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    var doc = Read();
                    edit(doc);
                    using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        new DataContractJsonSerializer(typeof(Document)).WriteObject(file, doc);
                        file.Flush(true);
                    }
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                }
                finally
                {
                    try { if (File.Exists(temp)) File.Delete(temp); }
                    finally { mutex.ReleaseMutex(); }
                }
            }
        }

        static bool Matches(Named item, string name) { return String.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase); }
        public string[] Names() { return Read().Presets.Select(p => p.Name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToArray(); }
        public AcquisitionPreset Load(string name)
        {
            var entry = Read().Presets.FirstOrDefault(p => Matches(p, name));
            if (entry == null) throw new InvalidDataException("找不到该方案。");
            entry.Settings.Validate();
            return entry.Settings;
        }
        public AcquisitionPreset LoadLast()
        {
            var result = Read().Last;
            if (result != null) result.Validate();
            return result;
        }
        public void Save(string name, AcquisitionPreset settings)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Trim().Length > 64) throw new ArgumentException("方案名称应为 1～64 个字符。");
            name = name.Trim();
            settings.Validate();
            Change(doc => {
                doc.Presets.RemoveAll(n => Matches(n, name));
                doc.Presets.Add(new Named { Name = name, Settings = settings });
            });
        }
        public void SaveLast(AcquisitionPreset settings)
        {
            settings.Validate();
            Change(doc => {
                // Discovery can return only part of a chassis, or a resource whose model is still unknown.
                // Keep its last confirmed settings, while giving a newly confirmed replacement precedence.
                var previous = doc.Last == null ? new CardPreset[0] : doc.Last.Cards;
                if (previous == null) throw new InvalidDataException("上次采集参数文件格式无效。");
                var known = new List<CardPreset>();
                foreach (var card in settings.Cards)
                {
                    var old = previous.FirstOrDefault(c => string.Equals(c.DeviceId, card.DeviceId, StringComparison.OrdinalIgnoreCase));
                    known.Add(old != null && CardRanges.ForModel(card.Model).Length == 0 ? old : card);
                }
                foreach (var old in previous)
                {
                    if (known.Count == 5) break;
                    if (!known.Any(c => string.Equals(c.DeviceId, old.DeviceId, StringComparison.OrdinalIgnoreCase))) known.Add(old);
                }
                settings.Cards = known.ToArray();
                doc.Last = settings;
            });
        }
        public void Delete(string name) { Change(doc => doc.Presets.RemoveAll(n => Matches(n, name))); }
    }
}
