using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ArtCapture
{
    static class CsvImport
    {
        const int MaxSamples = 20000000;
        const int BlockRows = 4096;

        sealed class Batch
        {
            readonly int[] claimed = new int[6];
            int cells;

            public void ClaimCard(int card)
            {
                if (card > 5 || Interlocked.Exchange(ref claimed[card], 1) != 0)
                    throw new InvalidDataException("只支持卡号 1～5，每次每张卡请选择一个文件。");
            }

            public void CountCells(int count)
            {
                if (Interlocked.Add(ref cells, count) > MaxSamples)
                    throw new InvalidDataException("所选文件合计超过 20,000,000 个数据点。");
            }
        }

        static int Positive(string text)
        {
            int value;
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) || value < 1)
                throw new InvalidDataException("轮次或卡号无效。");
            return value;
        }

        static int Between(string text, string prefix, string suffix)
        {
            if (!text.StartsWith(prefix, StringComparison.Ordinal) || !text.EndsWith(suffix, StringComparison.Ordinal) ||
                text.Length <= prefix.Length + suffix.Length) throw new InvalidDataException("无法识别卡号或轮次。");
            return Positive(text.Substring(prefix.Length, text.Length - prefix.Length - suffix.Length));
        }

        public static List<StoredRecord> Read(string[] paths)
        {
            if (paths == null || paths.Length < 1 || paths.Length > 5)
                throw new InvalidDataException("请一次选择 1～5 张不同板卡的 CSV。");
            var loaded = new StoredRecord[paths.Length];
            var errors = new Exception[paths.Length];
            var batch = new Batch();
            Parallel.For(0, paths.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, (i, loop) =>
            {
                try { loaded[i] = ReadCard(paths[i], batch); }
                catch (Exception ex) { errors[i] = ex; loop.Stop(); }
            });
            var error = Array.Find(errors, e => e != null);
            if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
            return loaded.OrderBy(r => r.CardIndex).ToList();
        }

        static StoredRecord ReadCard(string path, Batch batch)
        {
            try
            {
                using (var hash = CsvTimingMetadata.CreateHash())
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, CsvExport.BufferSize, FileOptions.SequentialScan))
                using (var checksum = hash == null ? null : new CryptoStream(stream, hash, CryptoStreamMode.Read))
                using (var reader = new StreamReader(checksum ?? (Stream)stream, Encoding.UTF8, true, CsvExport.BufferSize))
                {
                    var meta = (reader.ReadLine() ?? "").Split(',');
                    if (meta.Length != 2 && meta.Length != 4 && meta.Length != 6)
                        throw new InvalidDataException("首行轮次格式无效。");
                    string cardSuffix = meta[0].EndsWith("槽", StringComparison.Ordinal) ? "槽" : "张卡";
                    int card = Between(meta[0], "第", cardSuffix), round = Between(meta[1], "第", "轮");
                    batch.ClaimCard(card);
                    if (meta.Length > 2 && (meta[meta.Length - 2] != "总采集轮次" || Positive(meta[meta.Length - 1]) < round))
                        throw new InvalidDataException("总采集轮次无效。");
                    if (meta.Length == 6 && (meta[2] != "采集序号" || Positive(meta[3]) < round || Positive(meta[3]) > Positive(meta[5])))
                        throw new InvalidDataException("旧版文件的轮次无效。");
                    var header = (reader.ReadLine() ?? "").Split(',');
                    if (header.Length < 2 || header.Length > 9 || header[0] != "采样点序号")
                        throw new InvalidDataException("缺少 mV 通道列。");
                    var record = new StoredRecord { CardIndex = card, RoundNumber = round, Unit = "mV",
                        DeviceId = "csv-" + card, SlotLabel = "离线 CSV", Model = "CSV", ModeName = "离线 CSV",
                        Trigger = "未记录", Range = "未记录" };
                    int channels = header.Length - 1;
                    for (int c = 0; c < channels; c++)
                    {
                        var col = header[c + 1];
                        if (col.Length != 7 || !col.StartsWith("CH", StringComparison.Ordinal) ||
                            !col.EndsWith("(mV)", StringComparison.Ordinal) || col[2] < '0' || col[2] > '7' || record.Channels.Contains(col[2] - '0'))
                            throw new InvalidDataException("无效或重复的通道列 " + col);
                        record.Channels.Add(col[2] - '0');
                    }
                    int blockSize = (int)Math.Max(1L, Math.Min(BlockRows, stream.Length / (2 * header.Length)));
                    var blocks = new List<double[][]>();
                    double[][] block = null;
                    int used = 0;
                    string line;
                    var cells = new string[header.Length];
                    while ((line = reader.ReadLine()) != null)
                    {
                        int index;
                        if (!SplitCells(line, cells) || !int.TryParse(cells[0], NumberStyles.None, CultureInfo.InvariantCulture, out index) ||
                            index != record.TotalPoints) throw new InvalidDataException("采样点 " + record.TotalPoints + " 的序号或列数错误。");
                        if (record.TotalPoints >= 1000000) throw new InvalidDataException("每通道超过 1,000,000 个采样点。");
                        if (used == 0)
                        {
                            block = new double[channels][];
                            for (int c = 0; c < channels; c++) block[c] = new double[blockSize];
                            blocks.Add(block);
                        }
                        for (int c = 0; c < channels; c++)
                        {
                            double sample;
                            if (!double.TryParse(cells[c + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out sample) ||
                                double.IsNaN(sample) || double.IsInfinity(sample)) throw new InvalidDataException("采样点 " + index + " 的电压无效。");
                            block[c][used] = sample;
                        }
                        record.TotalPoints++;
                        if (++used == blockSize) { batch.CountCells(used * channels); used = 0; }
                    }
                    if (record.TotalPoints == 0) throw new InvalidDataException("文件没有采样数据。");
                    batch.CountCells(used * channels);
                    record.SampleCount = record.TotalPoints;
                    record.Samples = new double[channels][];
                    // Free each channel's blocks as its final contiguous array is filled.
                    for (int c = 0; c < channels; c++)
                    {
                        var samples = new double[record.TotalPoints];
                        int offset = 0;
                        foreach (var part in blocks)
                        {
                            int count = Math.Min(blockSize, samples.Length - offset);
                            Array.Copy(part[c], 0, samples, offset, count);
                            part[c] = null;
                            offset += count;
                        }
                        record.Samples[c] = samples;
                    }
                    if (hash != null) CsvTimingMetadata.TryRestore(path, record, hash.Hash);
                    return record;
                }
            }
            catch (InvalidDataException ex) { throw new InvalidDataException(Path.GetFileName(path) + "：" + ex.Message, ex); }
        }

        static bool SplitCells(string line, string[] cells)
        {
            int pos = 0;
            int last = cells.Length - 1;
            for (int i = 0; i < last; i++)
            {
                int comma = line.IndexOf(',', pos);
                if (comma < 0) return false;
                cells[i] = line.Substring(pos, comma - pos);
                pos = comma + 1;
            }
            if (line.IndexOf(',', pos) >= 0) return false;
            cells[last] = line.Substring(pos);
            return true;
        }
    }
}
