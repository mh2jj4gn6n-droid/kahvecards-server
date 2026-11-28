# Kahve Cards — online sunucu

Batak, Eşli İhale ve King için yetkili (kuralları sunucu uygular) WebSocket sunucusu. Oyun kuralları Unity oyunuyla
ortak kaynak koddan (`Assets/_Game/Scripts/Core`) derlenir. Her oyuncu yalnızca kendi elini görür; boş koltuklara ve
süresi dolan/kopan oyuncuların yerine bot oynar.

## Kurulum (Hetzner, Ubuntu)
```
curl -fsSL https://raw.githubusercontent.com/mh2jj4gn6n-droid/kahvecards-server/main/kur.sh | bash
```
Aynı komut güncelleme için de kullanılır. Kurulum sırasında uçtan uca test çalışır; geçmezse yeni sürüm başlatılmaz.

- Sağlık: `https://<ip-tireli>.sslip.io/health`
- Oyun: `wss://<ip-tireli>.sslip.io/ws`
