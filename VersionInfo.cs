// Shared assembly metadata for .NET Framework and .NET 8 build paths.
using System.Reflection;
[assembly: AssemblyVersion("2.37.0.0")]
[assembly: AssemblyFileVersion("2.37.0.0")]
[assembly: AssemblyInformationalVersion("2.37.0-beta.3")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesVersion", "2.37.0-beta.3")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotes",
    "В режиме «Свободное полотно» группы приложений и виджетов можно перетаскивать между блоками верхней панели, в том числе в F11. Если раскрытый поиск мешает группе, она временно опускается и возвращается после закрытия поиска.\n" +
    "AppShelf подбирает размер постоянного фона в памяти под разрешение монитора. Это снижает расход памяти на экранах с меньшим разрешением. Повторно добавлять фон не нужно.\n" +
    "При импорте фона можно выбрать «До 4K» или «Исходное разрешение». По умолчанию действует ограничение 4K. Для оригинала допустимы до 8192 пикселей по каждой стороне, 36 Мп и 20 МиБ.")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesEn",
    "In Free canvas mode, drag app and widget groups between the two sections of the top bar, including in F11 fullscreen. If search needs the space, the group moves down temporarily and returns when you close search.\n" +
    "AppShelf now sizes static wallpapers in memory for the current display, reducing memory use on lower-resolution screens. No need to import your wallpaper again.\n" +
    "When importing a background, choose up to 4K (the default) or the original resolution. Original files can be up to 8192 pixels per side, 36 megapixels and 20 MiB.")]
