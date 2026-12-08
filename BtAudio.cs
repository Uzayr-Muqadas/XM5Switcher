using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace XM5Switcher;

/// <summary>
/// Connects / disconnects a Bluetooth audio device's audio profiles (A2DP, HFP) by sending the
/// one-shot reconnect/disconnect KS property to its audio filter. This is the call behind the
/// "Connect" / "Disconnect" buttons in Windows Sound settings.
///
/// Primary path: Core Audio endpoint -> device topology -> KS filter -> IKsControl (what Windows uses).
/// Fallback path: SetupAPI enumerate KSCATEGORY_AUDIO -> CreateFile -> DeviceIoControl.
/// </summary>
internal static class BtAudio
{
    static readonly Guid KSCATEGORY_AUDIO = new("6994AD04-93EF-11D0-A3CC-00A0C9223196");
    static readonly Guid KSPROPSETID_BtAudio = new("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D");

    const uint KSPROPERTY_ONESHOT_RECONNECT = 0;
    const uint KSPROPERTY_ONESHOT_DISCONNECT = 1;
    const uint KSPROPERTY_TYPE_GET = 1;

    [StructLayout(LayoutKind.Sequential)]
    struct KSPROPERTY { public Guid Set; public uint Id; public uint Flags; }

    public static int Connect(string match) => Send(match, KSPROPERTY_ONESHOT_RECONNECT, "connect");
    public static int Disconnect(string match) => Send(match, KSPROPERTY_ONESHOT_DISCONNECT, "disconnect");

    static int Send(string match, uint id, string label)
    {
        int ok = 0;
        try { ok = SendViaTopology(match, id, label); }
        catch (Exception ex) { Log.Write($"[{label}] topology path threw: {ex.Message}"); }

        if (ok == 0)
        {
            Log.Write($"[{label}] topology path hit nothing, trying SetupAPI fallback");
            try { ok = SendViaSetupApi(match, id, label); }
            catch (Exception ex) { Log.Write($"[{label}] SetupAPI path threw: {ex.Message}"); }
        }

        Log.Write($"[{label}] done, {ok} filter(s) accepted the command");
        return ok;
    }

    // =====================================================================
    // Primary: Core Audio topology -> IKsControl
    // =====================================================================

    const uint CLSCTX_ALL = 0x17;
    const int eAll = 2;
    const uint DEVICE_STATEMASK_ALL = 0xF;
    static readonly PROPERTYKEY PKEY_Device_FriendlyName = new() { fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 14 };

    [StructLayout(LayoutKind.Sequential)]
    struct PROPERTYKEY { public Guid fmtid; public uint pid; }

    [StructLayout(LayoutKind.Sequential)]
    struct PROPVARIANT { public ushort vt; public ushort r1, r2, r3; public IntPtr p; public IntPtr p2; }

    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorCo { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    }

    [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDeviceTopology
    {
        [PreserveSig] int GetConnectorCount(out uint count);
        [PreserveSig] int GetConnector(uint index, out IConnector connector);
    }

    [ComImport, Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IConnector
    {
        [PreserveSig] int GetConnectorType(out int type);
        [PreserveSig] int GetDataFlow(out int flow);
        [PreserveSig] int ConnectTo(IntPtr other);
        [PreserveSig] int Disconnect();
        [PreserveSig] int IsConnected(out int connected);
        [PreserveSig] int GetConnectedTo(out IConnector other);
        [PreserveSig] int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPart
    {
        // Slots 1-10 are never called; declared only to keep the vtable order.
        [PreserveSig] int GetName(out IntPtr a);
        [PreserveSig] int GetLocalId(out uint a);
        [PreserveSig] int GetGlobalId(out IntPtr a);
        [PreserveSig] int GetPartType(out int a);
        [PreserveSig] int GetSubType(out Guid a);
        [PreserveSig] int GetControlInterfaceCount(out uint a);
        [PreserveSig] int GetControlInterface(uint i, out IntPtr a);
        [PreserveSig] int EnumPartsIncoming(out IntPtr a);
        [PreserveSig] int EnumPartsOutgoing(out IntPtr a);
        [PreserveSig] int GetTopologyObject(out IntPtr a);
        [PreserveSig] int Activate(uint clsCtx, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("28F54685-06FD-11D2-B27A-00A0C9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IKsControl
    {
        [PreserveSig] int KsProperty(ref KSPROPERTY property, uint propertyLength, IntPtr data, uint dataLength, out uint bytesReturned);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr a, uint b, out IntPtr c);   // unused, keeps vtable order
        [PreserveSig] int GetSimpleAudioVolume(IntPtr a, uint b, out IntPtr c);     // unused
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int state); // 0 inactive, 1 active, 2 expired
    }

    /// <summary>
    /// True if any app has an active audio stream on any playback or recording device:
    /// sound playing, a Discord/Teams call (mic open), a game, etc.
    /// </summary>
    public static bool AnyAudioActive(out string where)
    {
        where = "";
        try
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
            if (en.EnumAudioEndpoints(eAll, 1 /* DEVICE_STATE_ACTIVE */, out var col) < 0) return false;
            col.GetCount(out uint n);
            var iid = typeof(IAudioSessionManager2).GUID;
            for (uint i = 0; i < n; i++)
            {
                if (col.Item(i, out var dev) < 0) continue;
                if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object mgrObj) < 0) continue;
                if (((IAudioSessionManager2)mgrObj).GetSessionEnumerator(out var sessions) < 0) continue;
                sessions.GetCount(out int count);
                for (int j = 0; j < count; j++)
                {
                    if (sessions.GetSession(j, out var ctl) < 0) continue;
                    if (ctl.GetState(out int state) >= 0 && state == 1)
                    {
                        where = FriendlyName(dev);
                        return true;
                    }
                }
            }
        }
        catch (Exception ex) { Log.Write($"AnyAudioActive failed: {ex.Message}"); }
        return false;
    }

    /// <summary>
    /// Whether the PC currently has an audio link to the headphones: true if any matching playback
    /// endpoint is active, false if they exist but are disconnected, null if not found at all.
    /// </summary>
    public static bool? PcHasAudioLink(string match)
    {
        try
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
            if (en.EnumAudioEndpoints(0 /* eRender */, DEVICE_STATEMASK_ALL, out var col) < 0) return null;
            col.GetCount(out uint n);
            bool found = false;
            for (uint i = 0; i < n; i++)
            {
                if (col.Item(i, out var dev) < 0) continue;
                if (!FriendlyName(dev).Contains(match, StringComparison.OrdinalIgnoreCase)) continue;
                found = true;
                dev.GetState(out uint state);
                if (state == 1 /* DEVICE_STATE_ACTIVE */) return true;
            }
            return found ? false : null;
        }
        catch { return null; }
    }

    static readonly Guid IID_IDeviceTopology = typeof(IDeviceTopology).GUID;
    static readonly Guid IID_IKsControl = typeof(IKsControl).GUID;

    /// <summary>All audio endpoints (any state) with their friendly names, for diagnostics.</summary>
    public static List<string> EndpointNames()
    {
        var names = new List<string>();
        var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
        if (en.EnumAudioEndpoints(eAll, DEVICE_STATEMASK_ALL, out var col) < 0) return names;
        col.GetCount(out uint n);
        for (uint i = 0; i < n; i++)
            if (col.Item(i, out var dev) >= 0) names.Add(FriendlyName(dev));
        return names;
    }

    static string FriendlyName(IMMDevice dev)
    {
        if (dev.OpenPropertyStore(0 /* STGM_READ */, out var store) < 0) return "";
        var key = PKEY_Device_FriendlyName;
        if (store.GetValue(ref key, out var pv) < 0) return "";
        string name = pv.vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(pv.p) ?? "" : "";
        PropVariantClear(ref pv);
        return name;
    }

    static int SendViaTopology(string match, uint id, string label)
    {
        int ok = 0;
        var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
        int hr = en.EnumAudioEndpoints(eAll, DEVICE_STATEMASK_ALL, out var col);
        if (hr < 0) { Log.Write($"[{label}] EnumAudioEndpoints hr=0x{hr:X8}"); return 0; }

        col.GetCount(out uint count);
        var seenFilters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (uint i = 0; i < count; i++)
        {
            if (col.Item(i, out var dev) < 0) continue;
            string name = FriendlyName(dev);
            if (!name.Contains(match, StringComparison.OrdinalIgnoreCase)) continue;

            dev.GetState(out uint state);
            var iidTopo = IID_IDeviceTopology;
            hr = dev.Activate(ref iidTopo, CLSCTX_ALL, IntPtr.Zero, out object topoObj);
            if (hr < 0) { Log.Write($"[{label}] '{name}' state={state}: Activate(IDeviceTopology) hr=0x{hr:X8}"); continue; }
            var topo = (IDeviceTopology)topoObj;

            if (topo.GetConnector(0, out var conn) < 0) { Log.Write($"[{label}] '{name}': no connector"); continue; }
            hr = conn.GetConnectedTo(out var other);
            if (hr < 0) { Log.Write($"[{label}] '{name}': GetConnectedTo hr=0x{hr:X8}"); continue; }

            other.GetDeviceIdConnectedTo(out string filterId);
            filterId ??= "";
            // Render and capture endpoints of the same headset can share a filter; signal each filter once
            if (filterId.Length > 0 && !seenFilters.Add(filterId)) continue;

            var part = (IPart)other;
            var iidKs = IID_IKsControl;
            hr = part.Activate(CLSCTX_ALL, ref iidKs, out object ksObj);
            if (hr < 0) { Log.Write($"[{label}] '{name}': Activate(IKsControl) hr=0x{hr:X8}"); continue; }
            var ks = (IKsControl)ksObj;

            var p = new KSPROPERTY { Set = KSPROPSETID_BtAudio, Id = id, Flags = KSPROPERTY_TYPE_GET };
            hr = ks.KsProperty(ref p, (uint)Marshal.SizeOf<KSPROPERTY>(), IntPtr.Zero, 0, out _);
            Log.Write($"[{label}] '{name}' state={state} filter={filterId}: KsProperty hr=0x{hr:X8}");
            if (hr >= 0) ok++;
        }
        return ok;
    }

    // =====================================================================
    // Fallback: SetupAPI + DeviceIoControl
    // =====================================================================

    const uint IOCTL_KS_PROPERTY = 0x002F0003; // CTL_CODE(FILE_DEVICE_KS, 0, METHOD_NEITHER, FILE_ANY_ACCESS)
    const uint DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;
    const uint SPDRP_DEVICEDESC = 0x00, SPDRP_FRIENDLYNAME = 0x0C;
    const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
    const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public uint Flags; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }

    [DllImport("setupapi.dll", SetLastError = true)]
    static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwnd, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid ifGuid, uint index, ref SP_DEVICE_INTERFACE_DATA data);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int detailSize, out int required, ref SP_DEVINFO_DATA devInfo);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiGetDeviceRegistryProperty(IntPtr set, ref SP_DEVINFO_DATA devInfo, uint prop, out uint regType, byte[] buffer, int size, out int required);

    [DllImport("setupapi.dll")]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref KSPROPERTY inBuf, int inSize, IntPtr outBuf, int outSize, out int returned, IntPtr overlapped);

    /// <summary>Bluetooth audio filters whose name contains <paramref name="match"/> (empty = all).</summary>
    public static List<(string Name, string Path)> Find(string match)
    {
        var result = new List<(string Name, string Path)>();
        Guid cat = KSCATEGORY_AUDIO;
        IntPtr set = SetupDiGetClassDevs(ref cat, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == new IntPtr(-1)) throw new Win32Exception();

        try
        {
            for (uint i = 0; ; i++)
            {
                var ifData = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref cat, i, ref ifData)) break;

                var devInfo = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                SetupDiGetDeviceInterfaceDetail(set, ref ifData, IntPtr.Zero, 0, out int size, ref devInfo);
                if (size <= 0) continue;

                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    // SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize: 8 on x64, 6 on x86
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref ifData, buf, size, out _, ref devInfo)) continue;

                    string path = Marshal.PtrToStringUni(buf + 4) ?? "";
                    if (!path.Contains("bth", StringComparison.OrdinalIgnoreCase)) continue;

                    string name = GetName(set, ref devInfo);
                    if (match.Length == 0 || name.Contains(match, StringComparison.OrdinalIgnoreCase))
                        result.Add((name, path));
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }

        return result;
    }

    static string GetName(IntPtr set, ref SP_DEVINFO_DATA devInfo)
    {
        var buf = new byte[1024];
        foreach (var prop in new[] { SPDRP_FRIENDLYNAME, SPDRP_DEVICEDESC })
        {
            if (SetupDiGetDeviceRegistryProperty(set, ref devInfo, prop, out _, buf, buf.Length, out int req) && req > 0)
                return Encoding.Unicode.GetString(buf, 0, req).TrimEnd('\0');
        }
        return "";
    }

    static int SendViaSetupApi(string match, uint id, string label)
    {
        int ok = 0;
        foreach (var (name, path) in Find(match))
        {
            using var h = CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                                     IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid)
            {
                Log.Write($"[{label}] '{name}': CreateFile failed, err={Marshal.GetLastWin32Error()}");
                continue;
            }

            var p = new KSPROPERTY { Set = KSPROPSETID_BtAudio, Id = id, Flags = KSPROPERTY_TYPE_GET };
            bool res = DeviceIoControl(h, IOCTL_KS_PROPERTY, ref p, Marshal.SizeOf<KSPROPERTY>(), IntPtr.Zero, 0, out _, IntPtr.Zero);
            Log.Write($"[{label}] '{name}': DeviceIoControl {(res ? "ok" : $"failed, err={Marshal.GetLastWin32Error()}")}");
            if (res) ok++;
        }
        return ok;
    }
}
