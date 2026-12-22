using Microsoft.UI.Xaml;
using Wingry.Core;
using Wingry.Services;

namespace Wingry;

public partial class App : Application
{
    public static MainWindow? Window { get; private set; }

    /// <summary>Gerçek çıkış (tepsi menüsü "Çıkış"): pencere kapatılınca arka plana gitme.</summary>
    public static bool ExitRequested { get; private set; }

    private static bool _confirmingExit;

    /// <summary>
    /// Süren paket işlemi varsa çıkmadan önce sor. Pencere gizli olabileceği için
    /// ContentDialog değil, sahipsiz Win32 iletişim kutusu kullanılır.
    /// </summary>
    public static bool ConfirmExit()
    {
        int active = OperationQueue.ActiveCount;
        if (active == 0) return true;
        if (_confirmingExit) return false; // soru zaten ekranda
        _confirmingExit = true;
        try
        {
            const uint flags = 0x4 | 0x30 | 0x100 | 0x10000 | 0x40000; // YESNO | ICONWARNING | DEFBUTTON2 | SETFOREGROUND | TOPMOST
            return MessageBoxW(0, $"{active} uygulama işlemi henüz bitmedi. Şimdi çıkarsanız ilerlemeyi göremezsiniz ve kalan işlemler yarım kalabilir.\n\nYine de çıkılsın mı?",
                "Wingry", flags) == 6; // IDYES
        }
        finally { _confirmingExit = false; }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int MessageBoxW(nint hwnd, string text, string caption, uint type);

    public static void ExitApp()
    {
        if (!ConfirmExit()) return;
        ExitRequested = true;
        TrayIcon.Dispose();
        Current.Exit();
    }

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => { Log.Error("UI", e.Exception); e.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("Task", e.Exception); e.SetObserved(); };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Window = new MainWindow();
        TrayIcon.Init(onOpen: () => Window.ShowFromBackground(), onExit: ExitApp);

        // Oturum açılışında başlatıldıysa (Run: --baslangic) istenirse pencere hiç gösterilmez,
        // Wingry bildirim alanında bekler. Tepsi simgesi kurulamadıysa eski davranış: simge durumu.
        bool startHidden = AutoStart.LaunchedAtLogon && Settings.GetBool("baslangicta_kucuk", true);
        if (startHidden && TrayIcon.IsActive)
        {
            // Activate edilmeyen pencere görünmez; ilk gösterimde (tepsi / yeniden başlatma) çizilir.
        }
        else
        {
            Window.Activate();
            if (startHidden && Window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter op
                && Window.Content is FrameworkElement root)
            {
                // İlk çizimden önce küçültmek WinUI'de E_INVALIDARG ile çöküyor: içerik yüklendikten sonra küçült
                root.Loaded += (_, _) => Window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => op.Minimize());
            }
        }
        AutoStart.Refresh();

        // --sayfa <ad>: belirli bir sayfayla aç (kısayollar için). Ör. --sayfa apps, --sayfa tweak:AI
        var argv = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(argv, "--sayfa");
        if (i > 0 && i + 1 < argv.Length) Window.Navigate(argv[i + 1]);

        // Isınma: winget bağlantısı ve ince ayar kataloğu arka planda, pencere açıldıktan sonra.
        _ = Task.Run(TweakCatalog.Load);
        _ = AppState.RefreshInstalledAsync().ContinueWith(_ => WingetService.WarmUpSearchAsync());
        Pages.AutoCleaner.Restart();
        _ = UpdateService.LauncherPath; // başlatıcının yerini kaydet (yönetici kipinde ortam değişkeni kaybolabiliyor)
        _ = CheckUpdateQuietlyAsync();
        BundleService.StartWatching(); // Wingry.exe yanındaki Paketler klasörü
    }

    /// <summary>Günde en çok bir kez, açılıştan 15 sn sonra sessizce yeni sürüme bak.</summary>
    private static async Task CheckUpdateQuietlyAsync()
    {
        if (!Settings.GetBool("guncelleme_otomatik", true)) return;
        if (DateTime.Now - UpdateService.LastCheck < TimeSpan.FromHours(20)) return;
        await Task.Delay(15_000);
        try
        {
            if (await UpdateService.CheckAsync() is not { } u) return;
            // Pencere arka plandaysa uygulama içi bildirim görünmez: Windows bildirimi kullan.
            if (Window?.IsInBackground == true)
                TrayIcon.ShowBalloon("Wingry'nin yeni sürümü var", $"{u.Version.ToString(3)} hazır. Yüklemek için bu bildirime tıklayın.",
                    onClick: () => { Window.ShowFromBackground(); Window.Navigate("settings"); });
            else
                Ui.Toast("Wingry'nin yeni sürümü var", $"{u.Version.ToString(3)} hazır. Ayarlar > Wingry güncellemesi'nden tek tıkla yükleyebilirsiniz.", Microsoft.UI.Xaml.Controls.InfoBarSeverity.Informational, 15);
        }
        catch (Exception ex) { Log.Error("Güncelleme denetimi", ex); }
    }
}
