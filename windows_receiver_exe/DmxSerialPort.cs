using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace DmxPiReceiver;

internal sealed class DmxSerialPort : IDisposable
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint SetBreak = 8;
    private const uint ClearBreak = 9;
    private readonly SafeFileHandle _handle;
    private readonly byte[] _frame = new byte[513];

    public DmxSerialPort(string port)
    {
        _handle = CreateFile(
            @"\\.\" + port,
            GenericRead | GenericWrite,
            0,
            IntPtr.Zero,
            OpenExisting,
            0,
            IntPtr.Zero);
        if (_handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            _handle.Dispose();
            throw new Win32Exception(error, $"Could not open {port}. Check the COM port selection and close other programs using it.");
        }

        try
        {
            var dcb = new Dcb { Length = (uint)Marshal.SizeOf<Dcb>() };
            if (!GetCommState(_handle, ref dcb))
                throw LastError("Could not read serial port settings.");
            dcb.BaudRate = 250000;
            dcb.ByteSize = 8;
            dcb.Parity = 0;
            dcb.StopBits = 2;
            dcb.Flags = (dcb.Flags | 1u) & ~2u;
            if (!SetCommState(_handle, ref dcb))
                throw LastError("Could not set the adapter to DMX serial settings (250000 baud, 8N2).");
            if (!SetCommTimeouts(_handle, new CommTimeouts
                {
                    ReadIntervalTimeout = uint.MaxValue,
                    WriteTotalTimeoutConstant = 1000
                }))
                throw LastError("Could not set serial port timeouts.");
            if (!SetupComm(_handle, 1024, 1024))
                throw LastError("Could not configure serial port buffers.");
        }
        catch
        {
            _handle.Dispose();
            throw;
        }
    }

    public void WriteFrame(byte[] slots)
    {
        _frame[0] = 0;
        Array.Copy(slots, 0, _frame, 1, 512);

        if (!EscapeCommFunction(_handle, SetBreak))
            throw LastError("Could not start DMX BREAK on the adapter.");
        Thread.Sleep(TimeSpan.FromMilliseconds(0.1));
        if (!EscapeCommFunction(_handle, ClearBreak))
            throw LastError("Could not end DMX BREAK on the adapter.");
        Thread.Sleep(TimeSpan.FromMilliseconds(0.012));

        if (!WriteFile(_handle, _frame, (uint)_frame.Length, out var written, IntPtr.Zero))
            throw LastError("Could not write DMX data to the adapter.");
        if (written != _frame.Length)
            throw new IOException($"The adapter accepted only {written} of {_frame.Length} DMX bytes.");
    }

    public void Dispose()
    {
        _handle.Dispose();
    }

    private static Win32Exception LastError(string message)
    {
        return new Win32Exception(Marshal.GetLastWin32Error(), message);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Dcb
    {
        public uint Length;
        public uint BaudRate;
        public uint Flags;
        public ushort Reserved;
        public ushort XonLimit;
        public ushort XoffLimit;
        public byte ByteSize;
        public byte Parity;
        public byte StopBits;
        public byte XonChar;
        public byte XoffChar;
        public byte ErrorChar;
        public byte EofChar;
        public byte EvtChar;
        public ushort Reserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CommTimeouts
    {
        public uint ReadIntervalTimeout;
        public uint ReadTotalTimeoutMultiplier;
        public uint ReadTotalTimeoutConstant;
        public uint WriteTotalTimeoutMultiplier;
        public uint WriteTotalTimeoutConstant;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCommState(SafeFileHandle file, ref Dcb dcb);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCommState(SafeFileHandle file, ref Dcb dcb);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCommTimeouts(SafeFileHandle file, CommTimeouts timeouts);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupComm(SafeFileHandle file, uint inputQueue, uint outputQueue);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EscapeCommFunction(SafeFileHandle file, uint function);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(
        SafeFileHandle file,
        byte[] buffer,
        uint bytesToWrite,
        out uint bytesWritten,
        IntPtr overlapped);
}
