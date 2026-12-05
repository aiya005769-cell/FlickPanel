using System.Runtime.InteropServices;

namespace FlickPanel;

/// <summary>
/// タッチスクリーンの生データ（Raw Input の HID レポート）から、指が触れている画面上の位置を読む。
/// Chrome などは指の操作でマウスカーソルを動かさないので、GetCursorPos では触った位置がわからないため。
/// </summary>
/// <remarks>
/// HID の X・Y（デジタイザーの論理座標）を、そのデジタイザーが割り当てられている画面の範囲
/// （GetPointerDeviceRects）に当てはめて、画面の座標（物理ピクセル）にする。
/// 読めなかったときは null（呼び出し側はカーソル位置などにフォールバックする）。
/// </remarks>
internal static class TouchPoint
{
    const uint RID_INPUT = 0x10000003;
    const uint RIDI_PREPARSEDDATA = 0x20000005;
    const uint RIM_TYPEHID = 2;
    const int HidP_Input = 0;
    const int HIDP_STATUS_SUCCESS = 0x00110000;
    const ushort UsagePageGeneric = 0x01, UsageX = 0x30, UsageY = 0x31;
    const int PT_TOUCH = 3, PT_INTEGRATED_PEN = 1, PT_EXTERNAL_PEN = 2;

    [DllImport("user32.dll")]
    static extern uint GetRawInputData(IntPtr hRawInput, uint command, IntPtr data, ref uint size, uint headerSize);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, IntPtr data, ref uint size);

    [DllImport("hid.dll")]
    static extern int HidP_GetCaps(IntPtr preparsed, byte[] caps);

    [DllImport("hid.dll")]
    static extern int HidP_GetValueCaps(int reportType, byte[] caps, ref ushort length, IntPtr preparsed);

    [DllImport("hid.dll")]
    static extern int HidP_GetUsageValue(int reportType, ushort usagePage, ushort linkCollection, ushort usage,
        out uint value, IntPtr preparsed, IntPtr report, uint reportLength);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct POINTER_DEVICE_INFO
    {
        public uint displayOrientation;
        public IntPtr device;
        public int pointerDeviceType;
        public IntPtr monitor;
        public uint startingCursorId;
        public ushort maxActiveContacts;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 520)] public string productString;
    }

    [DllImport("user32.dll")]
    static extern bool GetPointerDevices(ref uint count, [Out] POINTER_DEVICE_INFO[]? devices);

    [DllImport("user32.dll")]
    static extern bool GetPointerDeviceRects(IntPtr device, out Native.RECT pointerDeviceRect, out Native.RECT displayRect);

    /// <summary>デバイスごとの読み方（X・Y の場所と範囲、割り当て先の画面）</summary>
    sealed class Device
    {
        public IntPtr Preparsed;          // HidP_* に渡す（プロセスが終わるまで持つ）
        public ushort XLink, YLink;       // X・Y が入っているリンクコレクション（1 本目の指）
        public int XMin, XMax, YMin, YMax;
        public Native.RECT Display;
        public bool Ok;
    }

    static readonly Dictionary<IntPtr, Device> Devices = new();

    /// <summary>WM_INPUT の lParam から、触れている位置（画面座標・物理ピクセル）を読む。</summary>
    public static Native.POINT? Read(IntPtr hRawInput)
    {
        try
        {
            int headerSize = IntPtr.Size == 8 ? 24 : 16; // RAWINPUTHEADER
            uint size = 0;
            GetRawInputData(hRawInput, RID_INPUT, IntPtr.Zero, ref size, (uint)headerSize);
            if (size == 0 || size > 64 * 1024) return null;
            var buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (GetRawInputData(hRawInput, RID_INPUT, buf, ref size, (uint)headerSize) == unchecked((uint)-1)) return null;
                if ((uint)Marshal.ReadInt32(buf, 0) != RIM_TYPEHID) return null;
                IntPtr hDevice = Marshal.ReadIntPtr(buf, 8);
                var dev = GetDevice(hDevice);
                if (dev == null || !dev.Ok) return null;
                int sizeHid = Marshal.ReadInt32(buf, headerSize);
                int count = Marshal.ReadInt32(buf, headerSize + 4);
                if (sizeHid <= 0 || count <= 0) return null;
                IntPtr report = buf + headerSize + 8; // 1 件目のレポート
                if (HidP_GetUsageValue(HidP_Input, UsagePageGeneric, dev.XLink, UsageX, out uint x, dev.Preparsed, report, (uint)sizeHid) != HIDP_STATUS_SUCCESS) return null;
                if (HidP_GetUsageValue(HidP_Input, UsagePageGeneric, dev.YLink, UsageY, out uint y, dev.Preparsed, report, (uint)sizeHid) != HIDP_STATUS_SUCCESS) return null;
                if (dev.XMax <= dev.XMin || dev.YMax <= dev.YMin) return null;
                double fx = Math.Clamp(((int)x - dev.XMin) / (double)(dev.XMax - dev.XMin), 0, 1);
                double fy = Math.Clamp(((int)y - dev.YMin) / (double)(dev.YMax - dev.YMin), 0, 1);
                var d = dev.Display;
                return new Native.POINT
                {
                    X = d.Left + (int)Math.Round(fx * (d.Right - d.Left)),
                    Y = d.Top + (int)Math.Round(fy * (d.Bottom - d.Top)),
                };
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch (Exception) { return null; }
    }

    /// <summary>画面の構成が変わったら、割り当て先の画面を読み直す</summary>
    public static void Reset()
    {
        foreach (var d in Devices.Values) d.Ok = false; // Preparsed は使い回す
        Devices.Clear();
    }

    static Device? GetDevice(IntPtr hDevice)
    {
        if (Devices.TryGetValue(hDevice, out var known)) return known;
        var dev = new Device();
        Devices[hDevice] = dev;

        uint size = 0;
        GetRawInputDeviceInfo(hDevice, RIDI_PREPARSEDDATA, IntPtr.Zero, ref size);
        if (size == 0) return dev;
        dev.Preparsed = Marshal.AllocHGlobal((int)size);
        if (GetRawInputDeviceInfo(hDevice, RIDI_PREPARSEDDATA, dev.Preparsed, ref size) == unchecked((uint)-1)) return dev;

        // HIDP_CAPS（64 バイト）の NumberInputValueCaps は 48 バイト目
        var caps = new byte[64];
        if (HidP_GetCaps(dev.Preparsed, caps) != HIDP_STATUS_SUCCESS) return dev;
        ushort nValue = BitConverter.ToUInt16(caps, 48);
        if (nValue == 0) return dev;
        // HIDP_VALUE_CAPS は 1 件 72 バイト
        var vcaps = new byte[72 * nValue];
        ushort len = nValue;
        if (HidP_GetValueCaps(HidP_Input, vcaps, ref len, dev.Preparsed) != HIDP_STATUS_SUCCESS) return dev;
        bool hasX = false, hasY = false;
        for (int i = 0; i < len; i++)
        {
            int o = i * 72;
            ushort page = BitConverter.ToUInt16(vcaps, o);
            ushort link = BitConverter.ToUInt16(vcaps, o + 6);
            bool isRange = vcaps[o + 12] != 0;
            int lmin = BitConverter.ToInt32(vcaps, o + 40), lmax = BitConverter.ToInt32(vcaps, o + 44);
            ushort usageMin = BitConverter.ToUInt16(vcaps, o + 56);
            ushort usageMax = isRange ? BitConverter.ToUInt16(vcaps, o + 58) : usageMin;
            if (page != UsagePageGeneric) continue;
            // 指が何本も載るデバイスは指ごとにコレクションが分かれる。いちばん若いもの（1 本目の指）を使う
            if (UsageX >= usageMin && UsageX <= usageMax && (!hasX || link < dev.XLink))
            { dev.XLink = link; dev.XMin = lmin; dev.XMax = lmax; hasX = true; }
            if (UsageY >= usageMin && UsageY <= usageMax && (!hasY || link < dev.YLink))
            { dev.YLink = link; dev.YMin = lmin; dev.YMax = lmax; hasY = true; }
        }
        if (!hasX || !hasY) return dev;

        if (!FindDisplay(hDevice, out dev.Display)) return dev;
        dev.Ok = true;
        return dev;
    }

    /// <summary>そのタッチデバイスが割り当てられている画面の範囲（タブレット PC 設定で選んだ画面）</summary>
    static bool FindDisplay(IntPtr hDevice, out Native.RECT display)
    {
        display = default;
        uint count = 0;
        if (!GetPointerDevices(ref count, null) || count == 0) return false;
        var list = new POINTER_DEVICE_INFO[count];
        if (!GetPointerDevices(ref count, list)) return false;
        IntPtr pick = IntPtr.Zero;
        foreach (var d in list.Take((int)count))
            if (d.device == hDevice) pick = d.device;
        if (pick == IntPtr.Zero)
        {
            // ハンドルが一致しないときは、タッチ（なければペン）のデバイスが 1 つだけならそれ
            var touch = list.Take((int)count).Where(d => d.pointerDeviceType == PT_TOUCH).ToList();
            if (touch.Count == 0) touch = list.Take((int)count).Where(d => d.pointerDeviceType is PT_INTEGRATED_PEN or PT_EXTERNAL_PEN).ToList();
            if (touch.Count != 1) return false;
            pick = touch[0].device;
        }
        return GetPointerDeviceRects(pick, out _, out display) && display.Right > display.Left && display.Bottom > display.Top;
    }
}
