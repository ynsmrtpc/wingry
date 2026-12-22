using System.DirectoryServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Wingry.Core;

namespace Wingry.Services;

public enum AdKind { User, Group, Computer, Other }

/// <summary>Active Directory'den okunan tek kayıt. Listede gösterilen ve CSV'ye yazılan alanlar.</summary>
public sealed class AdItem
{
    public required AdKind Kind { get; init; }
    public required string Dn { get; init; }
    public required string Name { get; init; }
    public string Sam { get; init; } = "";
    public string Description { get; init; } = "";
    public string Mail { get; init; } = "";
    public string Department { get; init; } = "";
    public string Title { get; init; } = "";
    public string Phone { get; init; } = "";
    public string Office { get; init; } = "";
    public string Manager { get; init; } = "";
    public string Os { get; init; } = "";
    public string OsVersion { get; init; } = "";
    public string DnsName { get; init; } = "";
    public bool Disabled { get; init; }
    public bool Locked { get; init; }
    public bool PasswordExpired { get; init; }
    public bool MustChangePassword { get; init; }
    public DateTime? PasswordExpires { get; init; }
    public DateTime? PasswordSet { get; init; }
    public DateTime? LastLogon { get; init; }
    public DateTime? AccountExpires { get; init; }
    public DateTime? Created { get; init; }
    public bool SecurityGroup { get; init; }
    public string GroupScope { get; init; } = "";
    public int PrimaryGroupId { get; init; }
    public SecurityIdentifier? Sid { get; init; }

    public bool AccountExpired => AccountExpires < DateTime.Now;

    /// <summary>lastLogonTimestamp 14 güne kadar geriden gelir; 90 günlük eşik için yeterli.</summary>
    public bool Inactive => !Disabled && (LastLogon ?? Created) < DateTime.Now.AddDays(-90);

    public string KindText => Kind switch { AdKind.User => "Kullanıcı", AdKind.Group => "Grup", AdKind.Computer => "Bilgisayar", _ => "Diğer" };
    public string GroupTypeText => (SecurityGroup ? "Güvenlik" : "Dağıtım") + " · " + GroupScope;

    // Liste sütunları
    public string Line2 => string.Join("  ·  ", (Kind switch
    {
        AdKind.User => new[] { Sam, Mail },
        AdKind.Computer => [DnsName, Description],
        _ => [Description],
    }).Where(s => s.Length > 0));

    public string Column2 => Kind switch
    {
        AdKind.User => Department.Length > 0 ? Department : Title,
        AdKind.Computer => Os,
        AdKind.Group => GroupTypeText,
        _ => "",
    };

    public string Column3 => Kind is AdKind.User or AdKind.Computer ? (LastLogon is { } d ? "Son oturum " + DirectoryService.Day(d) : "Oturum açmamış") : "";

    public string StatusText => Kind is not (AdKind.User or AdKind.Computer) ? "" :
        Disabled ? "Devre dışı" : Locked ? "Kilitli" : AccountExpired ? "Süresi dolmuş" :
        Kind == AdKind.User && MustChangePassword ? "Parola değişmeli" :
        Kind == AdKind.User && PasswordExpired ? "Parola dolmuş" : "Etkin";

    public bool Matches(string q) =>
        new[] { Name, Sam, Mail, Department, Title, Description, Os, DnsName, Phone, Office }
            .Any(s => s.Contains(q, StringComparison.CurrentCultureIgnoreCase));
}

/// <summary>
/// Active Directory sorguları. SALT OKUNUR: bu sınıfta AD'ye yazan (CommitChanges vb.) hiçbir çağrı olmamalı.
/// Oturum açmış domain hesabıyla, imzalı ve şifreli LDAP üzerinden bağlanır; parola istenmez, saklanmaz.
/// Okunan bilgiler yalnızca bellekte tutulur.
/// </summary>
public static partial class DirectoryService
{
    /// <summary>Ayar anahtarı: AD sayfası menüde görünsün mü (varsayılan kapalı).</summary>
    public const string EnabledSetting = "active_directory";
    /// <summary>Çok büyük domain'lerde belleği korumak için liste başına üst sınır.</summary>
    public const int MaxRows = 20_000;

    /// <summary>Bilgisayar bir domain'e üye mi (ağa çıkmadan, yerel bilgi).</summary>
    public static bool IsDomainJoined { get; } = CheckJoined();
    public static bool IsEnabled => IsDomainJoined && Settings.GetBool(EnabledSetting, false);

    private static bool CheckJoined()
    {
        try
        {
            if (NetGetJoinInformation(null, out var name, out int status) != 0) return false;
            NetApiBufferFree(name);
            return status == 3; // NetSetupDomainName
        }
        catch (Exception ex) { Log.Error("Domain denetimi", ex); return false; }
    }

    private static readonly string[] Fields =
    [
        "objectClass", "distinguishedName", "displayName", "name", "sAMAccountName", "description", "mail", "department", "title",
        "telephoneNumber", "physicalDeliveryOfficeName", "manager", "operatingSystem", "operatingSystemVersion", "dNSHostName",
        "userAccountControl", "msDS-User-Account-Control-Computed", "msDS-UserPasswordExpiryTimeComputed", "pwdLastSet",
        "lastLogonTimestamp", "accountExpires", "whenCreated", "groupType", "primaryGroupID", "objectSid",
    ];

    public static List<AdItem> List(AdKind kind) => Search(kind switch
    {
        AdKind.User => "(&(objectCategory=person)(objectClass=user))",
        AdKind.Group => "(objectCategory=group)",
        AdKind.Computer => "(objectCategory=computer)",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    });

    /// <summary>Grubun doğrudan üyeleri; bu grubu "birincil grup" olarak kullananlar da dahil (ör. Domain Users).</summary>
    public static List<AdItem> MembersOf(AdItem group)
    {
        var rid = Rid(group.Sid);
        return Search(rid is null ? $"(memberOf={Escape(group.Dn)})" : $"(|(memberOf={Escape(group.Dn)})(primaryGroupID={rid}))");
    }

    /// <summary>Kaydın doğrudan üye olduğu gruplar; birincil grup da dahil.</summary>
    public static List<AdItem> GroupsOf(AdItem item)
    {
        var direct = $"(member={Escape(item.Dn)})";
        if (item.PrimaryGroupId > 0 && item.Sid?.AccountDomainSid is { } dom)
        {
            var sid = new SecurityIdentifier($"{dom.Value}-{item.PrimaryGroupId}");
            var bytes = new byte[sid.BinaryLength];
            sid.GetBinaryForm(bytes, 0);
            direct = $"(|{direct}(objectSid={string.Concat(bytes.Select(b => $"\\{b:x2}"))}))";
        }
        return Search($"(&(objectCategory=group){direct})");
    }

    private static List<AdItem> Search(string filter)
    {
        const AuthenticationTypes auth = AuthenticationTypes.Secure | AuthenticationTypes.Signing | AuthenticationTypes.Sealing;
        using var rootDse = new DirectoryEntry("LDAP://RootDSE", null, null, auth);
        var nc = rootDse.Properties["defaultNamingContext"].Value as string
                 ?? throw new InvalidOperationException("Etki alanı bilgisi okunamadı.");
        using var root = new DirectoryEntry("LDAP://" + nc, null, null, auth);
        using var ds = new DirectorySearcher(root, filter, Fields, SearchScope.Subtree) { PageSize = 500, ReferralChasing = ReferralChasingOption.None };
        using var found = ds.FindAll();
        var list = new List<AdItem>();
        foreach (SearchResult r in found)
        {
            list.Add(Map(r));
            if (list.Count >= MaxRows) break;
        }
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return list;
    }

    private static AdItem Map(SearchResult r)
    {
        object? Raw(string f) => r.Properties[f] is { Count: > 0 } v ? v[0] : null;
        string S(string f) => Raw(f)?.ToString() ?? "";
        int I(string f) => Raw(f) is int i ? i : 0;
        DateTime? T(string f) => ToDate(Raw(f) as long?);

        var classes = r.Properties["objectClass"].Cast<object>().Select(o => o.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // computer sınıfı user'dan türer: önce o denetlenir
        var kind = classes.Contains("computer") ? AdKind.Computer : classes.Contains("group") ? AdKind.Group
            : classes.Contains("user") ? AdKind.User : AdKind.Other;
        int uac = I("userAccountControl"), computed = I("msDS-User-Account-Control-Computed"), gt = I("groupType");
        bool neverExpires = (uac & 0x10000) != 0;
        var display = S("displayName");
        return new AdItem
        {
            Kind = kind,
            Dn = S("distinguishedName"),
            Name = kind == AdKind.User && display.Length > 0 ? display : S("name"),
            Sam = S("sAMAccountName"),
            Description = S("description"),
            Mail = S("mail"),
            Department = S("department"),
            Title = S("title"),
            Phone = S("telephoneNumber"),
            Office = S("physicalDeliveryOfficeName"),
            Manager = CnOf(S("manager")),
            Os = S("operatingSystem"),
            OsVersion = S("operatingSystemVersion"),
            DnsName = S("dNSHostName"),
            Disabled = (uac & 0x2) != 0,
            Locked = (computed & 0x10) != 0,
            PasswordExpired = (computed & 0x800000) != 0,
            MustChangePassword = !neverExpires && Raw("pwdLastSet") is 0L,
            PasswordExpires = T("msDS-UserPasswordExpiryTimeComputed"),
            PasswordSet = T("pwdLastSet"),
            LastLogon = T("lastLogonTimestamp"),
            AccountExpires = T("accountExpires"),
            Created = Raw("whenCreated") is DateTime d ? DateTime.SpecifyKind(d, DateTimeKind.Utc).ToLocalTime() : null,
            SecurityGroup = (gt & unchecked((int)0x80000000)) != 0,
            GroupScope = (gt & 0x8) != 0 ? "Evrensel" : (gt & 0x4) != 0 ? "Etki alanı yerel" : "Genel",
            PrimaryGroupId = I("primaryGroupID"),
            Sid = Raw("objectSid") is byte[] sid ? new SecurityIdentifier(sid, 0) : null,
        };
    }

    /// <summary>AD tarihleri: 0 ve en büyük değer "yok / hiçbir zaman" demektir.</summary>
    internal static DateTime? ToDate(long? fileTime)
    {
        if (fileTime is not > 0 || fileTime == long.MaxValue) return null;
        try { return DateTime.FromFileTimeUtc(fileTime.Value).ToLocalTime(); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static string? Rid(SecurityIdentifier? sid) => sid?.Value[(sid.Value.LastIndexOf('-') + 1)..];

    /// <summary>LDAP süzgecine giren değerler için kaçış (RFC 4515).</summary>
    internal static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            sb.Append(c switch { '\\' => @"\5c", '*' => @"\2a", '(' => @"\28", ')' => @"\29", '\0' => @"\00", _ => c.ToString() });
        return sb.ToString();
    }

    /// <summary>"CN=Ad Soyad,OU=…" → "Ad Soyad" (kaçışlı virgül dahil).</summary>
    internal static string CnOf(string dn)
    {
        var m = CnRegex().Match(dn);
        return m.Success ? m.Groups[1].Value.Replace("\\", "") : dn;
    }

    /// <summary>Kaydın bulunduğu klasör: DN'in ilk parçası atılır.</summary>
    public static string ParentOf(string dn)
    {
        var m = CnRegex().Match(dn);
        return m.Success ? dn[m.Length..].TrimStart(',') : dn;
    }

    public static string Day(DateTime d) => d.ToString("dd.MM.yyyy", Format.Tr);

    public static string FriendlyError(Exception ex) => ex is COMException { ErrorCode: unchecked((int)0x8007203A) or unchecked((int)0x8007054B) }
        ? "Etki alanı denetleyicisine ulaşılamadı. Şirket ağına ya da VPN'e bağlı olduğunuzdan emin olun."
        : ex is COMException { ErrorCode: unchecked((int)0x8007052E) or unchecked((int)0x80072020) or unchecked((int)0x80070005) }
            ? "Bu Windows hesabıyla Active Directory okunamadı. Domain hesabıyla oturum açtığınızdan emin olun."
            : ex.Message;

    // ------------------------------------------------------------------ CSV

    /// <summary>Türkçe Excel'in doğrudan açtığı biçim: UTF-8 (BOM'lu), noktalı virgülle ayrılmış.</summary>
    public static void ExportCsv(string path, IEnumerable<AdItem> items)
    {
        var list = items.ToList();
        var kinds = list.Select(i => i.Kind).Distinct().ToList();
        bool user = kinds.Contains(AdKind.User), pc = kinds.Contains(AdKind.Computer), group = kinds.Contains(AdKind.Group);
        var cols = new List<(string Head, Func<AdItem, string> Get)> { ("Ad", i => i.Name), ("Tür", i => i.KindText), ("Hesap adı", i => i.Sam) };
        if (user) cols.AddRange([("E-posta", i => i.Mail), ("Departman", i => i.Department), ("Unvan", i => i.Title), ("Telefon", i => i.Phone), ("Ofis", i => i.Office), ("Yönetici", i => i.Manager)]);
        if (pc) cols.AddRange([("DNS adı", i => i.DnsName), ("İşletim sistemi", i => i.Os), ("Sürüm", i => i.OsVersion)]);
        if (group) cols.Add(("Grup türü", i => i.Kind == AdKind.Group ? i.GroupTypeText : ""));
        if (user || pc) cols.AddRange([("Durum", i => i.StatusText), ("Son oturum", i => D(i.LastLogon))]);
        if (user) cols.AddRange([("Parola bitişi", i => i.Kind == AdKind.User ? D(i.PasswordExpires) : ""), ("Hesap bitişi", i => D(i.AccountExpires))]);
        cols.AddRange([("Oluşturulma", i => D(i.Created)), ("Açıklama", i => i.Description), ("Konum", i => ParentOf(i.Dn))]);

        var sb = new StringBuilder().AppendJoin(';', cols.Select(c => Cell(c.Head))).Append("\r\n");
        foreach (var i in list) sb.AppendJoin(';', cols.Select(c => Cell(c.Get(i)))).Append("\r\n");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));

        static string D(DateTime? d) => d is { } v ? Day(v) : "";
    }

    internal static string Cell(string s)
    {
        // Excel'in formül sanacağı değerleri metne çevir; telefon numaraları (+90 …) olduğu gibi kalsın
        if (s.Length > 0 && "=+-@\t\r".Contains(s[0]) && !PhoneRegex().IsMatch(s)) s = "'" + s;
        return s.IndexOfAny([';', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    [GeneratedRegex(@"^[A-Za-z]+=((?:\\.|[^,\\])+)")] private static partial Regex CnRegex();
    [GeneratedRegex(@"^[+\-][\d\s()]+$")] private static partial Regex PhoneRegex();

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetGetJoinInformation(string? server, out nint name, out int status);
    [DllImport("netapi32.dll")] private static extern int NetApiBufferFree(nint buffer);
}
