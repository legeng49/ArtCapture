using System;
using System.Globalization;
using System.IO;
using System.Text;

public sealed class FieldCsv
{
    public int Card, Round, Rows, Crossings;
    public int? CaptureAttempt, TotalAcquisitions;
    public int EdgeIndex = -1;
    public string Path;
    public double[] MinMv, MaxMv, MeanMv;

    public static FieldCsv Read(string path, int card, int round, int n, int[] channels,
        int measuredChannel, string edge, double threshold)
    {
        var result = new FieldCsv { Path = path, Card = card, Round = round };
        var headers = new string[channels.Length + 1];
        headers[0] = "采样点序号";
        for (int c = 0; c < channels.Length; c++) headers[c+1] = "CH" + channels[c] + "(mV)";
        result.MinMv = new double[channels.Length];
        result.MaxMv = new double[channels.Length];
        result.MeanMv = new double[channels.Length];
        double previous = 0;
        using (var reader = new StreamReader(path, new UTF8Encoding(false, true), true))
        {
            var metadata = (reader.ReadLine() ?? "").Split(',');
            string cardPrefix = "第" + card;
            if (metadata.Length < 2 || (metadata[0] != cardPrefix + "槽" && metadata[0] != cardPrefix + "张卡") ||
                metadata[1] != "第" + round + "轮")
                throw new InvalidDataException(path + " 首行与文件名不一致");
            if (metadata.Length != 2)
            {
                int total;
                if ((metadata.Length != 4 && metadata.Length != 6) || metadata[metadata.Length-2] != "总采集轮次" ||
                    !Int32.TryParse(metadata[metadata.Length-1], NumberStyles.None, CultureInfo.InvariantCulture, out total) || total < 1 || total < round)
                    throw new InvalidDataException(path + " 首行总采集轮次无效");
                if (metadata.Length == 6) // ArtCapture 0.2.9
                {
                    int attempt;
                    if (metadata[2] != "采集序号" || !Int32.TryParse(metadata[3], NumberStyles.None, CultureInfo.InvariantCulture, out attempt) ||
                        attempt < 1 || attempt < round || attempt > total)
                        throw new InvalidDataException(path + " 旧版首行采集序号无效");
                    result.CaptureAttempt = attempt;
                }
                result.TotalAcquisitions = total;
            }
            if (reader.ReadLine() != String.Join(",", headers))
                throw new InvalidDataException(path + " 启用通道、列序或 mV 表头与设置不一致");
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                var cells = line.Split(',');
                int i = result.Rows;
                int index;
                if (i >= n || cells.Length != headers.Length ||
                    !Int32.TryParse(cells[0], NumberStyles.None, CultureInfo.InvariantCulture, out index) || index != i)
                    throw new InvalidDataException(path + " 点 " + i + " 的序号、点数或列数异常");
                for (int c = 0; c < channels.Length; c++)
                {
                    double value;
                    if (!Double.TryParse(cells[c+1], NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
                        Double.IsNaN(value) || Double.IsInfinity(value))
                        throw new InvalidDataException(path + " 点 " + i + " 出现无效电压");
                    if (i == 0 || value < result.MinMv[c]) result.MinMv[c] = value;
                    if (i == 0 || value > result.MaxMv[c]) result.MaxMv[c] = value;
                    result.MeanMv[c] += (value - result.MeanMv[c]) / (i + 1);
                    if (channels[c] == measuredChannel && edge != "None")
                    {
                        bool crossing = edge == "Rise" ? previous < threshold && value >= threshold :
                            previous > threshold && value <= threshold;
                        if (i > 0 && crossing)
                        {
                            if (result.Crossings == 0) result.EdgeIndex = i;
                            result.Crossings++;
                        }
                        previous = value;
                    }
                }
                result.Rows++;
            }
        }
        if (result.Rows != n) throw new InvalidDataException(path + " 实际每通道点数为 " + result.Rows + "，期望 " + n);
        return result;
    }
}
