using System.Collections.Generic;

namespace NoveraScanner
{
    /// <summary>UI text. English is the key; Turkish is used when the server owner picked Turkish in the panel.</summary>
    internal static class Strings
    {
        public static string Lang = "en";

        private static readonly Dictionary<string, string> Tr = new Dictionary<string, string>
        {
            ["Enter your PIN"] = "PIN'ini gir",
            ["Terms of the scan"] = "Tarama koşulları",
            ["Review these terms before the scan starts."] = "Tarama başlamadan önce aşağıdaki koşulları incele.",
            ["Accept"] = "Kabul et",
            ["Decline"] = "Reddet",
            ["No scan was started because you declined the terms."] = "Koşulları reddettiğin için tarama başlatılmadı.",
            ["What the scan collects"] = "Taramanın topladığı veriler",
            ["The report includes technical Windows and FiveM scan results, process names and paths, selected file names, paths and hashes, and system traces. Some selected files are read locally to calculate a hash; file contents are not uploaded as files."] = "Rapor; teknik Windows ve FiveM tarama sonuçlarını, işlem ad ve yollarını, seçili dosya adları/yolları ve özetlerini, sistem izlerini içerir. Bazı seçili dosyalar özet hesaplamak için bilgisayarda okunur; dosyalar içerikleriyle birlikte sunucuya yüklenmez.",
            ["If you accept, one JPEG screenshot of your primary display is captured around 20% scan progress while the scanner window remains visible. The image may also include other private content visible on your screen."] = "Kabul edersen tarama yaklaşık %20 ilerlediğinde, tarayıcı penceresi görünür durumdayken ana ekranından tek bir JPEG görüntü alınır. Görüntüde ekranda görünen başka özel bilgiler de yer alabilir.",
            ["The scan may show the Discord profile attached to this PIN and public Steam profile details for Steam IDs found by the scanner. Passwords, Discord or Steam session tokens, messages, keystrokes, camera and microphone data are not collected."] = "Tarama bu PIN'e bağlı Discord profilini ve tarayıcının bulduğu Steam kimliklerine ait herkese açık profil bilgilerini gösterebilir. Parolalar, Discord veya Steam oturum token'ları, mesajlar, tuş vuruşları, kamera ve mikrofon verisi toplanmaz.",
            ["The report, including an accepted screenshot, is sent to the server team that issued this PIN and is automatically deleted after 30 days. The team may delete it sooner. Declining stops the scan and sends no scan report."] = "Kabul edilen görüntü dâhil rapor, bu PIN'i oluşturan sunucu ekibine gönderilir ve 30 gün sonra otomatik olarak silinir. Ekip raporu daha önce de silebilir. Reddetmen taramayı durdurur ve tarama raporu gönderilmez.",
            ["6 digits, from your server administrator"] = "6 haneli, sunucu yöneticinden",
            ["Start Scan"] = "Taramayı başlat",
            ["Analyzing your system"] = "Sistem analiz ediliyor",
            ["Preparing scanner…"] = "Tarayıcı hazırlanıyor…",
            ["Collecting system information…"] = "Sistem bilgisi toplanıyor…",
            ["Scanning running processes…"] = "Çalışan işlemler taranıyor…",
            ["Scanning process memory traces…"] = "Bellek izleri taranıyor…",
            ["Hashing files…"] = "Dosya özetleri alınıyor…",
            ["Inspecting registry…"] = "Kayıt defteri inceleniyor…",
            ["Reading forensic artifacts…"] = "Adli kayıtlar okunuyor…",
            ["Analyzing API usage…"] = "API kullanımı analiz ediliyor…",
            ["Done"] = "Tamamlandı",
            ["Finalizing report…"] = "Rapor gönderiliyor…",
            ["Scan complete"] = "Tarama tamamlandı",
            ["You may now close this window."] = "Bu pencereyi kapatabilirsin.",
            ["Try again"] = "Tekrar dene",
            ["Only download this tool from noverascanner.com — other sources cannot be trusted."] = "Bu aracı yalnızca noverascanner.com'dan indir — başka kaynaklara güvenilemez.",
            ["Something went wrong"] = "Bir şeyler ters gitti",
            ["The scanner hit an unexpected error. Close it and run it again."] = "Tarayıcı beklenmedik bir hatayla karşılaştı. Kapatıp yeniden çalıştır.",
            ["Invalid download"] = "Geçersiz indirme",
            ["This scanner wasn't downloaded correctly. Download it again from noverascanner.com with the PIN your server administrator gave you."] =
                "Bu tarayıcı doğru indirilmemiş. Sunucu yöneticinin verdiği PIN ile noverascanner.com'dan yeniden indir.",
            ["Scan already completed"] = "Tarama zaten tamamlandı",
            ["This PIN has already been used. Ask your server administrator for a new one."] = "Bu PIN daha önce kullanılmış. Sunucu yöneticinden yeni bir PIN iste.",
            ["Scan already running"] = "Tarama zaten çalışıyor",
            ["A scan is already running for this PIN. Check the panel before opening another copy."] = "Bu PIN ile bir tarama zaten çalışıyor. EXE'yi tekrar açmadan önce panelden durumu kontrol et.",
            ["Invalid scan session"] = "Geçersiz tarama oturumu",
            ["This scanner link is no longer valid. Download the scanner again with a fresh PIN."] = "Bu scanner bağlantısı artık geçerli değil. Yeni PIN ile aracı tekrar indir.",
            ["PIN expired"] = "PIN'in süresi doldu",
            ["This PIN is no longer valid. Ask your server administrator for a new one."] = "Bu PIN artık geçerli değil. Sunucu yöneticinden yeni bir PIN iste.",
            ["Can't reach the server"] = "Sunucuya ulaşılamıyor",
            ["Check your internet connection and try again."] = "İnternet bağlantını kontrol edip tekrar dene.",
            ["Session expired"] = "Oturum sona erdi",
            ["This scan session is no longer valid. Ask your server administrator for a new PIN."] = "Bu tarama oturumu artık geçerli değil. Sunucu yöneticinden yeni bir PIN iste.",
            ["Report verification failed"] = "Rapor doğrulanamadı",
            ["The report could not be verified. Download a fresh scanner and try again."] = "Rapor doğrulanamadı. Aracı yeni PIN ile tekrar indirip dene.",
            ["Scan state changed"] = "Tarama durumu değişti",
            ["The server no longer sees this PIN as an active scan. Check the panel for a saved report."] = "Sunucu bu PIN'i artık etkin tarama olarak görmüyor. Raporun kaydedilip kaydedilmediğini panelden kontrol et.",
            ["The scan report was already received. Open the panel to view the result."] = "Tarama raporu zaten alındı. Sonucu panelden görüntüle.",
            ["The server rejected this report. Ask your administrator to check the panel and server logs."] = "Sunucu raporu kabul etmedi. Paneli ve sunucu kayıtlarını kontrol etmesi için yöneticine haber ver.",
            ["Couldn't complete scan"] = "Tarama tamamlanamadı",
            ["This scan session expired before the report arrived. Ask your server administrator for a new PIN."] = "Rapor ulaşmadan tarama oturumunun süresi doldu. Sunucu yöneticinden yeni PIN iste.",
            ["Couldn't send results"] = "Sonuçlar gönderilemedi",
        };

        public static string T(string en) => Lang == "tr" && Tr.TryGetValue(en, out var s) ? s : en;

        /// <summary>Turkish version regardless of the player's language (the admin panel is Turkish).</summary>
        public static string ForPanel(string en) => Tr.TryGetValue(en ?? "", out var s) ? s : en;
    }
}
