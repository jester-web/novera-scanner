using System.Collections.Generic;

namespace NoxScanner
{
    /// <summary>UI text. English is the key; Turkish is used when the server owner picked Turkish in the panel.</summary>
    internal static class Strings
    {
        public static string Lang = "en";

        private static readonly Dictionary<string, string> Tr = new Dictionary<string, string>
        {
            ["Enter your PIN"] = "PIN'ini gir",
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
            ["Only download this tool from noxscanner.com — other sources cannot be trusted."] = "Bu aracı yalnızca noxscanner.com'dan indir — başka kaynaklara güvenilemez.",
            ["Something went wrong"] = "Bir şeyler ters gitti",
            ["The scanner hit an unexpected error. Close it and run it again."] = "Tarayıcı beklenmedik bir hatayla karşılaştı. Kapatıp yeniden çalıştır.",
            ["Invalid download"] = "Geçersiz indirme",
            ["This scanner wasn't downloaded correctly. Download it again from noxscanner.com with the PIN your server administrator gave you."] =
                "Bu tarayıcı doğru indirilmemiş. Sunucu yöneticinin verdiği PIN ile noxscanner.com'dan yeniden indir.",
            ["Scan already completed"] = "Tarama zaten tamamlandı",
            ["This PIN has already been used. Ask your server administrator for a new one."] = "Bu PIN daha önce kullanılmış. Sunucu yöneticinden yeni bir PIN iste.",
            ["PIN expired"] = "PIN'in süresi doldu",
            ["This PIN is no longer valid. Ask your server administrator for a new one."] = "Bu PIN artık geçerli değil. Sunucu yöneticinden yeni bir PIN iste.",
            ["Can't reach the server"] = "Sunucuya ulaşılamıyor",
            ["Check your internet connection and try again."] = "İnternet bağlantını kontrol edip tekrar dene.",
            ["Session expired"] = "Oturum sona erdi",
            ["This scan session is no longer valid. Ask your server administrator for a new PIN."] = "Bu tarama oturumu artık geçerli değil. Sunucu yöneticinden yeni bir PIN iste.",
            ["Couldn't send results"] = "Sonuçlar gönderilemedi",
        };

        public static string T(string en) => Lang == "tr" && Tr.TryGetValue(en, out var s) ? s : en;

        /// <summary>Turkish version regardless of the player's language (the admin panel is Turkish).</summary>
        public static string ForPanel(string en) => Tr.TryGetValue(en ?? "", out var s) ? s : en;
    }
}
