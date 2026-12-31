// Shared assembly metadata for .NET Framework and .NET 8 build paths.
using System.Reflection;
[assembly: AssemblyVersion("2.45.0.0")]
[assembly: AssemblyFileVersion("2.45.0.0")]
[assembly: AssemblyInformationalVersion("2.45.0-beta.2")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesVersion", "2.45.0-beta.2")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotes",
    "Исправлена повторяющаяся частичная синхронизация: после подтверждённого удаления серии устаревшие завершённые или пропущенные срабатывания этой серии безопасно исключаются из очереди, если их точные версии предшествуют проверенному удалению. Неопределённые и конфликтующие изменения сохраняются.")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesEn",
    "Fixed repeated partial synchronization: obsolete completed or skipped actions are safely retired from the queue only after verified deletion of the same series demonstrably supersedes their exact revisions. Uncertain and conflicting changes are preserved.")]
