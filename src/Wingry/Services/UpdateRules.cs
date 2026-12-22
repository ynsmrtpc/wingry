using System.Text.RegularExpressions;
using Wingry.Core;

namespace Wingry.Services;

/// <summary>
/// Güncelleme istisnaları. Üç tür vardır:
///  - Hiç güncelleme: hem Wingry'de gizlenir hem <c>winget pin --blocking</c> ile winget'e bildirilir.
///  - Ana sürümde kal (ör. 3.x): <c>winget pin --version 3.*</c>; Wingry yalnızca o aralıktaki güncellemeyi önerir.
///  - Yalnızca Wingry'de gizle: eski "Yoksay"; winget'in haberi olmaz.
/// Wingry kendi kaydına bakar; winget'e elle eklenmiş pin'ler burada görünmez (pin listesi COM API'sinde yok,
/// metin çıktısı da ayrıştırılmıyor).
/// </summary>
public static partial class UpdateRules
{
    // Her öğe: kimlik|kural|kaynak   (kural: "*" = hiç güncelleme, "3" = 3.x içinde kal)
    private const string PinsSetting = "surum_sabitleri";
    private const uint NoPin = 0x8A150063, NotInstalled = 0x8A150014;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public sealed record Pin(string Id, string Rule, string Source)
    {
        public bool Blocked => Rule == "*";
    }

    public static Dictionary<string, Pin> Pins()
    {
        var d = new Dictionary<string, Pin>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in Settings.GetSet(PinsSetting))
            if (s.Split('|') is [var id, var rule, var src]) d[id] = new Pin(id, rule, src);
        return d;
    }

    /// <summary>Bir istisnası olan bütün kimlikler (gizlenenler dahil).</summary>
    public static List<string> AllIds() =>
        Settings.GetSet(Settings.IgnoredUpdates).Union(Pins().Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

    public static bool IsBlocked(string id) => Pins().TryGetValue(id, out var p) && p.Blocked;

    /// <summary>Kullanıcıya gösterilecek kısa açıklama; istisna yoksa null.</summary>
    public static string? Describe(string id) =>
        Pins().TryGetValue(id, out var p) ? p.Blocked ? "Güncellenmiyor" : $"{p.Rule}.x içinde güncelleniyor"
        : Settings.GetSet(Settings.IgnoredUpdates).Contains(id) ? "Yalnızca Wingry'de gizli" : null;

    public static bool CanPin(PackageInfo p) => p.IsInstalled && p.Source is "winget" or "msstore" && Tools.SafeArg(p.Id);

    /// <summary>"3.12.4" → "3". Sayıyla başlamayan ya da tek parçalı sürümlerde null.</summary>
    public static string? MajorOf(string version) => MajorRegex().Match(version) is { Success: true } m ? m.Groups[1].Value : null;

    public static void HideOnly(string id)
    {
        var set = Settings.GetSet(Settings.IgnoredUpdates);
        if (set.Add(id)) Settings.SetSet(Settings.IgnoredUpdates, set);
    }

    /// <summary>Hiç güncelleme. Dönüş: hata iletisi ya da null. Hata olursa paket yine de Wingry'de gizlenir.</summary>
    public static async Task<string?> BlockAsync(PackageInfo p)
    {
        HideOnly(p.Id);
        var err = await WingetPin(p.Id, p.Source, "--blocking");
        if (err is null) SavePin(new Pin(p.Id, "*", p.Source));
        return err;
    }

    /// <summary>Yüklü ana sürümde kal. Hata olursa hiçbir şey değişmez.</summary>
    public static async Task<string?> KeepMajorAsync(PackageInfo p)
    {
        if (MajorOf(p.InstalledVersion) is not { } major) return "Bu uygulamanın sürüm numarası ana sürüme ayrılamıyor.";
        var err = await WingetPin(p.Id, p.Source, $"--version {major}.*");
        if (err is not null) return err;
        SavePin(new Pin(p.Id, major, p.Source));
        Unhide(p.Id);
        return null;
    }

    /// <summary>İstisnayı kaldırır. winget'ten kaldırılamazsa Wingry'nin kaydı da durur (ikisi ayrışmasın).</summary>
    public static async Task<string?> RemoveAsync(string id)
    {
        if (Pins().TryGetValue(id, out var pin))
        {
            var (code, err) = await RunPin($"pin remove --id \"{id}\" -e{SourceArg(pin.Source)}");
            // Uygulama kaldırılmışsa winget eşleştiremez; kayıt burada tutulsa da işe yaramaz
            if (code is not (0 or NoPin or NotInstalled)) return err;
            SavePin(null, id);
        }
        Unhide(id);
        return null;
    }

    private static void Unhide(string id)
    {
        var set = Settings.GetSet(Settings.IgnoredUpdates);
        if (set.Remove(id)) Settings.SetSet(Settings.IgnoredUpdates, set);
    }

    private static void SavePin(Pin? pin, string? removeId = null)
    {
        var d = Pins();
        if (pin is not null) d[pin.Id] = pin; else d.Remove(removeId!);
        Settings.SetSet(PinsSetting, d.Values.Select(x => $"{x.Id}|{x.Rule}|{x.Source}"));
    }

    private static string SourceArg(string source) => source is "winget" or "msstore" ? " --source " + source : "";

    private static async Task<string?> WingetPin(string id, string source, string rule)
    {
        var (code, err) = await RunPin($"pin add --id \"{id}\" -e{SourceArg(source)} {rule} --force"); // --force: varsa üzerine yaz
        return code == 0 ? null : err;
    }

    private static async Task<(uint Code, string Error)> RunPin(string args)
    {
        await Gate.WaitAsync();
        try
        {
            var (code, output) = await Task.Run(() => Tools.Run("winget.exe", args + " --disable-interactivity --accept-source-agreements", 60_000));
            uint u = unchecked((uint)code);
            if (u is not (0 or NoPin)) Log.Write($"winget {args} -> 0x{u:X8}: {output.Trim().Split('\n').LastOrDefault()?.Trim()}");
            return (u, code == -1 ? "winget yanıt vermedi (zaman aşımı)." : $"winget istisnayı kaydedemedi (0x{u:X8}).");
        }
        catch (Exception ex) { Log.Error("winget pin", ex); return (uint.MaxValue, ex.Message); }
        finally { Gate.Release(); }
    }

    [GeneratedRegex(@"^(\d+)\.")] private static partial Regex MajorRegex();
}
