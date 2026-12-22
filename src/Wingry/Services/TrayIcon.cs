using System.Runtime.InteropServices;
using Wingry.Core;

namespace Wingry.Services;

/// <summary>
/// Bildirim alanı (sistem tepsisi) simgesi. WinUI 3'te hazır karşılığı yok; Shell_NotifyIcon ile.
/// Pencere kapatılınca Wingry burada çalışmaya devam eder ("gizli simgeleri göster" altında görünür).
///  - Sol tık / Enter: pencereyi göster
///  - Sağ tık: Wingry'yi aç · Çıkış
///  - Explorer yeniden başlarsa ("TaskbarCreated") simge yeniden eklenir.
/// Simgenin mesajlarını alan görünmez pencere UI iş parçacığında oluşturulur; WinUI'nin mesaj döngüsü onu da pompalar.
/// </summary>
public static class TrayIcon
{
    /// <summary>Ayar anahtarı: pencere kapatılınca arka planda (bildirim alanında) çalışmaya devam et.</summary>
    public const string CloseToTraySetting = "kapatinca_arkaplanda";
    private const string HintShownSetting = "arkaplan_bilgisi_gosterildi";

    private const uint WM_APP_TRAY = 0x8000 + 1;
    private const int CmdOpen = 1, CmdExit = 2;

    private static nint _hwnd;
    private static nint _icon;
    private static uint _taskbarCreated;
    private static WndProcDelegate? _wndProc; // GC toplamasın
    private static Action? _onOpen, _onExit, _onBalloonClick;

    public static bool IsActive => _hwnd != 0;

    public static void Init(Action onOpen, Action onExit)
    {
        if (_hwnd != 0) return;
        _onOpen = onOpen;
        _onExit = onExit;
        try
        {
            _wndProc = WndProc;
            var hInstance = GetModuleHandleW(null);
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = hInstance,
                lpszClassName = "WingryTepsiPenceresi",
            };
            RegisterClassExW(ref wc);
            // Mesaj-yalnız pencere (HWND_MESSAGE) "TaskbarCreated" yayınını alamaz; gizli üst düzey pencere kullanılır.
            _hwnd = CreateWindowExW(0, wc.lpszClassName, "Wingry", 0, 0, 0, 0, 0, 0, 0, hInstance, 0);
            if (_hwnd == 0) throw new InvalidOperationException("Tepsi penceresi oluşturulamadı (" + Marshal.GetLastWin32Error() + ")");

            _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
            _icon = LoadImageW(0, Path.Combine(Paths.AppDir, "Assets", "wingry.ico"), 1 /* IMAGE_ICON */,
                GetSystemMetrics(49 /* SM_CXSMICON */), GetSystemMetrics(50 /* SM_CYSMICON */), 0x10 /* LR_LOADFROMFILE */);
            Add();
            // Environment.Exit dahil her çıkışta simge kaldırılsın (yoksa fare üstüne gelene kadar hayalet simge kalır).
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Tepsi simgesi", ex);
            _hwnd = 0;
        }
    }

    private static NOTIFYICONDATAW Data(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = WM_APP_TRAY,
        hIcon = _icon,
        szTip = "Wingry",
        szInfo = "",
        szInfoTitle = "",
    };

    private static void Add()
    {
        var d = Data(0x1 | 0x2 | 0x4 | 0x80); // NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP
        Shell_NotifyIconW(0 /* NIM_ADD */, ref d);
        d.uTimeoutOrVersion = 4; // NOTIFYICON_VERSION_4
        Shell_NotifyIconW(4 /* NIM_SETVERSION */, ref d);
    }

    /// <summary>Windows bildirimi olarak görünen kısa bilgi balonu. Tıklanınca <paramref name="onClick"/>, verilmezse pencere açılır.</summary>
    public static void ShowBalloon(string title, string message, Action? onClick = null)
    {
        if (_hwnd == 0) return;
        _onBalloonClick = onClick;
        var d = Data(0x10 /* NIF_INFO */);
        d.szInfoTitle = title.Length > 63 ? title[..63] : title;
        d.szInfo = message.Length > 255 ? message[..255] : message;
        d.dwInfoFlags = 0x1 | 0x80; // NIIF_INFO | NIIF_RESPECT_QUIET_TIME
        Shell_NotifyIconW(1 /* NIM_MODIFY */, ref d);
    }

    public static void Dispose()
    {
        if (_hwnd == 0) return;
        var d = Data(0);
        Shell_NotifyIconW(2 /* NIM_DELETE */, ref d);
        DestroyWindow(_hwnd);
        _hwnd = 0;
        if (_icon != 0) { DestroyIcon(_icon); _icon = 0; }
    }

    /// <summary>Pencere ilk kez arka plana gidince bir kereliğine nerede olduğunu söyle.</summary>
    public static void ShowFirstTimeHint()
    {
        if (Settings.GetBool(HintShownSetting, false)) return;
        Settings.Set(HintShownSetting, true);
        ShowBalloon("Wingry arka planda çalışıyor",
            "Simgesi bildirim alanında (gizli simgeler ˄). Tamamen kapatmak için simgeye sağ tıklayıp Çıkış'ı seçin.");
    }

    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_APP_TRAY)
        {
            uint evt = (uint)(lParam.ToInt64() & 0xFFFF);
            switch (evt)
            {
                case 0x0400: // NIN_SELECT (sol tık)
                case 0x0401: // NIN_KEYSELECT (Enter / boşluk)
                case 0x0203: // WM_LBUTTONDBLCLK
                    _onOpen?.Invoke();
                    break;
                case 0x0405: // NIN_BALLOONUSERCLICK (bildirime tıklandı)
                    (_onBalloonClick ?? _onOpen)?.Invoke();
                    break;
                case 0x007B: // WM_CONTEXTMENU (sağ tık / menü tuşu)
                    int x = (short)(wParam.ToInt64() & 0xFFFF), y = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
                    ShowMenu(x, y);
                    break;
            }
            return 0;
        }
        if (msg == _taskbarCreated && _taskbarCreated != 0)
        {
            Add(); // Explorer yeniden başladı
            return 0;
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private static void ShowMenu(int x, int y)
    {
        var menu = CreatePopupMenu();
        try
        {
            AppendMenuW(menu, 0 /* MF_STRING */, CmdOpen, "Wingry'yi aç");
            AppendMenuW(menu, 0x800 /* MF_SEPARATOR */, 0, null);
            AppendMenuW(menu, 0, CmdExit, "Çıkış");
            SetMenuDefaultItem(menu, CmdOpen, 0);
            // Menü, dışına tıklanınca kapansın diye pencere önce öne alınır (Shell_NotifyIcon belgelerindeki kural).
            SetForegroundWindow(_hwnd);
            int cmd = TrackPopupMenuEx(menu, 0x0100 | 0x0002 | 0x0080 /* TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_NONOTIFY */, x, y, _hwnd, 0);
            PostMessageW(_hwnd, 0 /* WM_NULL */, 0, 0);
            if (cmd == CmdOpen) _onOpen?.Invoke();
            else if (cmd == CmdExit) _onExit?.Invoke();
        }
        finally { DestroyMenu(menu); }
    }

    // ------------------------------------------------------------------ Win32

    private delegate nint WndProcDelegate(nint hwnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public nint lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint msg, ref NOTIFYICONDATAW data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint LoadImageW(nint inst, string name, uint type, int cx, int cy, uint load);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(nint menu, uint flags, nint id, string? text);
    [DllImport("user32.dll")] private static extern bool SetMenuDefaultItem(nint menu, uint item, uint byPos);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, nint tpm);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
}
