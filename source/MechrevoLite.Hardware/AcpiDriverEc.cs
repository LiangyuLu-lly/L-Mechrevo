using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MechrevoLite.Hardware;

/// <summary>
/// UWACPIDriver 的 EC IOCTL 通道。NUC/UMI 原厂地址通过 \\.\ACPIDriver 读写，
/// 比 LPC mailbox 更接近原厂控制台的行为。
/// </summary>
internal static class AcpiDriverEc
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint FileShareReadWrite = 3;
    private const uint IoctlEcRead = 0x9C40A488;
    private const uint IoctlEcWrite = 0x9C40A48C;
    private const string DevicePath = "\\\\.\\ACPIDriver";
    private static readonly object Gate = new();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] inBuffer, uint inSize, byte[] outBuffer, uint outSize, out uint bytesReturned, IntPtr overlapped);

    /// <summary>设备是否能打开（用一次空 IOCTL 探测，避免把 0 当成读成功）。</summary>
    internal static bool IsAvailable()
    {
        lock (Gate)
        {
            using SafeFileHandle handle = CreateFileW(DevicePath, GenericRead | GenericWrite, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                return false;
            }
            byte[] input = BitConverter.GetBytes((uint)0x043E);
            byte[] output = new byte[4];
            return DeviceIoControl(handle, IoctlEcRead, input, 4, output, 4, out _, IntPtr.Zero);
        }
    }

    internal static bool TryReadByte(int address, out byte value)
    {
        value = 0;
        if (address < 0 || address > ushort.MaxValue)
        {
            return false;
        }
        lock (Gate)
        {
            using SafeFileHandle handle = CreateFileW(DevicePath, GenericRead | GenericWrite, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                return false;
            }
            byte[] input = BitConverter.GetBytes((uint)address);
            byte[] output = new byte[4];
            if (!DeviceIoControl(handle, IoctlEcRead, input, 4, output, 4, out _, IntPtr.Zero))
            {
                return false;
            }
            value = (byte)BitConverter.ToUInt32(output, 0);
            return true;
        }
    }

    /// <summary>一次打开 ACPIDriver，批量读 CPU/GPU 两组 16 位风扇转速。</summary>
    internal static bool TryReadFanWords(int cpuHigh, int cpuLow, int gpuHigh, int gpuLow, out int cpuRpm, out int gpuRpm)
    {
        cpuRpm = -1;
        gpuRpm = -1;
        lock (Gate)
        {
            using SafeFileHandle handle = CreateFileW(DevicePath, GenericRead | GenericWrite, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                return false;
            }
            byte cpuHi = 0, cpuLo = 0, gpuHi = 0, gpuLo = 0;
            bool cpuOk = TryReadByteCore(handle, cpuHigh, out cpuHi) && TryReadByteCore(handle, cpuLow, out cpuLo);
            bool gpuOk = TryReadByteCore(handle, gpuHigh, out gpuHi) && TryReadByteCore(handle, gpuLow, out gpuLo);
            if (cpuOk)
            {
                int rpm = (cpuHi << 8) | cpuLo;
                if (rpm > 0 && rpm < 8000) cpuRpm = rpm;
            }
            if (gpuOk)
            {
                int rpm = (gpuHi << 8) | gpuLo;
                if (rpm > 0 && rpm < 8000) gpuRpm = rpm;
            }
            return cpuRpm > 0 || gpuRpm > 0;
        }
    }

    private static bool TryReadByteCore(SafeFileHandle handle, int address, out byte value)
    {
        value = 0;
        if (address < 0 || address > ushort.MaxValue)
        {
            return false;
        }
        byte[] input = BitConverter.GetBytes((uint)address);
        byte[] output = new byte[4];
        if (!DeviceIoControl(handle, IoctlEcRead, input, 4, output, 4, out _, IntPtr.Zero))
        {
            return false;
        }
        value = (byte)BitConverter.ToUInt32(output, 0);
        return true;
    }

    /// <summary>同一个句柄内一次读出多个地址（批量读，减少两次读之间被固件改写）。</summary>
    internal static bool TryReadMany(int[] addresses, out byte[] values)
    {
        values = new byte[addresses.Length];
        lock (Gate)
        {
            using SafeFileHandle handle = CreateFileW(DevicePath, GenericRead | GenericWrite, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                return false;
            }
            for (int i = 0; i < addresses.Length; i++)
            {
                if (!TryReadByteCore(handle, addresses[i], out values[i]))
                {
                    return false;
                }
            }
            return true;
        }
    }

    internal static bool TryWriteByte(int address, int value)
    {
        // 第一次写 EC 之前存一份 0x700..0x7FF 基线，12 秒后自动对比。
        if (address < 0 || address > ushort.MaxValue || value < 0 || value > 255)
        {
            return false;
        }
        lock (Gate)
        {
            using SafeFileHandle handle = CreateFileW(DevicePath, GenericRead | GenericWrite, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                return false;
            }
            byte[] input = new byte[8];
            BitConverter.GetBytes((uint)address).CopyTo(input, 0);
            BitConverter.GetBytes((uint)value).CopyTo(input, 4);
            byte[] output = new byte[4];
            bool ok = DeviceIoControl(handle, IoctlEcWrite, input, 8, output, 4, out _, IntPtr.Zero);
            // 写寄存器追踪：同一「地址+值」只记一行，翻日志就能看出我们到底动了哪个字节。
            string mark = "ecw-" + address + "-" + value;
            if (Logger.TryMarkChanged(mark, mark))
            {
                Logger.WriteError("[ec-write] 0x" + address.ToString("X3") + " ← 0x" + value.ToString("X2") + (ok ? "" : "（写入失败）"));
            }
            return ok;
        }
    }
}