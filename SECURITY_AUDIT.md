# Novera Scanner — Güvenlik Denetimi

**Denetim tarihi:** 2026-12-05  
**Kapsam:** Bu çalışma alanındaki kaynak kod, yapılandırma ve statik web dosyaları.  
**Test verisi:** Yalnızca yerel ve sentetik hesap, PIN, rapor ve Shopier siparişi.

## Yöntem ve sınırlar

- Kaynak kodu; kimlik doğrulama, ekip yetkileri, rapor erişimi, SQL, HTML/JavaScript çıktıları, webhook'lar, tarayıcı istemcisi, veri saklama, HTTP başlıkları ve dağıtım dosyaları yönünden incelendi.
- Sunucu yerelde derlendi; NuGet bağımlılıkları güvenlik taramasından geçirildi; geçici SQLite veritabanı ve yalnızca `127.0.0.1` üzerinde çalışan uygulamayla sentetik istekler denendi.
- `https://noverascanner.com` üzerinde istek veya tarama yapılmadı. Gerçek oyuncu verisi, üretim hesabı, Firestore veya gerçek Shopier/Discord olayı kullanılmadı. Üretim dağıtımı yapılmadı.
- Çalışma alanındaki üretim ortamı, ters proxy, Firestore IAM/şifreleme, disk yedekleri ve sertifika deposu bu yerel denetimden doğrulanamaz.

## Doğrulanan ve giderilen bulgular

### NS-01 — İstemci IP'si sahte `X-Forwarded-For` ile değiştirilebiliyordu

- **Risk:** Orta. Sahte adresle IP tabanlı PIN/widget limitleri aşılabilir ve tarama IP kayıtları yanıltılabilirdi.
- **Kanıt:** `server/NoveraServer/Program.cs:25,61-82,112-116,154`; `Dockerfile` içindeki tüm proxy'lere güvenen ortam değişkeni kaldırıldı.
- **Düzeltme:** İletilen başlıklar varsayılan olarak kapalı. Yalnızca `Novera:TrustedProxyIps` veya `Novera:TrustedProxyNetworks` içinde açıkça tanımlı proxy'lerden kabul ediliyor. Uygulama IP'sini işlenmiş bağlantı adresinden alıyor. Kurulum yönergesi `README.md:86` içinde güncellendi.
- **Test:** Yerel widget ve PIN isteklerinde her seferinde farklı sahte `X-Forwarded-For` gönderildi; limitler aynı istemci için 21. widget isteğinde ve 11. indirme isteğinde `429` verdi.

### NS-02 — Endpoint rate limiter yönlendirmeden önce çalışıyordu

- **Risk:** Orta. Endpoint'e bağlı limitler seçilemediğinde kötüye kullanımı azaltma kontrolleri uygulanmıyordu.
- **Kanıt:** `server/NoveraServer/Program.cs:443-452`.
- **Düzeltme:** Açık `UseRouting()` çağrısı rate limiter ve yetkilendirmeden önce alındı. Widget sorgusuna 20/dakika, PIN indirmeye 10/dakika; kullanıcıya bağlı lookup ve PIN oluşturma limitleri eklendi. `server/NoveraServer/Program.cs:127-145,1444,1525,1945,2001`.
- **Test:** Yerel sentetik denemede 20 widget isteği `401`, 21. istek `429`; 10 geçersiz PIN denemesi `404`, 11. deneme `429` döndürdü. İsteklerdeki sahte IP başlığı limiti sıfırlamadı.

### NS-03 — Ekip yönetimi/audit/oturum bilgisi uçlarında rol kontrolü eksikti

- **Risk:** Orta. Giriş yapmış staff/viewer hesapları doğrudan istekle ekip üyesi, audit ve oturum/abonelik bilgisine erişebilirdi.
- **Kanıt:** `server/NoveraServer/Program.cs:1596-1619,1796-1831`.
- **Düzeltme:** Sunucu tarafında `CanManage` (sahip veya super admin) kontrolü eklendi. UI'daki menü/gizleme tek başına yetki sayılmıyor.
- **Test:** İlgili uçlar yerel olarak oturumsuz çağrıldığında `401` döndürdü. Sahip olmayan rolüyle doğrulama kaynak kodu kontrolüyle yapıldı; yerel testte OAuth cookie üretip ikinci bir gerçek rol oturumu kurulmadı.

### NS-04 — Kullanılmamış PIN ömrü 24 saat varsayılanına sahipti

- **Risk:** Düşük-Orta. PIN'in tahmin edilme ve izinsiz kullanılma penceresi gereğinden uzundu.
- **Kanıt:** `server/NoveraServer/Support.cs:12-16`, `server/NoveraServer/appsettings.json:14`, oluşturma ve süre atama `server/NoveraServer/Program.cs:1510`.
- **Düzeltme:** İndirilmeyen PIN'lerin ömrü varsayılan 60 dakikaya çekildi. İndirilmiş taramanın çalışabilmesi için ayrı 24 saatlik çalışma penceresi korundu. PIN üretimi `RandomNumberGenerator.GetInt32` kullanıyor; PIN sahibi `owner_id` ile, tarama ise ayrı 256 bit token ile eşleniyor. `scans.pin_id` tekil olduğundan aynı PIN'e ikinci rapor kaydı eklenemiyor.
- **Test:** Geçici harness 100 PIN üretti; hepsi altı haneli sayı biçimindeydi. Sentetik raporun tekrarı yeni kayıt açmadı ve `already_received` döndürdü.

### NS-05 — İstek gövdesi ve widget sorgusu sınırları eksikti

- **Risk:** Orta. Büyük veya aşırı girdiler bellek/işlem kaynağı tüketebilirdi.
- **Kanıt:** `server/NoveraServer/Program.cs:85,443-452,1902-1945,2050-2065`.
- **Düzeltme:** Kestrel için 20 MB genel üst sınır ve endpoint metadata'sı üzerinden 4 KB–16 MB arası daha küçük limitler eklendi. Rapor gövdesi ayrıca 16 MB, Shopier webhook gövdesi 512 KB ile sınırlı. Widget tokenı 256, sorgusu 80 karakterle sınırlandı.
- **Test:** Sentetik 17 KB aktivasyon isteği endpoint'in 16 KB sınırında `413` aldı. Büyük rapor/webhook akışları ayrıca kaynak kodunda okuma sırasında sınırlandırılıyor.

### NS-06 — 30 günlük rapor saklama kuralı otomatik uygulanmıyordu

- **Risk:** Orta-Yüksek. Rapor ve HWID verisi açıklanan süreden uzun kalabilirdi.
- **Kanıt:** `server/NoveraServer/Db.cs:208-219,393-404`; `server/NoveraServer/Program.cs:2635-2655`; `server/NoveraServer/FirestoreMirror.cs:80-89`.
- **Düzeltme:** Başlangıçtan kısa süre sonra, sonra günlük çalışan temizleyici; 30 günden eski raporları ve süresi dolmuş kullanılmamış PIN'leri siliyor. SQLite tetikleyicisi bulut raporu silme kuyruğu oluşturuyor; Firestore rapor belgesi ve parçaları silinince kuyruk boşaltılıyor. Yerel JSON yedeği temizlikten sonra yeniden yazılıyor. Türkçe ve İngilizce gizlilik açıklaması 30 güne güncellendi.
- **Test:** Sentetik DB testinde 31 günlük rapor, PIN ve yedek içeriği silindi; 29 günlük rapor korundu; Firestore silme kuyruğu yerel modda boşaltıldı. Gerçek Firestore silme işlemi/erişim politikası üretimde denenmedi.

### NS-07 — İade edilmiş Shopier siparişi eski `paid` bildirimiyle tekrar ücretli duruma alınabiliyordu

- **Risk:** Yüksek. Henüz etkinleştirilmemiş bir sipariş için iade sonrası gelen imzalı eski bildirim abonelik aktivasyonuna izin verebilirdi.
- **Kanıt:** `server/NoveraServer/Program.cs:822-893,917-923`; imza denetimi `server/NoveraServer/ShopierActivation.cs:47-68`.
- **Düzeltme:** DB upsert'i, `refunded` durumunu daha sonraki `paid` bildirimiyle geri çevirmiyor. İmza çözümlemesi SHA-256 hex ve Base64 biçimlerini sabit zamanlı karşılaştırmayla doğruluyor.
- **Test:** Yerel sentetik hex imzalı `paid → refunded → paid` webhook dizisi `200/200/200` aldı; ardından aktivasyon isteği sipariş doğrulama hatasıyla `400` döndü. Gerçek ödeme sağlayıcı hesabı kullanılmadı.

## Açık kalan riskler ve doğrulanamayan kontroller

### NS-08 — İstemciden gelen raporun gerçekten tarama sonucu olduğu kanıtlanamıyor

- **Risk:** Yüksek. İstemci tokenına sahip biri tarayıcıyı çalıştırmadan rapor gövdesi üretebilir.
- **Kanıt:** İstemci tokenı `client/NoveraScanner/Core.cs:48,184-199` içinde rapor HMAC'inde kullanılıyor; sunucu aynı oturum tokenıyla gelen HMAC'i doğruluyor `server/NoveraServer/Program.cs:2060-2078`. Token, indirilmiş EXE'ye tarama oturumuna özel yapılandırma olarak ekleniyor (`server/NoveraServer/Program.cs:1988-1997`).
- **Düzeltme durumu:** Oturum tokenı, durum geçişi, tek rapor/oturum, 120/dakika istemci limiti ve tekrar isteğine idempotent yanıt replay'i sınırlar. Bunlar, oyuncunun kendi bilgisayarında kontrol edebildiği programın dürüstçe tarandığını ispatlamaz; bu tasarım sınırı bu yamayla kapatılamaz.
- **Test:** Yalnızca geçici sentetik PIN ve tokenla `{}` gövdesi için doğru HMAC üretildi; yerel API `200` kabul etti, tekrarında `already_received` verdi. Bu, gerçek rapor kanıtı olmadığını doğrular; gerçek oyuncu verisi kullanılmadı.
- **Gerekli mimari karar:** Güvenilir platform/uzak tasdik, istemcinin güvenilir bir donanım/OS ile bağlanması veya taramanın sunucuda yürütülmesi. Bunlar olmadan “sahte rapor kesin engellenir” denemez.

### NS-09 — Dağıtılan scanner EXE Authenticode ile imzalı değil

- **Risk:** Orta. İstemci dosyasının yayıncı kaynağı ve değiştirilmediği Windows tarafından doğrulanamıyor.
- **Kanıt:** `server/NoveraServer/client-bin/NoveraScanner.exe` için yerel `Get-AuthenticodeSignature` sonucu `NotSigned`; `README.md:88` sertifika ihtiyacını belirtiyor.
- **Düzeltme durumu:** İmzalama sertifikası ve güvenli özel anahtar bu çalışma alanında yok. Üretilmiş self-signed sertifika gerçek yayıncı güveni sağlamayacağından EXE/otomatik güncelleyici imzalanmadı.
- **Gerekli işlem:** Güvenilir kod imzalama sertifikasını CI/secret store'a bağlayıp yayınlanan EXE ve güncellemeleri imzalamak; dağıtımdan önce imza doğrulaması yapmak.

### NS-10 — SQLite veritabanı ve yerel JSON yedeği uygulama katmanında şifrelenmiyor

- **Risk:** Orta. Sunucu diski veya yedek dosyaları ele geçirilirse rapor ve HWID alanları okunabilir.
- **Kanıt:** `server/NoveraServer/Db.cs:23,150-184,379-391`; tarama raporu ve HWID SQLite'ta, JSON yedek de aynı veriyi yazıyor. Uygulama içi alan şifrelemesi yok.
- **Düzeltme durumu:** Güvenli biçimde kapatmak için üretim anahtarının saklanacağı KMS/secret store ve mevcut DB/yedekler için anahtar döndürme/migrasyon kararı gerekir. Bu yerel değişiklikte makineye gömülü sabit anahtar eklenmedi. Sunucu diski, yedek kasası ve Firestore erişim/at-rest ayarları üretimde doğrulanmalı.

### NS-11 — Lookup özelliği ham rapor yerine diğer ekiplerden türetilmiş sinyaller gösteriyor

- **Risk:** Orta düzey gizlilik riski; rapor IDOR'u değildir. Diğer ekiplerin ham raporu ve sunucu adı gönderilmiyor, ancak toplam eşleşme/karar sayıları, son görülme ve aynı HWID özetiyle ilişkili Discord/Steam kimlikleri oturum açmış başka ekiplere dönebiliyor.
- **Kanıt:** `server/NoveraServer/Program.cs:1283-1441`; panel bunu “Diğer ekiplerin kayıtları” diye sunuyor (`server/NoveraServer/wwwroot/panel/lookup.js`).
- **Düzeltme:** Gizlilik sayfasının Türkçe ve İngilizce “Kim görür?” bölümlerine bu paylaşım açıkça eklendi: `server/NoveraServer/wwwroot/site/privacy.html:88-99,132-145`.
- **Test:** Kaynak kodu ve UI metni incelendi. İki ayrı oturumla paylaşım/tenant testi yapılmadı; paylaşım alanları ürünün kasıtlı ortak Lookup davranışıdır. Ürün bu sinyalleri de ekipler arasında paylaşmamalıysa API'nin `shared`, `linked_discord` ve `linked_steam` alanları ayrıca kaldırılmalı.

### NS-12 — JavaScript minification yok; güvenlik açığı değildir

- **Risk:** Güvenlik riski olarak sınıflandırılmadı. İstemci kodunun okunabilir olması tek başına gizli anahtar sızıntısı değildir; minification/obfuscation gizli anahtar koruması veya F12 savunması değildir.
- **Kanıt:** Statik `.js` kaynakları okunabilir; üretim kaynak haritası (`.map`) çalışma alanında bulunmadı. Public asset'lerde Shopier, Discord botu, GA4 API veya VirusTotal sunucu anahtarı tespit edilmedi. Kalıcı backend anahtarları sunucu yapılandırmasında tutuluyor; tarama başına token istemciye gidiyor.
- **Düzeltme durumu:** Güvenlik amacıyla minification eklenmedi; repoda mevcut JavaScript build/minify pipeline'ı yok. Performans/dağıtım için istenirse ayrıca build adımı eklenebilir. Panelin F12/context-menu engeli kaldırıldı; `server/NoveraServer/wwwroot/panel/panel.js`.

### NS-13 — İşlem geçmişi tablosu PIN ve oyuncu kimliği içerebiliyor

- **Risk:** Düşük-Orta. Bu, uygulama hata loguna değil, ekip sahibinin görebildiği iş/audit geçmişine yazılıyor; PIN ve Discord kimliği ek bir veritabanı kaydı olarak tarama silindikten sonra da kalabilir.
- **Kanıt:** `server/NoveraServer/Program.cs:1515,1636`; ortak audit kaydı `server/NoveraServer/Program.cs:600`. Kayıtlar ekip kimliğine göre ayrılıyor ve `/api/team/audit` sahip rolü gerektiriyor (`server/NoveraServer/Program.cs:1614-1619`).
- **Düzeltme durumu:** Sunucu hata loglarında istek gövdesi, rapor, token veya API anahtarı yazıldığı doğrulanmadı. İş geçmişindeki mevcut PIN/Discord alanları, audit'in mevcut kullanımını bozma ve eski kayıtları silme riski nedeniyle otomatik değiştirilmedi. Bu alanlar gizli kimlik bilgisi değil ama kişisel/erişim bilgisi sayılır.
- **Gerekli karar:** Yeni audit kayıtlarından PIN/Discord ID'yi çıkarmak ve geçmiş için saklama süresi belirlemek; mevcut kayıtların toplu silinmesi veya anonimize edilmesi için ayrıca yedek/retention kararı gerekir.

## Diğer kontroller

- **IDOR/BOLA ve rapor erişimi:** `/api/scans/{pinId}` ekip sahibini doğruluyor; başka ekibin raporunda `404` dönüyor (`server/NoveraServer/Program.cs:1541-1578`). Yazma kararları da aynı ekip sınırını ve `CanOperate` rolünü kontrol ediyor. Bu endpointler için oturumsuz yerel test `401` verdi.
- **XSS/SQL injection:** Panel rapor ve kullanıcı girdileri HTML'e eklenirken `esc()` ile kaçırılıyor; kullanıcı adı gibi alanlarda `textContent` kullanılıyor. SQL değerleri parametreli. Statik kod incelemesinde doğrulanmış XSS/SQL injection bulunmadı.
- **SSRF/Discord webhook:** Webhook hedefi Discord webhook HTTPS host/path allow-list'iyle sınırlandırılmış; HTTP istemcisinde yönlendirme kapalı. Discord/Steam profil sorguları sabit sağlayıcı hostlarına gidiyor; üretim dışı SSRF isteği gönderilmedi.
- **Frontend ve yayın dosyaları:** CSP, `nosniff`, `Referrer-Policy`, `Permissions-Policy`, production HSTS ve güvenli auth cookie seçenekleri kodda mevcut (`server/NoveraServer/Program.cs:90-92,250-258`). CORS middleware/allow-origin yapılandırması yok. Statik dosyalar yalnızca açıkça seçilmiş `site`, `panel`, `shared` klasörlerinden sunuluyor (`server/NoveraServer/Program.cs:150-152,410-441`); appsettings ve backend kaynakları bu statik sağlayıcıların altında değil. `.map` dosyası bulunmadı.
- **Taramaya rıza ve kapsam:** İstemci tarama başlamadan önce kapsam metnini gösteriyor; reddetmek taramayı başlatmıyor. Metin dosya adı/yolu/hash, sistem izleri ve kabul edilirse tek ekran görüntüsünü açıklıyor (`client/NoveraScanner/MainWindow.xaml.cs:86-99,182-207`). Oturum tokenı tek başına rızanın veya tarama işleminin gerçekliğinin kanıtı değildir (NS-08).
- **Bağımlılıklar:** `dotnet list ... package --vulnerable --include-transitive` çalıştırıldı; kullanılan NuGet kaynaklarında bilinen açık paket bulunmadı.
- **Derleme:** .NET 10 sunucu derlemesi başarılı, 0 hata. Framework RouteHandler analyzer'ı bir `NullReferenceException` uyarısı verdi (`AD0001`); bu derlemeyi durdurmadı ve ayrıca incelenmesi gereken araç zinciri uyarısı olarak kaydedildi.

## Sonuç

Belirtilen web/API risklerinden yerelde doğrulanabilenler için düzeltmeler ve sentetik testler uygulandı. Rapor sahteciliğini kriptografik olarak önleme, Authenticode imzası ve saklama ortamı şifrelemesi üretim mimarisi/anahtarı gerektirdiği için açıkça çözülmemiştir. Üretim güvenliği veya üretimde 30 günlük bulut silme davranışı bu denetimle onaylanmış sayılmaz.
