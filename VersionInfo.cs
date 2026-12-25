// Shared assembly metadata for .NET Framework and .NET 8 build paths.
using System.Reflection;
[assembly: AssemblyVersion("2.42.0.0")]
[assembly: AssemblyFileVersion("2.42.0.0")]
[assembly: AssemblyInformationalVersion("2.42.0-beta.2")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesVersion", "2.42.0-beta.2")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotes",
    "Исправлена обработка старых закрытых срабатываний, способных оставлять очередь обмена незавершённой и блокировать включение Inbox. Сохраняются проверки совместимости и защита данных.")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesEn",
    "Fix historical closed reminder actions that could leave synchronization pending and prevent Inbox activation. Compatibility and data protection checks remain in place.")]
