# PromptLab

Prompt Lab, aynı prompt’u OpenRouter API üzerinden iki farklı yapay zekâ modeline aynı anda gönderip yanıtlarını yan yana kıyaslayan bir ASP.NET Core MVC web uygulamasıdır.

Modellerin ürettiği yanıtları akış halinde gösterirken arka planda gecikme süresi, token sayısı, üretim hızı ve maliyeti hesaplar. Model adlarının gizlendiği kör test modu sayesinde kullanıcının yaptığı oylamalarla modellere Elo puanı verir, ortalama metrikleri sıralama sayfasında toplar ve geçmiş aramaları saklar.

## Özellikler

- **Hesap ve API anahtarı:** Kullanıcı kayıt olur, OpenRouter API anahtarını sisteme kaydeder. Anahtar veritabanında şifrelenmiş (ASP.NET Core DataProtection) olarak saklanır ve geçerliliği OpenRouter üzerinden kontrol edilir.
- **Sohbet (Normal Mod):** Aktif modellerden biri seçilerek çok turlu sohbet yapılır; system prompt, temperature ve max tokens ayarlanabilir. Sohbetler "Sohbetlerim" altında saklanır.
- **Karşılaştırma (Battle Mode):** Aynı prompt iki modele aynı anda gönderilir, cevaplar yan yana gösterilir. Her cevap için latency, input/output tokens, üretim hızı ve cost hesaplanır.
- **Kör Mod + Elo:** Model adları gizlenerek karşılaştırma yapılır; kullanıcının oyu (A, B, berabere) ile modellerin Elo puanı güncellenir.
- **Kralın Tepesi Turnuvası:** Seçilen (veya rastgele belirlenen) modeller sırayla mevcut krala meydan okur; kazanan tahtta kalır, sonda şampiyon belirlenir. Cevap veremeyen model hükmen elenir.
- **Canlı akış (SSE) ve durdurma:** Model cevapları token token canlı akar; kullanıcı üretimi istediği anda durdurabilir, durdurulan cevap o haliyle kaydedilir.
- **Sıralama (Leaderboard):** Modeller Elo puanına göre sıralanır; kazanma oranı, maç sayısı, ortalama latency ve cost tablo ve grafiklerle gösterilir.
- **Admin model senkronizasyonu:** Admin, OpenRouter model kataloğunu tek tıkla senkronize eder; yalnızca metin üreten modeller eklenir, modeller aktif/pasif yapılıp düzenlenebilir.

## Teknolojiler

- C#
- .NET
- PostgreSQL
- Docker/PgAdmin
- OpenRouter

## Kurulum

### Ön Gereksinimler

- .NET 10.0 SDK
- PostgreSQL / Docker

### Adımlar

#### Projeyi Yerel Ortamda Çalıştırma

Projeyi klonlayın:
```bash
git clone https://github.com/M4Sherman414/PromptLab/ -b main
cd PromptLab/
```

Projenin NuGet paketlerini indirmek ve Entity Framework Core araçlarını yüklemek için şu komutları çalıştırın:
```bash
dotnet restore
dotnet build # Projenin 1 kez olsun derlenmiş olması için gerekli.
dotnet tool install --global dotnet-ef
```

DB şifresini ve kullanıcı adını kendinize göre değiştirmek için:
```bash
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "yeni_deger"
```

Örnek bir PostgreSQL bağlantı dizesi (yerelde Docker ile çalışan PostgreSQL için):
```bash
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=localhost;Port=5432;Database=promptlab;Username=postgres;Password=postgres"
```

İlgili DB yi oluşturmak veya güncellemek için:
```bash
dotnet ef database update
```

Projeyi çalıştırıp denemek için:
```bash
dotnet build # hata var mı görmek için kullanılabilir.(optional)
dotnet run
```

#### Admin Hesabı Oluşturmak için

Admin bilgileri her üyenin kendi bilgisayarında user-secrets'a kaydedilir. Verilen komutla admin bilgilerinizi kaydedin:

```bash
dotnet user-secrets set "AdminUser:Email" "admin@promptlab.local"
dotnet user-secrets set "AdminUser:Password" "kendi-sifreniz"
```

Şifre Identity'nin kurallarına uymalı: en az 8 karakter, büyük harf, küçük harf, rakam ve özel karakter. Uymazsa seed hata verir ve hatanın açıklaması terminalde görünür.

#### Sunucu / Docker Deploy: DataProtection Anahtarları

Kullanıcıların OpenRouter API anahtarları DataProtection ile şifrelenir. Şifreleme anahtarları varsayılan olarak çalışan makinenin profil klasöründe tutulur; Docker konteyneri yeniden oluşturulduğunda bu klasör silinir ve **kayıtlı tüm API anahtarları çözülemez hale gelir**.

Bunu önlemek için `DataProtection:KeysPath` ayarına kalıcı bir klasör verin (lokalde boş bırakılırsa varsayılan davranış korunur):

```bash
# Ortam değişkeni olarak (Docker / sunucu)
DataProtection__KeysPath=/app/dp-keys

# Docker'da bu klasörü bir volume'e bağlayın
docker run -v promptlab-dp-keys:/app/dp-keys -e DataProtection__KeysPath=/app/dp-keys ...
```

Birden fazla sunucu/konteyner aynı veritabanını kullanıyorsa hepsi aynı anahtar klasörünü paylaşmalıdır.

#### Swagger Adresi

Swagger yalnızca Development ortamında açıktır:

```bash
http://localhost:PORT/swagger
```

#### OpenRouter API_KEY Kullanımı

- Öncelikle https://www.openrouter.ai adresinden bir kullanıcı hesabı açmalısınız

- Ardından API_KEY inizi sisteme kaydetmelisiniz.

- Sonrasında free veya ücretli yapayzekaları tercihinize göre kullanabilir karşılaştırabilirsiniz.