using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Wingry.Core;
using Wingry.Services;

namespace Wingry.Pages;

/// <summary>Active Directory görüntüleyici (salt okunur). Her sekme ilk açıldığında bir kez okunur; Yenile ile tazelenir.</summary>
public sealed partial class DirectoryPage : Page
{
    private static readonly Dictionary<AdKind, (string Label, Func<AdItem, bool> Test)[]> Filters = new()
    {
        [AdKind.User] =
        [
            ("Tüm kullanıcılar", _ => true),
            ("Etkin olanlar", i => !i.Disabled),
            ("Devre dışı olanlar", i => i.Disabled),
            ("Kilitli hesaplar", i => i.Locked),
            ("Parolası 14 gün içinde dolacaklar", i => !i.Disabled && i.PasswordExpires is { } d && d > DateTime.Now && d < DateTime.Now.AddDays(14)),
            ("Parolası dolmuş olanlar", i => !i.Disabled && (i.PasswordExpired || i.MustChangePassword)),
            ("90 gündür oturum açmayanlar", i => i.Inactive),
        ],
        [AdKind.Group] =
        [
            ("Tüm gruplar", _ => true),
            ("Güvenlik grupları", i => i.SecurityGroup),
            ("Dağıtım grupları", i => !i.SecurityGroup),
        ],
        [AdKind.Computer] =
        [
            ("Tüm bilgisayarlar", _ => true),
            ("Etkin olanlar", i => !i.Disabled),
            ("Devre dışı olanlar", i => i.Disabled),
            ("Sunucular", i => i.Os.Contains("Server", StringComparison.OrdinalIgnoreCase)),
            ("90 gündür oturum açmayanlar", i => i.Inactive),
        ],
    };

    private readonly Dictionary<AdKind, List<AdItem>> _data = [];
    private readonly Dictionary<AdKind, string> _errors = [];
    private readonly HashSet<AdKind> _loading = [];
    private AdKind _kind = AdKind.User;
    private List<AdItem> _shown = [];
    private bool _switching;

    public DirectoryPage()
    {
        InitializeComponent();
        SetupTab();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        if (!_data.ContainsKey(_kind)) await LoadAsync();
    }

    private void SetupTab()
    {
        _switching = true;
        Query.Text = "";
        Query.PlaceholderText = _kind switch
        {
            AdKind.User => "Ad, hesap, e-posta ya da departman ara",
            AdKind.Group => "Grup adı ya da açıklama ara",
            _ => "Bilgisayar adı ya da işletim sistemi ara",
        };
        Filter.ItemsSource = Filters[_kind].Select(f => f.Label).ToList();
        Filter.SelectedIndex = 0;
        _switching = false;
    }

    private async Task LoadAsync()
    {
        var kind = _kind;
        if (!_loading.Add(kind)) return;
        _errors.Remove(kind);
        Render();
        try { _data[kind] = await Task.Run(() => DirectoryService.List(kind)); }
        catch (Exception ex)
        {
            Log.Error("Active Directory", ex);
            _data.Remove(kind);
            _errors[kind] = DirectoryService.FriendlyError(ex);
        }
        _loading.Remove(kind);
        if (kind == _kind) Render(); // bu arada başka sekmeye geçilmiş olabilir
    }

    private void Render()
    {
        bool loading = _loading.Contains(_kind);
        LoadingRing.IsActive = loading;
        RefreshBtn.IsEnabled = !loading;
        var all = loading ? [] : _data.GetValueOrDefault(_kind) ?? [];
        var q = Query.Text.Trim();
        var test = Filters[_kind][Math.Max(0, Filter.SelectedIndex)].Test;
        _shown = all.Where(i => test(i) && (q.Length == 0 || i.Matches(q))).ToList();
        List.ItemsSource = _shown;
        ExportBtn.IsEnabled = _shown.Count > 0;
        Summary.Text = loading ? "Okunuyor…" : all.Count == 0 ? "" :
            (_shown.Count == all.Count ? $"{Format.Number(all.Count)} kayıt" : $"{Format.Number(_shown.Count)} / {Format.Number(all.Count)} kayıt")
            + (all.Count >= DirectoryService.MaxRows ? " (liste sınırına ulaşıldı, tamamı değil)" : "");
        Empty.Text = _errors.GetValueOrDefault(_kind) ?? "Eşleşen kayıt yok.";
        Empty.Visibility = !loading && _shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnTab(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var kind = ReferenceEquals(sender.SelectedItem, TabGroups) ? AdKind.Group : ReferenceEquals(sender.SelectedItem, TabComputers) ? AdKind.Computer : AdKind.User;
        if (kind == _kind) return;
        _kind = kind;
        SetupTab();
        if (_data.ContainsKey(kind)) Render(); else { Render(); await LoadAsync(); }
    }

    private void OnQuery(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) { if (!_switching) Render(); }
    private void OnFilter(object sender, SelectionChangedEventArgs e) { if (!_switching) Render(); }
    private async void OnRefresh(object sender, RoutedEventArgs e) => await LoadAsync();
    private async void OnExport(object sender, RoutedEventArgs e) =>
        await ExportAsync(_kind switch { AdKind.User => "Kullanıcılar", AdKind.Group => "Gruplar", _ => "Bilgisayarlar" }, _shown);

    private static async Task ExportAsync(string name, List<AdItem> items)
    {
        try
        {
            var safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(App.Window!.AppWindow.Id) { SuggestedFileName = $"{safe} {DateTime.Now:yyyy-MM-dd}" };
            picker.FileTypeChoices.Add("CSV dosyası", [".csv"]);
            var res = await picker.PickSaveFileAsync();
            if (res is null || string.IsNullOrEmpty(res.Path)) return;
            await Task.Run(() => DirectoryService.ExportCsv(res.Path, items));
            Ui.Toast("Dışa aktarıldı", $"{Path.GetFileName(res.Path)} · {Format.Number(items.Count)} kayıt. Dosya kişisel bilgiler içerebilir, paylaşırken dikkat edin.");
        }
        catch (Exception ex) { Ui.Error("Dışa aktarılamadı", ex.Message); }
    }

    // ---------------------------------------------------------------- ayrıntı

    private bool _dialogOpen;

    private async void OnItem(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not AdItem item || _dialogOpen) return;
        _dialogOpen = true;
        try { await ShowDetailAsync(item); }
        catch (Exception ex) { Log.Error("AD ayrıntı", ex); Ui.Error("Ayrıntı açılamadı", ex.Message); }
        finally { _dialogOpen = false; }
    }

    private static List<(string Label, string Value)> Details(AdItem i)
    {
        static string D(DateTime? d) => d is { } v ? DirectoryService.Day(v) : "";
        var rows = new List<(string, string)> { ("Hesap adı", i.Sam) };
        if (i.Kind == AdKind.User)
            rows.AddRange([
                ("Durum", i.StatusText), ("E-posta", i.Mail), ("Departman", i.Department), ("Unvan", i.Title), ("Telefon", i.Phone),
                ("Ofis", i.Office), ("Yönetici", i.Manager), ("Son oturum", i.LastLogon is null ? "Oturum açmamış" : D(i.LastLogon) + " (14 güne kadar gecikmeli olabilir)"),
                ("Parola değişimi", D(i.PasswordSet)),
                ("Parola bitişi", i.MustChangePassword ? "İlk oturumda değiştirmeli" : i.PasswordExpires is null ? "Süresiz" : D(i.PasswordExpires) + (i.PasswordExpired ? " (dolmuş)" : "")),
                ("Hesap bitişi", i.AccountExpires is null ? "Süresiz" : D(i.AccountExpires)),
            ]);
        else if (i.Kind == AdKind.Computer)
            rows.AddRange([
                ("Durum", i.StatusText), ("DNS adı", i.DnsName), ("İşletim sistemi", i.Os), ("Sürüm", i.OsVersion),
                ("Son oturum", i.LastLogon is null ? "Oturum açmamış" : D(i.LastLogon) + " (14 güne kadar gecikmeli olabilir)"),
            ]);
        else rows.AddRange([("Tür", i.GroupTypeText), ("E-posta", i.Mail)]);
        rows.AddRange([("Açıklama", i.Description), ("Oluşturulma", D(i.Created)), ("Konum", DirectoryService.ParentOf(i.Dn))]);
        return rows.Where(r => r.Item2.Length > 0).ToList();
    }

    private async Task ShowDetailAsync(AdItem item)
    {
        var caption = (Style)Application.Current.Resources["Caption"];
        var grid = new Grid { ColumnSpacing = 16, RowSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var (label, value) in Details(item))
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, Style = caption, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
            var v = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            Grid.SetRow(l, row); Grid.SetRow(v, row); Grid.SetColumn(v, 1);
            grid.Children.Add(l); grid.Children.Add(v);
        }

        bool isGroup = item.Kind == AdKind.Group;
        var head = new TextBlock { Text = isGroup ? "Üyeler" : "Üye olduğu gruplar", Style = (Style)Application.Current.Resources["SectionHeader"] };
        var ring = new ProgressRing { IsActive = true, Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Left };
        var related = new ListView { SelectionMode = ListViewSelectionMode.None, MaxHeight = 260, Visibility = Visibility.Collapsed };
        var note = new TextBlock { Style = caption, Visibility = Visibility.Collapsed };
        var d = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = item.Name,
            Content = new ScrollViewer { Content = new StackPanel { Width = 520, Padding = new Thickness(0, 0, 16, 0), Children = { grid, head, ring, related, note } } },
            CloseButtonText = "Kapat",
            DefaultButton = ContentDialogButton.Close,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        };
        d.Resources["ContentDialogMaxWidth"] = 640d;
        if (isGroup) { d.PrimaryButtonText = "Üyeleri CSV'ye aktar"; d.IsPrimaryButtonEnabled = false; }

        List<AdItem> items = [];
        d.Opened += async (_, _) =>
        {
            try
            {
                items = await Task.Run(() => isGroup ? DirectoryService.MembersOf(item) : DirectoryService.GroupsOf(item));
                head.Text += $" ({Format.Number(items.Count)}{(items.Count >= DirectoryService.MaxRows ? "+" : "")})";
                related.ItemsSource = items.Select(i => isGroup ? $"{i.Name}  ·  {i.KindText}" : i.Name).ToList();
                related.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                note.Text = items.Count == 0 ? (isGroup ? "Üyesi yok." : "Hiçbir gruba üye değil.") : "Yalnızca doğrudan üyelikler gösterilir; iç içe gruplar açılmaz.";
                d.IsPrimaryButtonEnabled = isGroup && items.Count > 0;
            }
            catch (Exception ex) { Log.Error("AD üyelik", ex); note.Text = DirectoryService.FriendlyError(ex); }
            ring.IsActive = false; ring.Visibility = Visibility.Collapsed;
            note.Visibility = Visibility.Visible;
        };
        if (await d.ShowAsync() == ContentDialogResult.Primary) await ExportAsync(item.Name + " üyeleri", items);
    }
}
