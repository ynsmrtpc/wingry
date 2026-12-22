using System.Runtime.InteropServices;
using Microsoft.Windows.AppLifecycle;
using Wingry.Services;

namespace Wingry.Core;

/// <summary>
/// Arayüz tek kopya çalışır. Wingry arka planda (bildirim alanında) açıkken yeniden başlatılırsa
/// yeni süreç açılışı mevcut kopyaya devreder ve kapanır; mevcut kopya penceresini öne getirir.
/// --task / --worker kipleri bu kontrole girmez.
/// </summary>
public static class SingleInstance
{
    private const string Key = "Wingry.Arayuz";

    /// <summary>Bu süreç arayüzü açmalı mı? false: açılış zaten çalışan kopyaya iletildi, çıkılmalı.</summary>
    public static bool TryBecomeMain()
    {
        try
        {
            var key = AppInstance.FindOrRegisterForKey(Key);
            if (key.IsCurrent)
            {
                key.Activated += OnActivated;
                return true;
            }

            // Oturum açılışında otomatik başlatma ve Wingry zaten açık: yapacak bir şey yok.
            if (Environment.GetCommandLineArgs().Contains(AutoStart.Arg)) return false;

            // Ön plana gelme izni: aksi hâlde Windows, arka plandaki kopyanın penceresini öne almasını engeller.
            AllowSetForegroundWindow((int)key.ProcessId);
            var args = AppInstance.GetCurrent().GetActivatedEventArgs();
            var done = CreateEventW(0, true, false, null);
            _ = Task.Run(() =>
            {
                try { key.RedirectActivationToAsync(args).AsTask().Wait(TimeSpan.FromSeconds(10)); }
                catch (Exception ex) { Log.Error("Tek kopya: yönlendirme", ex); }
                finally { SetEvent(done); }
            });
            // STA iş parçacığında COM çağrılarını pompalayarak bekle (belgelenmiş yöntem).
            CoWaitForMultipleObjects(0, 12_000, 1, [done], out _);
            CloseHandle(done);
            return false;
        }
        catch (Exception ex)
        {
            // Yönlendirme altyapısı çalışmazsa (ör. farklı yetki düzeyleri) en azından uygulama açılsın.
            Log.Error("Tek kopya denetimi", ex);
            return true;
        }
    }

    /// <summary>
    /// Yönetici olarak yeniden başlatma / güncelleme öncesi: yeni süreç kendini bu kopyaya
    /// devretmesin diye anahtar bırakılır.
    /// </summary>
    public static void Release()
    {
        try { AppInstance.GetCurrent().UnregisterKey(); } catch (Exception ex) { Log.Error("Tek kopya: anahtar bırakma", ex); }
    }

    private static void OnActivated(object? sender, AppActivationArguments e)
    {
        string cmd = e.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs la ? la.Arguments ?? "" : "";
        App.Window?.DispatcherQueue.TryEnqueue(() =>
        {
            App.Window.ShowFromBackground();
            // Kısayolla "--sayfa <ad>" verildiyse o sayfaya git
            var parts = cmd.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            int i = Array.IndexOf(parts, "--sayfa");
            if (i >= 0 && i + 1 < parts.Length) App.Window.Navigate(parts[i + 1].Trim('"'));
        });
    }

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateEventW(nint attrs, bool manualReset, bool initialState, string? name);
    [DllImport("kernel32.dll")] private static extern bool SetEvent(nint handle);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    [DllImport("ole32.dll")] private static extern uint CoWaitForMultipleObjects(uint flags, uint timeout, uint count, nint[] handles, out uint index);
}
