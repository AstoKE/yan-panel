# Yan Panel

Windows 11 için yan monitörde duran sistem paneli. Bilgisayarın durumunu gösterir, sesleri ve sık kullandığın uygulamaları yönetir. Aynı arayüz tarayıcıda da açılır.

## Özellikler

- **Sistem:** işlemci, ekran kartı (NVIDIA), bellek, disk, ağ, gecikme ve en çok kaynak kullanan işlemler
- **Ses:** çalan müzik, giriş ve çıkış aygıtı seçimi, program başına ses düzeyi, tek tuşla mikrofon kapatma
- **Uygulamalar:** favorileri açma ve kapatma, seçilen dosyaları yönetici olarak açma
- **Günlük:** hava durumu, saatlik yağış tahmini, Google Takvim, sayaç ve yapılacaklar
- **Geliştirici:** Docker kapsayıcıları, Claude ve Codex kotası
- **Görünüm:** sürüklenerek dizilen kartlar, koyu ve açık tema, hep üstte duran mini mod

Bilgisayarda karşılığı olmayan kartlar kendiliğinden gizlenir.

## Gerekenler

- Windows 10 (2004) ya da üstü, 64 bit. Yalnızca Windows 11'de denendi.
- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) (derlemek için). Çalıştırmak için .NET 9 Desktop Runtime ve ASP.NET Core Runtime yeterlidir.
- WebView2 Runtime. Windows 11'de hazır gelir.

## Derleme

```powershell
dotnet publish -c Release -o cikti
.\cikti\YanPanel.exe
```

Panel açıkken tarayıcıdan da kullanılabilir: <http://127.0.0.1:4870>

## Komut satırı

| Seçenek | İşlevi |
| --- | --- |
| `--penceresiz` | Pencere açmadan yalnızca web arayüzünü çalıştırır |
| `--port 4895` | Yerel bağlantı noktasını değiştirir |
| `--veri "KLASÖR"` | Ayarları başka bir klasörde tutar |
| `--yonetici-dosya "DOSYA" --ad "AD"` | Yönetici olarak açılacak dosyayı favorilere ekler |

## İpuçları

- **İşlemci sıcaklığı:** Windows bunu sürücüsüz vermez. [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) içinde Options > Remote Web Server > Run seçilirse panel değeri oradan okur (port 8085).
- **Google Takvim:** Takvim ayarlarındaki "iCal biçimindeki gizli adres" panelin ayarlarına yapıştırılır. Bu adresi bilen herkes takvimi okuyabilir; kimseyle paylaşma.
- **Yönetici olarak açılan dosyalar:** Dosyayı sıradan programların değiştiremeyeceği bir klasörde tut, örneğin `C:\Program Files`.

## Gizlilik ve güvenlik

Ayarlar yalnızca `%LOCALAPPDATA%\YanPanel` klasöründe durur. Panel kullanım verisi toplamaz.

| Bağlantı | Ne için |
| --- | --- |
| `api.open-meteo.com`, `geocoding-api.open-meteo.com` | Hava durumu ve şehir araması |
| `1.1.1.1` | Gecikme ölçümü (ping) |
| `api.anthropic.com` | Claude kotası, yalnızca Claude Code kuruluysa |
| Eklediğin iCal adresi | Takvim, 10 dakikada bir |

- **Claude kotası**, Claude Code'un bu bilgisayardaki oturum anahtarını okur ve yalnızca `api.anthropic.com` adresine gönderir. Kullanılan adres belgelenmemiştir, haber verilmeden değişebilir. Kartı gizlersen okuma durur.
- **Codex kotası** bilgisayardaki Codex programına sorulur; anahtarına dokunulmaz.
- **Ağdan erişim** başlangıçta kapalıdır. Açılırsa bir anahtar ister, ama bağlantı şifresizdir (HTTP); yalnızca güvendiğin ağda kullan. Ağdan bağlananlar uygulama açıp kapatamaz ve ayarları değiştiremez.

## Kod düzeni

| Dosya | Görevi |
| --- | --- |
| `Program.cs` | Başlangıç ve komut satırı |
| `PanelForm.cs` | Pencere, bildirim alanı simgesi, mini mod |
| `Hub.cs` | Ölçümleri toplar, saniyede bir anlık durum üretir |
| `Web.cs` | Yerel web sunucusu ve API |
| `Native.cs` | Windows ve NVIDIA çağrıları |
| `Media.cs`, `Apps.cs`, `Quota.cs`, `Agenda.cs`, `Timer.cs` | Ses, uygulamalar, kotalar, takvim, sayaç |
| `Settings.cs` | Ayarların saklanması |
| `web/` | Arayüz (HTML, CSS, JavaScript) |

Bu proje Anthropic, OpenAI ya da Google ile bağlantılı değildir.
