# ChillBar

**ChillBar**, Windows 10 & 11 için **C# / .NET 8 WPF** ile sıfırdan geliştirilmiş, hafif, yerel (native) ve akıcı bir **Dynamic Island** müzik kapsülüdür.

Electron veya arka planda sürekli PowerShell çalıştıran çözümlerin aksine doğrudan **Windows WinRT SMTC** ve **Core Audio (WASAPI)** API'lerine bağlanır — boşta neredeyse **%0 CPU** ve düşük RAM kullanımıyla çalışır.

---

## Özellikler

- **Spotify & YouTube / YouTube Music Desteği:** Tarayıcı (Chrome, Edge, Opera, Firefox, Brave) ve masaüstü uygulamalarındaki (Spotify, VLC, Apple Music) medyayı otomatik yakalar.
- **Canlı Çoklu Kaynak Seçici:** Aynı anda hem Spotify hem YouTube açıksa kapsül içinden tek tıkla (`⇄ Değiştir`) geçiş yapabilir veya belirli bir uygulamaya kilitleyebilirsin.
- **8 Yönlü Ekrana Yapıştırma & Manyetik Snap:** Üst/Alt/Sol/Sağ kenarlara ve köşelere sürükle-bırak ile yapışır; **Kapsül (Pill)** ve **Kenara Yapışık (Attached)** modlarını destekler.
- **Ekran Kenarına Gizlenme (Edge-Tucking):** Tek tıkla `16×54` ince bir renkli kulakçığa dönüşüp ekran kenarına saklanır; fareyle üzerine gelince geri açılır.
- **Uygulama Bazlı Ses Kontrolü (Fare Tekerleği):** Kapsülün üzerinde fare tekerleğini çevirince Windows genel sesini değiştirmeden yalnızca çalan uygulamanın sesini ±%5 ayarlar.
- **Canlı Senkronize Şarkı Sözleri:** Ücretsiz LRCLIB API üzerinden 3 satırlık senkronize şarkı sözleri (hesap/API anahtarı gerekmez).
- **4 Arka Plan Teması & Opaklık:** Bulanık Albüm Kapağı, Dinamik Renk Gradyanı, Cam Efekti (Frosted Glass) ve Saf Siyah (OLED).
- **İlerleme Çubuğu Stilleri & Zaman Baloncuğu:** Çizgi (Line), Kalın (Thick) ve hareketli Dalga (Wave) stilleri + sararken anlık zaman baloncuğu.
- **Tam Ekran / Oyun Modu & Kayıt Gizliliği:** Tam ekran oyun/video açıldığında otomatik gizlenir; isteğe bağlı olarak ekran görüntüsü ve OBS kayıtlarından gizlenebilir (`WDA_EXCLUDEFROMCAPTURE`).

---

## Kurulum & Derleme

### Gereksinimler
- Windows 10 (19041+) veya Windows 11 (x64)
- [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)

### Kaynaktan Derleme & Release Paketi Oluşturma
```powershell
.\scripts\build-release.ps1
```
Çıktılar `release/` klasöründe oluşturulur:
- `release/ChillBar-v1.0.0-win-x64.zip`
- `release/SHA256SUMS.txt`

### Dijital İmzalama (Code Signing)
Üretim dağıtımı için `scripts/sign-release.ps1` betiğini kendi PFX sertifikanız veya **Microsoft Trusted Signing** yapılandırmanızla çalıştırabilirsiniz.

---

## Lisans
Bu proje [MIT Lisansı](LICENSE) ile lisanslanmıştır.
