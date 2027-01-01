using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Message = System.Windows.Forms.Message;

namespace BCUKCompanion.ExpiredMinotaur.FootPedal;

/// <summary>
/// Watches every keyboard-like device with Raw Input, even while another app has focus. It says which
/// device each key came from, but can't hide keys from other apps. Create it on the UI thread.
/// </summary>
[ExcludeFromCodeCoverage(Justification = "Forwards to the Windows Raw Input API and needs real devices; decisions live in DevicePath.")]
internal sealed class RawKeyboardInput : NativeWindow, IPedalInput
{
    private const int WmInput = 0x00FF, WmInputDeviceChange = 0x00FE;
    private const uint RidInput = 0x10000003, RidiDeviceName = 0x20000007;
    private const uint InputSink = 0x100, DevNotify = 0x2000;
    private const int KeyIsUp = 1;

    private readonly Dictionary<nint, string> deviceIds = [];

    /// <summary>Registers for keyboard input.</summary>
    /// <exception cref="Win32Exception">Windows refused the registration.</exception>
    public RawKeyboardInput()
    {
        CreateHandle(new CreateParams());
        var keyboards = new RawInputDevice { UsagePage = 1, Usage = 6, Flags = InputSink | DevNotify, Target = Handle };
        if (!RegisterRawInputDevices([keyboards], 1, (uint)Marshal.SizeOf<RawInputDevice>()))
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            DestroyHandle();
            throw error;
        }
    }

    /// <inheritdoc/>
    public event Action<KeyChange>? KeyChanged;

    /// <inheritdoc/>
    public event Action? DevicesChanged;

    /// <inheritdoc/>
    public void Dispose() => DestroyHandle();

    /// <inheritdoc/>
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmInput)
        {
            OnRawInput(m.LParam);
        }
        else if (m.Msg == WmInputDeviceChange)
        {
            deviceIds.Clear(); // Windows reuses handles.
            DevicesChanged?.Invoke();
        }

        base.WndProc(ref m);
    }

    /// <summary>Reads a device's path and turns it into its id.</summary>
    /// <param name="device">The device's handle.</param>
    /// <returns>The id, or empty when the path can't be read.</returns>
    private static string ReadDeviceId(nint device)
    {
        uint length = 0;
        _ = GetRawInputDeviceInfo(device, RidiDeviceName, null, ref length);
        if (length == 0)
        {
            return string.Empty;
        }

        var buffer = new char[length];
        var read = GetRawInputDeviceInfo(device, RidiDeviceName, buffer, ref length);
        return read is 0 or uint.MaxValue ? string.Empty : DevicePath.ToId(new string(buffer).TrimEnd('\0'));
    }

    /// <summary>Reports the key in one raw input message.</summary>
    /// <param name="handle">The message's report.</param>
    private void OnRawInput(nint handle)
    {
        var size = (uint)Marshal.SizeOf<RawKeyReport>();
        var read = GetRawInputData(handle, RidInput, out var input, ref size, (uint)Marshal.SizeOf<RawInputHeader>());
        if (read is 0 or uint.MaxValue || input.Header.Type != 1 || !DevicePath.IsRealKey(input.Key, input.Header.Device))
        {
            return;
        }

        if (!deviceIds.TryGetValue(input.Header.Device, out var id))
        {
            deviceIds[input.Header.Device] = id = ReadDeviceId(input.Header.Device);
        }

        KeyChanged?.Invoke(new KeyChange(id, input.Key, (input.Flags & KeyIsUp) == 0));
    }

    /// <summary>A device class to register for (RAWINPUTDEVICE).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        /// <summary>usUsagePage: the HID usage page.</summary>
        public ushort UsagePage;
        /// <summary>usUsage: the HID usage.</summary>
        public ushort Usage;
        /// <summary>The registration or key flags.</summary>
        public uint Flags;
        /// <summary>hwndTarget: the window that receives the input.</summary>
        public IntPtr Target;
    }

    /// <summary>The start of every raw input report (RAWINPUTHEADER).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        /// <summary>dwType: the kind of input.</summary>
        public uint Type;
        /// <summary>dwSize: the report's size in bytes.</summary>
        public uint Size;
        /// <summary>hDevice: the device that sent it.</summary>
        public IntPtr Device;
        /// <summary>wParam of the input message.</summary>
        public IntPtr WParam;
    }

    /// <summary>The start of every raw input report (RAWINPUT, keyboard form).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct RawKeyReport
    {
        /// <summary>The report's header.</summary>
        public RawInputHeader Header;
        /// <summary>MakeCode: the key's scan code.</summary>
        public ushort ScanCode;
        /// <summary>The registration or key flags.</summary>
        public ushort Flags;
        /// <summary>Reserved by Windows.</summary>
        public ushort Reserved;
        /// <summary>VKey: the virtual-key code.</summary>
        public ushort Key;
        /// <summary>The matching keyboard window message.</summary>
        public uint Message;
        /// <summary>ExtraInformation set by the sender.</summary>
        public uint Extra;
        /// <summary>RAWINPUT is a union sized for mouse data, which is 8 bytes longer.</summary>
        public ulong Padding;
    }

    /// <summary>The Windows <c>RegisterRawInputDevices</c> function.</summary>
    /// <param name="devices">The device classes, or the buffer for the device list.</param>
    /// <param name="count">The number of entries.</param>
    /// <param name="size">The size of one entry or of the buffer.</param>
    /// <returns>As Windows documents it.</returns>
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint count, uint size);

    /// <summary>The Windows <c>GetRawInputData</c> function.</summary>
    /// <param name="input">The report's handle.</param>
    /// <param name="command">What to read.</param>
    /// <param name="data">Receives the data.</param>
    /// <param name="size">The size of one entry or of the buffer.</param>
    /// <param name="headerSize">The size of the report header.</param>
    /// <returns>As Windows documents it.</returns>
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(IntPtr input, uint command, out RawKeyReport data, ref uint size, uint headerSize);

    /// <summary>The Windows <c>GetRawInputDeviceInfo</c> function.</summary>
    /// <param name="device">The device's handle.</param>
    /// <param name="command">What to read.</param>
    /// <param name="data">Receives the data.</param>
    /// <param name="size">The size of one entry or of the buffer.</param>
    /// <returns>As Windows documents it.</returns>
    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, [Out] char[]? data, ref uint size);
}
