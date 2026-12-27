# MediaGrabber — Загрузчик видео для Windows (C# / WPF)

[![Dev Auto-Build (Windows)](https://github.com/SawaMEN/MediaDownloader/actions/workflows/dev-build.yml/badge.svg)](https://github.com/SawaMEN/MediaDownloader/actions/workflows/dev-build.yml)

Современное десктопное приложение для Windows на **C# (.NET 8, WPF)** для удобного скачивания видео и аудио с **YouTube**, **ВКонтакте (VK / VK Видео)** и **Rutube**.

## Скачать готовую Dev-сборку

При каждом изменении кода GitHub Actions автоматически собирает актуальный одиночный `.exe` для Windows x64 и обновляет пре-релиз:

👉 **[Скачать последний Dev-билд (Releases → dev)](https://github.com/SawaMEN/MediaDownloader/releases/tag/dev)**

## Возможности

- **Поддержка ссылок любого формата**:
  - **YouTube**: обычные ссылки (`youtube.com/watch?v=...`), короткие (`youtu.be/...`), мобильные (`m.youtube.com`), `Shorts`, `Live`, `embed`, `YouTube Music`, плейлисты и даже вставленный HTML-код `<iframe>` или текст сообщения со ссылкой.
  - **ВКонтакте**: `vk.com/video...`, `vkvideo.ru/video...`, `VK Клипы` (`/clip...`), мобильные ссылки (`m.vk.com`, `m.vkvideo.ru`), ссылки из ленты и постов (`?z=video-123_456%2F...`), встроенные (`video_ext.php`), короткие `vk.cc/...`.
  - **Rutube**: `rutube.ru/video/...`, приватные видео (`/video/private/.../?p=...`), `Shorts`, `Yappy`, `embed` (`/play/embed/...`), плейлисты (`/plst/...`), мобильные ссылки.
- **Гибкие настройки папки сохранения**:
  - **Постоянная папка** — выбирается один раз, загрузки стартуют сразу в один клик.
  - **Спрашивать каждый раз** — при нажатии «Скачать» открывается стандартный диалог Windows с запоминанием последней выбранной папки.
- **Красивый и удобный интерфейс (Fluent Dark)**:
  - Предпросмотр видео (обложка, длительность, автор, максимальное разрешение, бейдж площадки).
  - Выбор качества (Макс., 4K 2160p, Full HD 1080p, 720p, 480p, 360p, Только аудио MP3) и контейнера (`MP4`, `MKV`, `WebM`, `MP3`).
  - Очередь загрузок с параллельной работой (1–4 потока), прогресс-баром, скоростью, оставшимся временем, отменой и повтором.
  - Drag & Drop ссылок прямо в окно приложения и опциональная автоподстановка из буфера обмена.
  - История загрузок с поиском и быстрым открытием файла/папки.
  - Поддержка Cookies из браузера (Chrome, Edge, Firefox, Opera, Brave) для закрытых/возрастных видео и прокси-сервера.
- **Автоустановка и обновление движка**:
  - Встроенная кнопка **«Обновить / Установить»** автоматически скачивает актуальные официальные `yt-dlp.exe` и `FFmpeg` в `%LocalAppData%\MediaGrabber\bin`.

## Сборка и запуск локально на Windows

Требуется [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (или Visual Studio 2022 с компонентом «Разработка классических приложений .NET»).

```powershell
# Запуск из исходников
dotnet run --project MediaGrabber/MediaGrabber.csproj

# Сборка одного готового .exe для Windows (x64)
dotnet publish MediaGrabber/MediaGrabber.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ./publish
```
