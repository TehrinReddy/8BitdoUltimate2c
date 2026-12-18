using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Ultimate2CStudio.Models;

namespace Ultimate2CStudio.Services;

public sealed class HidDeviceService : IDisposable
{
    public const ushort VendorId8BitDo = 0x2DC8;
    public const ushort PidUltimate2CUsb = 0x310A;
    public const ushort PidUltimate2CDongle = 0x301C;

    private const uint DIGCF_PRESENT = 0x02;
    private const uint DIGCF_DEVICEINTERFACE = 0x10;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x01;
    private const uint FILE_SHARE_WRITE = 0x02;
    private const uint OPEN_EXISTING = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        public uint Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetAttributes(IntPtr hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(IntPtr hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("hid.dll", CharSet = CharSet.Unicode)]
    private static extern bool HidD_GetProductString(IntPtr hidDeviceObject, StringBuilder buffer, uint bufferLength);

    [DllImport("hid.dll", CharSet = CharSet.Unicode)]
    private static extern bool HidD_GetManufacturerString(IntPtr hidDeviceObject, StringBuilder buffer, uint bufferLength);

    [DllImport("hid.dll", CharSet = CharSet.Unicode)]
    private static extern bool HidD_GetSerialNumberString(IntPtr hidDeviceObject, StringBuilder buffer, uint bufferLength);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(SafeFileHandle hFile, byte[] lpBuffer, uint nNumberOfBytesToRead, out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(SafeFileHandle hFile, byte[] lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

    public event Action<PacketLogEntry>? PacketLogged;

    private Thread? _listenThread;
    private volatile bool _listening;
    private SafeFileHandle? _listenHandle;
    public string? ListeningDeviceLabel { get; private set; }
    public bool IsListening => _listening;

    public List<HidDeviceInfo> Enumerate8BitDoDevices()
    {
        var list = new List<HidDeviceInfo>();
        HidD_GetHidGuid(out var hidGuid);
        IntPtr hDevInfo = SetupDiGetClassDevs(ref hidGuid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1))
            return list;

        try
        {
            uint idx = 0;
            var did = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };

            while (SetupDiEnumDeviceInterfaces(hDevInfo, IntPtr.Zero, ref hidGuid, idx++, ref did))
            {
                SetupDiGetDeviceInterfaceDetail(hDevInfo, ref did, IntPtr.Zero, 0, out uint reqSize, IntPtr.Zero);
                if (reqSize == 0) continue;

                IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                try
                {
                    Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(hDevInfo, ref did, detailBuf, reqSize, out _, IntPtr.Zero))
                        continue;

                    string path = Marshal.PtrToStringUni(detailBuf + 4) ?? "";
                    if (!path.Contains("vid_2dc8", StringComparison.OrdinalIgnoreCase))
                        continue;

                    using var handle = CreateFile(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                    if (handle.IsInvalid) continue;

                    var attrs = new HIDD_ATTRIBUTES { Size = (uint)Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                    if (!HidD_GetAttributes(handle.DangerousGetHandle(), ref attrs)) continue;

                    HIDP_CAPS caps = default;
                    if (HidD_GetPreparsedData(handle.DangerousGetHandle(), out IntPtr ppd))
                    {
                        HidP_GetCaps(ppd, out caps);
                        HidD_FreePreparsedData(ppd);
                    }

                    var prod = new StringBuilder(128);
                    var mfg = new StringBuilder(128);
                    var sn = new StringBuilder(128);
                    HidD_GetProductString(handle.DangerousGetHandle(), prod, 256);
                    HidD_GetManufacturerString(handle.DangerousGetHandle(), mfg, 256);
                    HidD_GetSerialNumberString(handle.DangerousGetHandle(), sn, 256);

                    list.Add(new HidDeviceInfo
                    {
                        VendorId = attrs.VendorID,
                        ProductId = attrs.ProductID,
                        VersionNumber = attrs.VersionNumber,
                        ProductName = prod.ToString(),
                        Manufacturer = mfg.ToString(),
                        SerialNumber = sn.ToString(),
                        UsagePage = caps.UsagePage,
                        Usage = caps.Usage,
                        InputReportLength = caps.InputReportByteLength,
                        OutputReportLength = caps.OutputReportByteLength,
                        FeatureReportLength = caps.FeatureReportByteLength,
                        DevicePath = path
                    });
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(hDevInfo);
        }

        return list;
    }

    public bool StartListening(HidDeviceInfo device)
    {
        StopListening();
        var handle = CreateFile(device.DevicePath, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            // Fallback read-only
            handle = CreateFile(device.DevicePath, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (handle.IsInvalid) return false;
        }

        _listenHandle = handle;
        ListeningDeviceLabel = $"{device.VidPid} ({device.Role})";
        _listening = true;
        int len = Math.Max((int)device.InputReportLength, 64);

        _listenThread = new Thread(() =>
        {
            byte[] buf = new byte[len];
            while (_listening && _listenHandle != null && !_listenHandle.IsInvalid && !_listenHandle.IsClosed)
            {
                try
                {
                    if (ReadFile(_listenHandle, buf, (uint)buf.Length, out uint read, IntPtr.Zero) && read > 0)
                    {
                        var data = new byte[read];
                        Array.Copy(buf, data, read);
                        PacketLogged?.Invoke(FormatPacket("RX", ListeningDeviceLabel ?? device.VidPid, data));
                    }
                    else
                    {
                        Thread.Sleep(10);
                    }
                }
                catch
                {
                    break;
                }
            }
        })
        { IsBackground = true, Name = "HidListenThread" };
        _listenThread.Start();
        return true;
    }

    public void StopListening()
    {
        _listening = false;
        try { _listenHandle?.Dispose(); } catch { }
        _listenHandle = null;
        ListeningDeviceLabel = null;
    }

    public (bool ok, string message) SendRawReport(HidDeviceInfo device, byte[] payload)
    {
        int outLen = device.OutputReportLength > 0 ? device.OutputReportLength : 64;
        var report = new byte[outLen];
        Array.Copy(payload, report, Math.Min(payload.Length, outLen));

        try
        {
            using var handle = CreateFile(device.DevicePath, GENERIC_WRITE | GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                return (false, $"Failed to open device for write (Win32 error {err}).");
            }

            bool ok = WriteFile(handle, report, (uint)report.Length, out uint written, IntPtr.Zero);
            if (!ok)
            {
                int err = Marshal.GetLastWin32Error();
                return (false, $"WriteFile failed (Win32 error {err}).");
            }

            PacketLogged?.Invoke(FormatPacket("TX", $"{device.VidPid} ({device.Role})", report));
            return (true, $"Sent {written} bytes to {device.VidPid}.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static byte[] ParseHexString(string hex)
    {
        var clean = hex.Replace("0x", "", StringComparison.OrdinalIgnoreCase)
                       .Replace(" ", "").Replace("-", "").Replace(",", "").Replace(":", "").Trim();
        if (clean.Length == 0) return Array.Empty<byte>();
        if (clean.Length % 2 == 1) clean = "0" + clean;
        var bytes = new byte[clean.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = Convert.ToByte(clean.Substring(i * 2, 2), 16);
        return bytes;
    }

    private static PacketLogEntry FormatPacket(string dir, string device, byte[] data)
    {
        var hex = new StringBuilder(data.Length * 3);
        var asc = new StringBuilder(data.Length);
        foreach (byte b in data)
        {
            hex.Append(b.ToString("X2")).Append(' ');
            asc.Append(b >= 32 && b <= 126 ? (char)b : '.');
        }
        return new PacketLogEntry
        {
            Timestamp = DateTime.Now,
            Direction = dir,
            Device = device,
            Length = data.Length,
            HexData = hex.ToString().TrimEnd(),
            AsciiData = asc.ToString()
        };
    }

    public void Dispose()
    {
        StopListening();
    }
}
