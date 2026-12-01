// Shared assembly metadata for .NET Framework and .NET 8 build paths.
using System.Reflection;
[assembly: AssemblyVersion("2.26.2.0")]
[assembly: AssemblyFileVersion("2.26.2.0")]
[assembly: AssemblyInformationalVersion("2.26.2-beta.2")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesVersion", "2.26.2-beta.2")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotes",
    "Обновления ядра, ClipboardPlugin и NetworkPlugin через публичные манифесты без GitHub REST API.\n" +
    "Ручная проверка обновлений, отдельное и повторное скачивание с проверкой HTTPS, размера и SHA-256.\n" +
    "Подтверждённая переустановка той же версии плагина с защитой от отката.\n" +
    "Сохранены улучшения 2.26.1: компактные индикаторы и погода без повторения города в строке.\n" +
    "Сохранены данные, резервные копии и ограничения GitHub. Предварительная версия; полная регрессия выполняется в CI.")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesEn",
    "Core, ClipboardPlugin and NetworkPlugin updates use public manifests without GitHub REST API requests.\n" +
    "Manual update checks and separate/repeat downloads with HTTPS, size and SHA-256 validation.\n" +
    "Confirmed same-version plugin reinstalls with downgrade protection.\n" +
    "Includes 2.26.1 compact indicators and weather without the repeated city name.\n" +
    "User data, backups and GitHub limits are preserved. Prerelease; full regression runs in CI.")]
