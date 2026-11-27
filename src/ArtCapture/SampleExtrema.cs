using System;
using System.Runtime.CompilerServices;

namespace ArtCapture
{
    // Published channel buffers are shared by frames, overlays and background PNG exports.
    // The weak key gives their index the same lifetime as the sample array.
    sealed class SampleExtrema
    {
        const int BlockSize = 256;
        static readonly ConditionalWeakTable<double[], SampleExtrema> cache = new ConditionalWeakTable<double[], SampleExtrema>();
        readonly double[] data;
        readonly Lazy<int[]> blocks;

        SampleExtrema(double[] samples)
        {
            data = samples;
            blocks = new Lazy<int[]>(BuildBlocks);
        }

        public static SampleExtrema For(double[] samples)
        {
            return cache.GetValue(samples, s => new SampleExtrema(s));
        }

        internal static void Invalidate(double[] samples)
        {
            if (samples != null) cache.Remove(samples);
        }

        int[] BuildBlocks()
        {
            int[] positions = new int[2 * (data.Length / BlockSize)];
            for (int block = 0; block < positions.Length / 2; block++)
            {
                int first = block * BlockSize, end = first + BlockSize;
                while (first < end && double.IsNaN(data[first])) first++;
                int low = -1, high = -1;
                if (first < end)
                {
                    low = high = first;
                    Scan(first + 1, end, ref low, ref high);
                }
                positions[2 * block] = low;
                positions[2 * block + 1] = high;
            }
            return positions;
        }

        void Scan(int first, int end, ref int low, ref int high)
        {
            double min = data[low], max = data[high];
            for (int i = first; i < end; i++)
            {
                double sample = data[i];
                if (sample < min) { min = sample; low = i; }
                if (sample > max) { max = sample; high = i; }
            }
        }

        // Inclusive endpoints; strict comparisons preserve the first occurrence on ties.
        public void Find(int first, int last, out int low, out int high)
        {
            low = high = first;
            if (double.IsNaN(data[first])) return;
            int startBlock = (first + BlockSize - 1) / BlockSize, endBlock = (last + 1) / BlockSize;
            if (endBlock <= startBlock)
            {
                Scan(first + 1, last + 1, ref low, ref high);
                return;
            }

            Scan(first + 1, startBlock * BlockSize, ref low, ref high);
            int[] positions = blocks.Value;
            double min = data[low], max = data[high];
            for (int block = startBlock; block < endBlock; block++)
            {
                int l = positions[2 * block], h = positions[2 * block + 1];
                if (l < 0) continue;
                if (data[l] < min) { min = data[l]; low = l; }
                if (data[h] > max) { max = data[h]; high = h; }
            }
            Scan(endBlock * BlockSize, last + 1, ref low, ref high);
        }
    }
}
