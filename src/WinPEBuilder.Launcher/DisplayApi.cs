using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using WinPEBuilder.Launcher.Model;

namespace WinPEBuilder.Launcher
{
    /// <summary>Lista e troca os modos de vídeo do monitor principal (EnumDisplaySettings / ChangeDisplaySettingsEx).</summary>
    internal sealed class WindowsDisplayApi : IDisplayApi
    {
        private const int EnumCurrentSettings = -1;
        private const int DmBitsPerPel = 0x00040000;
        private const int DmPelsWidth = 0x00080000;
        private const int DmPelsHeight = 0x00100000;
        private const int DmDisplayFrequency = 0x00400000;
        private const int CdsTest = 0x00000002;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private struct DevMode
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
            public short SpecVersion;
            public short DriverVersion;
            public short Size;
            public short DriverExtra;
            public int Fields;
            public int PositionX;
            public int PositionY;
            public int DisplayOrientation;
            public int DisplayFixedOutput;
            public short Color;
            public short Duplex;
            public short YResolution;
            public short TtOption;
            public short Collate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string FormName;
            public short LogPixels;
            public int BitsPerPel;
            public int PelsWidth;
            public int PelsHeight;
            public int DisplayFlags;
            public int DisplayFrequency;
            public int IcmMethod;
            public int IcmIntent;
            public int MediaType;
            public int DitherType;
            public int Reserved1;
            public int Reserved2;
            public int PanningWidth;
            public int PanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Ansi)]
        private static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DevMode devMode);

        [DllImport("user32.dll", CharSet = CharSet.Ansi)]
        private static extern int ChangeDisplaySettingsEx(string deviceName, ref DevMode devMode, IntPtr hwnd, int flags, IntPtr param);

        private static DevMode NewDevMode()
        {
            var mode = new DevMode();
            mode.Size = (short)Marshal.SizeOf(typeof(DevMode));
            return mode;
        }

        private static DisplayMode ToMode(DevMode d)
        {
            return new DisplayMode { Width = d.PelsWidth, Height = d.PelsHeight, BitsPerPixel = d.BitsPerPel, Frequency = d.DisplayFrequency };
        }

        public DisplayMode GetCurrent()
        {
            var d = NewDevMode();
            return EnumDisplaySettings(null, EnumCurrentSettings, ref d) ? ToMode(d) : null;
        }

        public IList<DisplayMode> GetModes()
        {
            var list = new List<DisplayMode>();
            var d = NewDevMode();
            for (var i = 0; EnumDisplaySettings(null, i, ref d); i++)
            {
                list.Add(ToMode(d));
                d = NewDevMode();
            }

            return list;
        }

        private static int Change(DisplayMode mode, int flags)
        {
            var d = NewDevMode();
            d.PelsWidth = mode.Width;
            d.PelsHeight = mode.Height;
            d.BitsPerPel = mode.BitsPerPixel;
            d.DisplayFrequency = mode.Frequency;
            d.Fields = DmPelsWidth | DmPelsHeight | DmBitsPerPel | (mode.Frequency > 0 ? DmDisplayFrequency : 0);
            return ChangeDisplaySettingsEx(null, ref d, IntPtr.Zero, flags, IntPtr.Zero);
        }

        public int Test(DisplayMode mode)
        {
            return Change(mode, CdsTest);
        }

        public int Apply(DisplayMode mode)
        {
            return Change(mode, 0);
        }
    }
}
