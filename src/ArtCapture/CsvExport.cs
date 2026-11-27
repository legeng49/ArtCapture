using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ArtCapture
{
    static class CsvExport
    {
        internal const int BufferSize = 65536;
        public static string FileName(StoredRecord record)
        {
            return "第" + record.CardIndex.ToString(CultureInfo.InvariantCulture) + "张卡_第" + record.RoundNumber.ToString(CultureInfo.InvariantCulture) + "轮.csv";
        }

        public static bool TryWrite(StoredRecord record, string directory, out string error)
        {
            return WriteToDirectory(record, directory, null, out error);
        }

        public static bool TryWrite(StoredRecord record, string directory, int totalAcquisitions, out string error)
        {
            return WriteToDirectory(record, directory, totalAcquisitions, out error);
        }

        static bool WriteToDirectory(StoredRecord record, string directory, int? totalAcquisitions, out string error)
        {
            if (record == null)
            {
                error = "记录不完整，未写出文件。";
                return false;
            }
            string target;
            try
            {
                target = Path.Combine(directory, FileName(record));
            }
            catch (Exception ex)
            {
                error = "导出失败，未留下 CSV：" + ex.Message;
                return false;
            }
            return WriteFile(record, target, totalAcquisitions, out error);
        }

        public static bool TryWriteFile(StoredRecord record, string target, out string error)
        {
            return WriteFile(record, target, null, out error);
        }

        public static bool TryWriteFile(StoredRecord record, string target, int totalAcquisitions, out string error)
        {
            return WriteFile(record, target, totalAcquisitions, out error);
        }

        static bool WriteFile(StoredRecord record, string target, int? totalAcquisitions, out string error)
        {
            error = null;
            if (record == null || record.Samples == null || record.Channels == null || record.Samples.Length != record.Channels.Count)
            {
                error = "记录不完整，未写出文件。";
                return false;
            }
            if (totalAcquisitions.HasValue && (record.RoundNumber < 1 || record.RoundNumber > totalAcquisitions.Value))
            {
                error = "记录的有效轮次与导出时总采集轮次不一致，未写出文件。";
                return false;
            }
            if (string.IsNullOrEmpty(target))
            {
                error = "没有确认保存路径，未写出文件。";
                return false;
            }
            if (record.Samples.Length == 0 || record.SampleCount != record.TotalPoints)
            {
                error = "采样点数与 N 不一致，未写出文件。";
                return false;
            }
            for (int c = 0; c < record.Samples.Length; c++)
            {
                if (record.Samples[c] == null || record.Samples[c].Length != record.TotalPoints)
                {
                    error = "通道点数与 N 不一致，未写出文件。";
                    return false;
                }
            }
            if (File.Exists(target))
            {
                error = "已保留原文件，未覆盖 " + Path.GetFileName(target) + "。";
                return false;
            }
            string temp = null;
            bool ownsTemp = false;
            try
            {
                temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target)), Path.GetRandomFileName() + ".partial");
                byte[] digest = null;
                using (var hash = CsvTimingMetadata.CreateHash())
                using (FileStream stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.SequentialScan))
                {
                    ownsTemp = true;
                    using (var checksum = hash == null ? null : new CryptoStream(stream, hash, CryptoStreamMode.Write))
                    {
                        using (StreamWriter writer = new StreamWriter(checksum ?? (Stream)stream, new UTF8Encoding(true), BufferSize, true))
                        {
                            WriteCsvRows(writer, record, totalAcquisitions);
                        }
                        if (checksum != null) { checksum.FlushFinalBlock(); digest = hash.Hash; }
                    }
                }
                if (File.Exists(target))
                {
                    File.Delete(temp);
                    error = "已保留原文件，未覆盖 " + Path.GetFileName(target) + "。";
                    return false;
                }
                File.Move(temp, target);
                CsvTimingMetadata.TrySave(target, record, digest);
                return true;
            }
            catch (Exception ex)
            {
                try
                {
                    if (ownsTemp && File.Exists(temp))
                    {
                        File.Delete(temp);
                    }
                }
                catch
                {
                }
                error = "导出失败，未留下 CSV：" + ex.Message;
                return false;
            }
        }

        static void WriteCsvRows(TextWriter writer, StoredRecord record, int? totalAcquisitions)
        {
            writer.Write("第");
            writer.Write(record.CardIndex.ToString(CultureInfo.InvariantCulture));
            writer.Write("张卡,第");
            writer.Write(record.RoundNumber.ToString(CultureInfo.InvariantCulture));
            writer.Write("轮");
            if (totalAcquisitions.HasValue)
            {
                writer.Write(",总采集轮次,");
                writer.Write(totalAcquisitions.Value.ToString(CultureInfo.InvariantCulture));
            }
            writer.Write("\r\n");
            writer.Write("采样点序号");
            for (int c = 0; c < record.Channels.Count; c++)
            {
                writer.Write(",CH");
                writer.Write(record.Channels[c].ToString(CultureInfo.InvariantCulture));
                writer.Write("(mV)");
            }
            writer.Write("\r\n");
            for (int i = 0; i < record.TotalPoints; i++)
            {
                writer.Write(i.ToString(CultureInfo.InvariantCulture));
                for (int c = 0; c < record.Samples.Length; c++)
                {
                    writer.Write(",");
                    writer.Write(FormatMillivolt(record.Samples[c][i]));
                }
                writer.Write("\r\n");
            }
        }

        internal static string FormatMillivolt(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }
    }
}
