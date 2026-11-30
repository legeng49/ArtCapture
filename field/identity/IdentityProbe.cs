using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ArtCapture
{
    // Field diagnostic only. Signatures follow ART_SCOPE.h, including the vendor's
    // spelling of GetExtenedType and its 4-byte packing for DEVICE_EEP_INFO.
    public sealed class IdentityProbe : IDisposable
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryEx(string fileName, IntPtr file, uint flags);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
        static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("kernel32.dll")]
        static extern bool FreeLibrary(IntPtr module);

        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        delegate int Init(string name, ref IntPtr handle);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int Close(IntPtr handle);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int GetTypeKey(IntPtr handle, ref uint key);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        delegate int GetEep(string name, ref EepInfo info);

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct EepInfo
        {
            public uint Dll, Sys, Firmware, Calibrated;
            public ulong CalDate;
            public uint Server;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 36)]
            public byte[] Reserved;
        }

        IntPtr module;
        readonly Init init;
        readonly Close close;
        readonly GetTypeKey readKey;
        readonly GetEep readEep;
        public readonly Dictionary<string, bool> Exports = new Dictionary<string, bool>();

        public IdentityProbe(string absolutePath)
        {
            module = LoadLibraryEx(absolutePath, IntPtr.Zero, 0x100 | 0x800);
            if (module == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                init = Bind<Init>("ArtScope_init");
                close = Bind<Close>("ArtScope_Close");
                readKey = Bind<GetTypeKey>("ArtScope_GetExtenedType");
                readEep = Bind<GetEep>("ArtScope_GetDeviceEEPInfo");
                // Presence only: this SDK export does not have a verified public signature.
                Exports["ArtScope_GetDevInformation"] = GetProcAddress(module, "ArtScope_GetDevInformation") != IntPtr.Zero;
            }
            catch { Dispose(); throw; }
        }

        T Bind<T>(string name) where T : class
        {
            IntPtr address = GetProcAddress(module, name);
            Exports[name] = address != IntPtr.Zero;
            return address == IntPtr.Zero ? null : (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
        }

        public static Dictionary<string, string> ReadDmcModels()
        {
            return DmcResources.ReadModels();
        }

        public sealed class Sample
        {
            public string Resource, SeriesKeyHex, EepCodeHex;
            public int? InitCode, SeriesCode, CloseCode, EepCode;
            public bool HandleReturned;
            public uint? SeriesKey, SeriesOutputRaw, DllRaw, SysDriverRaw, FirmwareRaw, CalibrationFlagRaw, ServerRaw;
            public string CalibrationDateRaw;
            public List<string> Notes = new List<string>();
        }

        public Sample Query(string resource)
        {
            if (module == IntPtr.Zero) throw new ObjectDisposedException("IdentityProbe");
            var sample = new Sample { Resource = resource };
            if (init == null || close == null)
            {
                sample.Notes.Add("缺少打开或关闭入口，跳过此资源。");
                return sample;
            }
            IntPtr handle = IntPtr.Zero;
            sample.InitCode = init(resource, ref handle);
            sample.HandleReturned = handle != IntPtr.Zero;
            if (sample.InitCode < 0 || !sample.HandleReturned)
            {
                sample.Notes.Add("资源打开失败或句柄为空。");
                return sample;
            }
            try
            {
                if (readKey == null) sample.Notes.Add("缺少 ArtScope_GetExtenedType。");
                else
                {
                    uint key = uint.MaxValue;
                    sample.SeriesCode = readKey(handle, ref key);
                    sample.SeriesOutputRaw = key;
                    // Zero is a possible key. Do not confuse an untouched output with zero.
                    if (sample.SeriesCode >= 0 && key != uint.MaxValue)
                    {
                        sample.SeriesKey = key;
                        sample.SeriesKeyHex = "0x" + key.ToString("X8");
                    }
                    else sample.Notes.Add("系列查询失败或未给出可用值。");
                }
            }
            finally { sample.CloseCode = close(handle); }
            if (sample.CloseCode < 0)
            {
                sample.Notes.Add("资源关闭失败。");
                return sample;
            }
            if (readEep == null) sample.Notes.Add("缺少 ArtScope_GetDeviceEEPInfo。");
            else
            {
                // Header declares bool32, software manual describes a status code.
                // Retain the exact return bits and raw fields independently of either convention.
                var info = new EepInfo { Reserved = new byte[36] };
                int code = readEep(resource, ref info);
                sample.EepCode = code;
                sample.EepCodeHex = "0x" + unchecked((uint)code).ToString("X8");
                sample.DllRaw = info.Dll;
                sample.SysDriverRaw = info.Sys;
                sample.FirmwareRaw = info.Firmware;
                sample.CalibrationFlagRaw = info.Calibrated;
                sample.CalibrationDateRaw = info.CalDate.ToString(System.Globalization.CultureInfo.InvariantCulture);
                sample.ServerRaw = info.Server;
                if (info.Sys == 0 || info.Sys == uint.MaxValue || code < 0)
                    sample.Notes.Add("EEP 系统驱动版本需对照现场读数。");
            }
            return sample;
        }

        public void Dispose()
        {
            if (module != IntPtr.Zero) { FreeLibrary(module); module = IntPtr.Zero; }
        }
    }
}
