# Wingry yol haritası: istenen özellikler

Kaynak: [todo.txt](todo.txt) (sistemcinin istekleri). Araştırma tarihi: 12 Aralık 2026.

## Özet

Hepsi yapılabilir. Ama ikisi (uzaktan kurulum ve yönetim paneli) Wingry'yi tek bilgisayarlık bir
masaüstü uygulamasından **ajan + sunucu** mimarisine (RMM; PDQ ve Intune'un yaptığı şey) taşıyor.
Asıl iş yükü bu ikisinde.

**Sistemciye ilk soru:** Şirkette Intune, PDQ, Action1 gibi bir araç zaten kullanılıyor mu?
Kullanılıyorsa paneli sıfırdan yazmak yerine Wingry'yi onlara bağlamak çok daha ucuz olur.

## Özellikler

| # | Özellik | Yapılabilir mi | Zorluk | Durum |
|---|---|---|---|---|
| 1 | Active Directory: grupları ve hesapları çekme | Evet | Düşük | **Yapıldı** (salt okunur sayfa) |
| 2 | Uzaktan uygulama kurma | Evet | Orta–yüksek | Yok |
| 3 | Uygulama güncellemeye istisna ekleme | Evet | Düşük | **Yapıldı** (`winget pin`; merkezden dağıtım madde 4) |
| 4 | Yönetim paneli (istatistik, kullanıcı detayı, uzaktan işlem) | Evet | **En yüksek** | Yok |
| 5 | PatchMyPC, PDQ, O&O ShutUp özellikleri | Kısmen | Değişken | Kısmen var |

### 1. Active Directory

- .NET 10'da Windows'ta `System.DirectoryServices.AccountManagement` (gruplar, kullanıcılar, üyelikler)
  ve `System.DirectoryServices` (ham LDAP sorguları) kullanılır.
- Bilgisayarın domain'e katılmış olması ya da bir domain hesabıyla bağlanılması gerekir.
- Şirket Entra ID (Azure AD) de kullanıyorsa bulut tarafı Microsoft Graph ile çekilir.
- Bu sorgular salt okunur. AD'ye yazma (hesap açma vb.) ayrı bir yetki konusudur, kapsam dışında tutulmalı.

### 2. Uzaktan uygulama kurma

İki yol var:

- **Ajansız (PDQ modeli):** Yönetici makinesinden WinRM (`Invoke-Command`) ya da PsExec benzeri bir
  servisle hedef PC'de komut çalıştırılır. Gerekenler: domain admin yetkisi, GPO ile açılmış WinRM ve
  güvenlik duvarı kuralları. Sunucu gerektirmez, pilot için en hızlı yol budur.
- **Ajanlı:** Her PC'de SYSTEM olarak çalışan bir Windows servisi, merkezden iş çeker.
  Yönetim paneliyle (madde 4) birlikte gelir.

**Kritik kısıt:** winget komut satırı (`winget.exe`) SYSTEM hesabında resmi olarak desteklenmiyor.
Uzaktan veya servis içinden kurulum için:
- PowerShell 7'de `-MTA` ile **Microsoft.WinGet.Client** modülü kullanılmalı,
- kurulumlar `--scope machine` ile yapılmalı (yoksa SYSTEM'in kendi profiline kurulur),
- kullanıcı kapsamlı paketler için oturum açmış kullanıcı adına çalıştırma gerekir.

WinRM üzerinden davranış belgelenmemiş. **İlk iş bunu gerçek bir makinede denemek.**

### 3. Güncellemeye istisna

- Wingry'de "belirli güncellemeleri yok say" zaten var (yerel ayar).
- winget'in kendi `winget pin` özelliğine bağlanırsa istisnayı winget de tanır.
- İstisnaları merkezden dağıtmak (ör. "muhasebede X'in sürümü sabit kalsın") madde 4'e bağlı.

### 4. Yönetim paneli

Gerekenler:
- **Ajan:** Her PC'de servis. Envanter (donanım, kurulu uygulamalar, güncellemeler, oturum açan kullanıcı)
  gönderir, merkezden gelen işleri (kurulum, güncelleme, ince ayar) çalıştırır.
- **Sunucu:** ASP.NET Core API + veritabanı (PostgreSQL veya SQL Server).
- **Web arayüzü:** Bilgisayar ve kullanıcı listesi, detaylar, istatistikler, toplu işlem.
- **Güvenlik (şart):** AD ile oturum açma, rol bazlı yetki, TLS, ajan kimlik doğrulaması, komut imzalama,
  işlem kaydı (audit log). Uzaktan komut çalıştıran bir sistem saldırganlar için en değerli hedeftir.

Tek başına ayrı bir ürün kadar iş. Hazır açık kaynak alternatifler de var (Tactical RMM, MeshCentral),
bunlar karşılaştırma için bakılmaya değer.

### 5. PatchMyPC, PDQ, O&O ShutUp

- **O&O ShutUp10++:** Büyük ölçüde zaten var (Win11Debloat tabanlı İnce Ayarlar sayfaları).
  **Yapıldı:** O&O 3.8 listesiyle karşılaştırıldı, 7 yeni anahtar eklendi, Defender örnek gönderimi telemetriden ayrıldı.
  Bilerek alınmayanlar: SmartScreen, Defender bulut koruması ve Windows Update'i kapatma gibi güvenliği düşüren ayarlar;
  Dosya Gezgini yapay zekâ eylemleri ve kilit ekranı pencere öğeleri (Microsoft kaynaklarıyla doğrulanamadı).
- **PDQ (Deploy + Inventory):** Madde 2 ve 4'ün aynısı.
- **PatchMyPC:** Farkı, winget deposunda olmayan uygulamaları da güncellemesi. Bunun için Wingry'nin
  kendi kataloğu (indirme adresi, sessiz kurulum parametresi, sürüm tespiti) gerekir. Bakımı sürekli emek ister.

## Kalan işler (22 Aralık 2026)

**1.1.0 yayınlanmadan önce denenecekler** (kod `surum-1.1.0` dalında, sürüm henüz yayınlanmadı):

- [ ] Yeni ince ayar anahtarlarını yönetici onayıyla uygula, sayfayı yenile, geri al. Özellikle Office ve Outlook:
      kullanıcı ilkeleri artık yetkili süreçte, SID ile yazılıyor. Bing, Recall, Copilot ve Click to Do da bundan etkilendi.
- [ ] Aynı denemeyi yönetici olmayan bir hesapta, UAC'yi başka bir yönetici hesabıyla onaylayarak yap.
- [ ] Yeni anahtarların sayfalardaki görünümüne bak (Gizlilik, Yapay zekâ, Başlat menüsü ve arama, Diğer).
- [ ] AD sayfası: arama kutusu, CSV kaydetme penceresi, ağ yokken hata iletisi, domain'e üye olmayan bilgisayar.
- [ ] Güncelleme istisnaları: ana sürüme sabitlenmiş bir uygulamayı gerçekten güncelle.
- [ ] Bellek: açık kalan Wingry'nin ~550 MB kullandığı görüldü; sürüyorsa nedenini bul.
- [ ] Sonra: commit'ten sonra `build.ps1` ile yeniden derle, `master` ile birleştir, sürümü yayınla.

**Sonraki büyük iş:** uzaktan kurulum pilotu. Gerekenler: WinRM açık bir test bilgisayarı, yönetici hesabı ve
şirkette Intune, PDQ ya da Action1 kullanılıp kullanılmadığı bilgisi.

## Önerilen sıra

1. ~~**AD entegrasyonu**~~ Yapıldı.
2. ~~**Güncelleme istisnaları**~~ Yapıldı.
3. **Ajansız uzaktan kurulum pilotu:** Birkaç test PC'si, WinRM + Microsoft.WinGet.Client.
4. **Ajan + sunucu + panel:** Pilot başarılıysa ve hazır bir araç kullanılmıyorsa.
5. **PatchMyPC tarzı katalog:** En son, ihtiyaç varsa.

## Geliştirme ortamı (Mac, Apple M5, 16 GB RAM)

WinUI 3 macOS'ta **ne derlenir ne çalışır**, Windows şart.

| Seçenek | Not |
|---|---|
| **Parallels Desktop** + Windows 11 ARM | Microsoft'un Apple Silicon için onayladığı tek çözüm. Ücretli. Önerilen. |
| **VMware Fusion Pro** + Windows 11 ARM | Ücretsiz. |
| **UTM** + Windows 11 ARM | Ücretsiz, açık kaynak, daha yavaş. |
| **Windows App** (uzak masaüstü) | Mac'te kurulu. İş yerindeki bir Windows makineye bağlanılır. Gerçek domain'de AD testi için en kolay yol. |
| **GitHub Actions** (Windows runner) | Sadece derleme ve exe üretimi; uygulamayı çalıştırmaz. |

- Proje `win-arm64` hedefini zaten destekliyor; Windows 11 ARM sanal makinede yerel çalışır.
- Sanal makineye .NET 10 SDK + Visual Studio 2026 (veya VS Code) kurulur.
- **AD ve uzaktan kurulum testleri için domain gerekiyor.** 16 GB RAM'de bir Windows Server deneme
  domain'i ile bir istemci sanal makinesini aynı anda çalıştırmak zor. Sistemciden test için bir
  sanal makine veya test OU'su istemek mantıklı.

### Docker?

- **Wingry (WinUI 3) için: hayır.** Mac'teki Docker sadece Linux container çalıştırır; Windows
  container'ları Windows ana makine ister. Windows container'larında masaüstü arayüzü de yoktur,
  yani Windows'ta bile WinUI uygulaması container'da çalışmaz.
- Docker içinde QEMU ile tam Windows çalıştıran projeler (ör. dockur/windows) var, ama bu container
  kılığında bir sanal makinedir: Apple Silicon'da KVM yok, Parallels/UTM'den yavaş ve zahmetli.
- **Panel tarafı için: evet.** Madde 4'teki sunucu (ASP.NET Core) ve veritabanı Linux container'larında
  Mac'te rahatça geliştirilir. Ajan ve masaüstü uygulaması ise yine Windows sanal makinede.

## Kaynaklar

- [WinGet sorun giderme: SYSTEM bağlamı](https://learn.microsoft.com/en-us/windows/package-manager/winget/troubleshooting)
- [winget-cli #3049: Microsoft.WinGet.Client ile SYSTEM'de çalıştırma](https://github.com/microsoft/winget-cli/issues/3049)
- [WinGet kullanıcı ve sistem kapsamı](https://learn.microsoft.com/en-us/answers/questions/5936525/winget-user-vs-system-scopes)
- [WinGet ile uzaktan erişim](https://learn.microsoft.com/en-us/answers/questions/1441994/winget-with-remote-access)
- [Parallels: Microsoft onaylı Windows 11 ARM](https://www.parallels.com/products/desktop/microsoft-authorized-solution-windows-11-arm/)
- [Parallels vs VMware Fusion](https://www.parallels.com/hk/pd/fusion-compete/)
- [M5'te Parallels sorunu (Microsoft Q&A)](https://learn.microsoft.com/en-us/answers/a/12833083)
- [WinUI 3 macOS'ta derlenemez](https://learn.microsoft.com/en-us/answers/questions/1335698/should-it-be-possible-to-build-a-windows-maui-app)
