// Shared assembly metadata for .NET Framework and .NET 8 build paths.
using System.Reflection;
[assembly: AssemblyVersion("2.34.1.0")]
[assembly: AssemblyFileVersion("2.34.1.0")]
[assembly: AssemblyInformationalVersion("2.34.1-beta.14")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesVersion", "2.34.1-beta.14")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotes",
    "В «Добавить → Встроенный виджет» появились три варианта: «Музыка — строка», «Музыка — карточка» и «Музыка — с обложкой». Можно разместить по одному каждого вида. Прежняя «Музыка» останется на своём месте как карточка.\n" +
    "В строке кнопки находятся справа от названия и исполнителя, а при нехватке места переходят вниз. В карточке они расположены под треком. Полное название можно посмотреть в подсказке.\n" +
    "Если проигрыватель передаёт обложку в Windows, виджет показывает её рядом с треком. Без обложки он выглядит как обычная карточка. Все три варианта управляют одним активным источником.\n" +
    "Включить управление можно в «Настройки → Внешний вид → Панели → Управление музыкой Windows».")]
[assembly: AssemblyMetadata("AppShelf.ReleaseNotesEn",
    "Add → Built-in widget now offers Music — row, Music — card and Music — with artwork. Add one of each if you like. Your existing Music widget stays in place as a card.\n" +
    "The row puts playback controls to the right of the title and artist, moving them below when space is tight. The card centers the controls below the track. Hover over the title to read it in full.\n" +
    "The artwork widget uses the cover supplied by the player through Windows. It looks like a regular card when no cover is available. All three layouts control the same active source.\n" +
    "Enable controls under Settings → Appearance → Panels → Windows media controls.")]
