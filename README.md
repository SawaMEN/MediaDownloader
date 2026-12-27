# MediaGrabber — Общий загрузчик и медиа-каталог для Windows (C# / WPF)

[![Dev Auto-Build (Windows)](https://github.com/SawaMEN/MediaDownloader/actions/workflows/dev-build.yml/badge.svg)](https://github.com/SawaMEN/MediaDownloader/actions/workflows/dev-build.yml)

Современное Windows-приложение на **C# (.NET 8, WPF)**, объединяющее **общий загрузчик** (видео, торренты, прямые файлы), **каталог с поиском** по YouTube, ВКонтакте, Rutube и NNM-Club, а также встроенный клиент **VetrOFF Proxy (VPN)** для стабильного доступа из РФ.

## Скачать готовую Dev-сборку

При каждом изменении кода GitHub Actions автоматически собирает **единый** `MediaGrabber.exe` (со встроенным внутри VetrOFF Proxy — без отдельного `vetroff.exe`) и обновляет пре-релиз:

👉 **[Скачать последний Dev-билд (Releases → dev)](https://github.com/SawaMEN/MediaDownloader/releases/tag/dev)**

## Возможности

### 1. Общий загрузчик
- **Видео любого формата**:
  - **YouTube**: обычные ссылки, `youtu.be`, `Shorts`, `Live`, `embed`, `YouTube Music`, плейлисты.
  - **ВКонтакте**: `vk.com/video...`, `vkvideo.ru/...`, `VK Клипы`, мобильные ссылки, ссылки из ленты и постов (`?z=video...`), `video_ext.php`, `vk.cc`.
  - **Rutube**: `/video/...`, приватные `/video/private/.../?p=...`, `Shorts`, `Yappy`, `embed`, плейлисты.
- **Торренты и Magnet**:
  - Поддержка `magnet:?...`, ссылок на `.torrent`, локальных `.torrent` файлов (кнопка `.torrent` или Drag & Drop) и прямых ссылок на раздачи `nnmclub.to/forum/viewtopic.php?t=...`.
  - Встроенный BitTorrent-движок (`aria2c`) с DHT, PEX, отображением пиров, сидов, скорости и ETA в общей очереди.
- **Прямые файлы**: загрузка любых HTTP/HTTPS файлов (`.zip`, `.mp4`, `.mkv`, `.iso`, `.pdf` и др.).
- **Режимы сохранения папки**: постоянная папка или запрос папки каждый раз перед загрузкой.

### 2. Раздел «Каталог» (единый поиск)
- Поиск по названию сразу по всем площадкам или с фильтром:
  - **YouTube** (через `yt-dlp` и VetrOFF Proxy)
  - **ВКонтакте / VK Видео**
  - **Rutube**
  - **NNM-Club** (`https://nnmclub.to/forum/tracker.php` — с отображением размера, сидов ▲ и личей ▼)
- Запуск загрузки в один клик прямо из результатов поиска.

### 3. Встроенный VetrOFF Proxy (VPN для YouTube и NNM-Club)
- Импорт ссылок `vetroff://...` (v1 и v2) вставкой из буфера или из файла (`connection.txt` / `.link`).
- Автоматический разбор профиля (сервер, транспорт, TLS/REALITY, SNI) без отображения пароля.
- **Умная маршрутизация (по умолчанию)**: трафик **YouTube** и **NNM-Club** идёт через VetrOFF Proxy, а **ВКонтакте** и **Rutube** — напрямую на максимальной скорости.
- Быстрое включение/выключение VPN прямо из боковой панели + кнопка **«Тест YouTube»**.

## Сборка локально на Windows

Требуется [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0):

```powershell
dotnet run --project MediaGrabber/MediaGrabber.csproj
```
