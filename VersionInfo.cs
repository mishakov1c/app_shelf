// Shared assembly metadata for .NET Framework and .NET 8 build paths.
// At release preparation, update the version AND the matching release notes below.
// The About dialog reads only metadata embedded in the compiled executable.
using System.Reflection;
[assembly: AssemblyVersion("2.26.2.0")]
[assembly: AssemblyFileVersion("2.26.2.0")]
[assembly: AssemblyInformationalVersion("2.26.2-beta.1")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesVersion", "2.26.2-beta.1")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotes",
    "Ручная проверка обновлений, отдельное и повторное скачивание с проверкой HTTPS, размера и SHA-256.\n" +
    "Подтверждённая переустановка той же версии плагина с защитой от отката.\n" +
    "Сохранены данные, резервные копии и ограничения GitHub. Предварительная версия; полная регрессия выполняется в CI.")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesEn",
    "Manual update checks and separate/repeat downloads with HTTPS, size and SHA-256 validation.\n" +
    "Confirmed same-version plugin reinstalls with downgrade protection.\n" +
    "User data, backups and GitHub limits are preserved. Prerelease; full regression runs in CI.")]
