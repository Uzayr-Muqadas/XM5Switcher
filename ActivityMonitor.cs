using System.Runtime.InteropServices;

namespace XM5Switcher;

/// <summary>
/// Tracks deliberate PC input (key presses, mouse clicks, scroll) via Raw Input, ignoring plain
/// mouse movement so a nudged mouse doesn't count as "using the PC".
/// Raw Input is passive (no hooks), so it plays nicely with anti-cheat.
/// </summary>
internal sealed class ActivityMonitor : NativeWindow, IDisposable
{
    const int WM_INPUT = 0x00FF;
    const uint RIDEV_INPUTSINK = 0x100, RIDEV_REMOVE = 0x1;
    const uint RID_INPUT = 0x10000003;
    const uint RIM_TYPEMOUSE = 0, RIM_TYPEKEYBOARD = 1;
    const ushort RI_KEY_BREAK = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    struct RAWINPUTDEVICE { public ushort usUsagePage; public ushort usUsage; public uint dwFlags; public IntPtr hwndTarget; }

    [StructLayout(LayoutKind.Sequential)]
    struct RAWINPUTHEADER { public uint dwType; public uint dwSize; public IntPtr hDevice; public IntPtr wParam; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);

    [DllImport("user32.dll")]
    static extern uint GetRawInputData(IntPtr hRawInput, uint command, IntPtr data, ref uint size, uint headerSize);

    readonly bool _countClicks;
    long _lastInput = long.MinValue / 2;   // Environment.TickCount64 of last deliberate input
    IntPtr _buf = IntPtr.Zero;
    uint _bufSize;

    public bool Registered { get; }

    public ActivityMonitor(bool countMouseClicks)
    {
        _countClicks = countMouseClicks;
        CreateHandle(new CreateParams());

        var devs = new List<RAWINPUTDEVICE>
        {
            new() { usUsagePage = 1, usUsage = 6, dwFlags = RIDEV_INPUTSINK, hwndTarget = Handle }, // keyboard
        };
        if (countMouseClicks)
            devs.Add(new() { usUsagePage = 1, usUsage = 2, dwFlags = RIDEV_INPUTSINK, hwndTarget = Handle }); // mouse

        Registered = RegisterRawInputDevices(devs.ToArray(), (uint)devs.Count, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        if (!Registered) Log.Write($"RegisterRawInputDevices failed, err={Marshal.GetLastWin32Error()}");
    }

    /// <summary>Milliseconds since the last key press / click / scroll.</summary>
    public long MsSinceInput => Environment.TickCount64 - _lastInput;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_INPUT) OnRawInput(m.LParam);
        base.WndProc(ref m);
    }

    void OnRawInput(IntPtr hRaw)
    {
        uint headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
        uint size = 0;
        GetRawInputData(hRaw, RID_INPUT, IntPtr.Zero, ref size, headerSize);
        if (size == 0) return;

        if (size > _bufSize)
        {
            if (_buf != IntPtr.Zero) Marshal.FreeHGlobal(_buf);
            _buf = Marshal.AllocHGlobal((int)size);
            _bufSize = size;
        }
        if (GetRawInputData(hRaw, RID_INPUT, _buf, ref size, headerSize) == uint.MaxValue) return;

        var header = Marshal.PtrToStructure<RAWINPUTHEADER>(_buf);
        IntPtr body = _buf + (int)headerSize;

        if (header.dwType == RIM_TYPEKEYBOARD)
        {
            // RAWKEYBOARD: MakeCode(2) Flags(2) ...  -> count key-down only
            ushort flags = (ushort)Marshal.ReadInt16(body, 2);
            if ((flags & RI_KEY_BREAK) == 0) _lastInput = Environment.TickCount64;
        }
        else if (header.dwType == RIM_TYPEMOUSE && _countClicks)
        {
            // RAWMOUSE: usFlags(2) pad(2) usButtonFlags(2) ...  -> any button or wheel event, not movement
            ushort buttonFlags = (ushort)Marshal.ReadInt16(body, 4);
            if (buttonFlags != 0) _lastInput = Environment.TickCount64;
        }
    }

    public void Dispose()
    {
        try
        {
            var devs = new[]
            {
                new RAWINPUTDEVICE { usUsagePage = 1, usUsage = 6, dwFlags = RIDEV_REMOVE },
                new RAWINPUTDEVICE { usUsagePage = 1, usUsage = 2, dwFlags = RIDEV_REMOVE },
            };
            RegisterRawInputDevices(devs, (uint)devs.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        }
        catch { }
        if (_buf != IntPtr.Zero) Marshal.FreeHGlobal(_buf);
        DestroyHandle();
    }
}
