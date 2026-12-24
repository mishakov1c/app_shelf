// Portable AppShelf backup. Includes configuration, reminders and private shortcuts.
// No secrets, logs or absolute paths to AppShelf-owned shortcuts in the archive.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using System.Runtime.Serialization.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace AppShelf
{
    public sealed class BackupRestoreException : IOException
    {
        public IList<Exception> RollbackErrors { get; private set; }
        public string SafetyCopyDirectory { get; private set; }

        internal BackupRestoreException(Exception importError, List<Exception> rollbackErrors, string safetyCopy)
            : base(RestoreErrorText(importError, rollbackErrors, safetyCopy), importError)
        {
            RollbackErrors = rollbackErrors.AsReadOnly();
            SafetyCopyDirectory = safetyCopy;
        }

        private static string RestoreErrorText(Exception error, List<Exception> rollbackErrors, string safetyCopy)
        {
            string text = UiLanguage.T("Ошибка импорта: ", "Import error: ") + error.Message + "\n" +
                (rollbackErrors.Count == 0 ? UiLanguage.T("Откат выполнен.", "Rollback completed.") : UiLanguage.T("Откат выполнен не полностью. Сохранение отключено до восстановления данных.", "Rollback incomplete. Saving is disabled until data is restored."));
            foreach (Exception rollbackError in rollbackErrors) text += UiLanguage.T("\nОшибка отката: ", "\nRollback error: ") + rollbackError.Message;
            return text + UiLanguage.T("\nСтраховочная копия сохранена: ", "\nSafety backup saved: ") + safetyCopy;
        }
    }

    [Flags]
    internal enum BackupComponents
    {
        Settings = 1, Reminders = 2, Collections = 4, Covers = 8, Backgrounds = 16,
        WidgetLayout = 32, Executable = 64, Packages = 128, PluginData = 256,
        All = 511
    }

    public static class BackupStore
    {
        private const int MaxEntries = 2000;
        private const long MaxEntryBytes = 10L * 1024 * 1024;
        private const long MaxTotalBytes = 40L * 1024 * 1024;
        // History has a separate budget; do not enlarge unrelated ZIP entries.
        internal const long MaxReminderBytes = 128L * 1024 * 1024;
        internal const int MaxReminderRows = 250000;
        private const long MaxCoverTotalBytes = 256L * 1024 * 1024;
        private const long MaxBackgroundTotalBytes = 256L * 1024 * 1024;

        private const string ExecutableEntry = "Program/AppShelf.exe";
        private const long MaxExecutableBytes = 256L * 1024 * 1024;

        internal static string CurrentExecutable()
        {
            // Do not archive the PowerShell process hosting isolated test assemblies.
            if (System.Reflection.Assembly.GetEntryAssembly() != typeof(MainWindow).Assembly) return null;
            using (Process process = Process.GetCurrentProcess()) return process.MainModule.FileName;
        }

        private static string HashFile(string path)
        {
            using (FileStream input = File.OpenRead(path))
            using (SHA256 sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(input));
        }

        private static void CopyBounded(Stream input, Stream target, long expected, long limit)
        {
            if (expected <= 0 || expected > limit) throw new InvalidDataException(UiLanguage.T("Недопустимый размер файла программы.", "Invalid program file size."));
            byte[] buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
            {
                if (read > expected - total) throw new InvalidDataException(UiLanguage.T("Файл превышает заявленный размер.", "File exceeds declared size."));
                target.Write(buffer, 0, read); total += read;
            }
            if (total != expected) throw new InvalidDataException(UiLanguage.T("Неполный файл программы.", "Incomplete program file."));
        }

        private static void AddBinary(ZipArchive archive, string name, string path, long limit)
        {
            using (FileStream input = File.OpenRead(path))
            using (Stream target = archive.CreateEntry(name, CompressionLevel.Optimal).Open())
                CopyBounded(input, target, input.Length, limit);
        }

        private static void ReadBinary(ZipArchiveEntry entry, string name, string extraction, bool executable, bool packages)
        {
            bool core = name == ExecutableEntry;
            string scratch = Path.Combine(Path.GetTempPath(), "AppShelfBinary-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            try
            {
                string file = Path.Combine(scratch, Path.GetFileName(name));
                using (Stream input = entry.Open())
                using (FileStream output = new FileStream(file, FileMode.CreateNew))
                    CopyBounded(input, output, entry.Length, core ? MaxExecutableBytes : PluginPackageStore.MaxArchiveBytes);
                if (core)
                {
                    using (FileStream input = File.OpenRead(file))
                        if (input.ReadByte() != 77 || input.ReadByte() != 90)
                            throw new InvalidDataException(UiLanguage.T("В архиве нет заголовка EXE.", "No EXE header in archive."));
                }
                else PluginPackageStore.ValidateArchivedPackage(file, Path.GetFileNameWithoutExtension(name));
                if (extraction != null && (core ? executable : packages))
                {
                    string folder = Path.Combine(extraction, core ? "Program" : "Plugins");
                    Directory.CreateDirectory(folder);
                    File.Copy(file, Path.Combine(folder, Path.GetFileName(name)), false);
                }
            }
            finally { Directory.Delete(scratch, true); }
        }

        public static string ExtractPrograms(string filename, string destination, bool executable, bool packages)
        {
            if (!executable && !packages) throw new InvalidOperationException(UiLanguage.T("Выберите компоненты.", "Select components."));
            if (!Directory.Exists(destination)) throw new DirectoryNotFoundException(destination);
            string result = Path.Combine(destination, "AppShelf-programs-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(result);
            try
            {
                ReminderDocument reminders;
                Dictionary<string, string> shortcuts, images;
                CollectionDocument collections;
                ReadBackup(filename, null, out reminders, out shortcuts, out collections, out images, result, executable, packages);
                if (Directory.GetFiles(result, "*", SearchOption.AllDirectories).Length == 0)
                    throw new InvalidDataException(UiLanguage.T("Выбранных компонентов нет в архиве.", "Selected components are missing from the archive."));
                return result;
            }
            catch { Directory.Delete(result, true); throw; }
        }

        private static void CommitExport(string temp, string filename)
        {
            if (File.Exists(filename)) File.Replace(temp, filename, null);
            else File.Move(temp, filename);
        }

        private static void DeleteExportTemp(string temp)
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) { ConfigStore.Log(ex); }
        }

        private static AppConfig ReadAppConfig(Stream stream)
        {
            AppConfig config = (AppConfig)new DataContractJsonSerializer(typeof(AppConfig)).ReadObject(stream);
            if (config == null || config.Items == null || config.Groups == null)
                throw new InvalidDataException(UiLanguage.T("Файл apps.json повреждён.", "apps.json is corrupt."));
            if (config.Items.Count > 10000 || config.Groups.Count > 1000)
                throw new InvalidDataException(UiLanguage.T("Слишком большой список программ или групп.", "Too many applications or groups."));
            PluginWidgetGroupConfig.Validate(config.WidgetGroups, config.WidgetIndicators);
            return config;
        }

        // Enforce the declared length against actual decompression as well as
        // metadata. Do not allocate a second large byte array for the JSON.
        private sealed class ReminderInput : Stream
        {
            private readonly Stream source;
            private readonly long expected;
            private long consumed;
            internal ReminderInput(Stream source, long length)
            {
                if (length <= 0 || length > MaxReminderBytes)
                    throw new InvalidDataException(UiLanguage.T("Слишком большой или пустой файл напоминаний.", "Reminder file is too large or empty."));
                this.source=source; expected=length;
            }
            public override int Read(byte[] buffer,int offset,int count)
            {
                if(count==0) return 0;
                if(consumed==expected)
                {
                    if(source.ReadByte()!=-1) throw new InvalidDataException("Reminder data exceeds declared length.");
                    return 0;
                }
                int read=source.Read(buffer,offset,(int)Math.Min(count,expected-consumed));
                if(read==0) throw new InvalidDataException("Incomplete reminder data.");
                consumed+=read;
                return read;
            }
            internal void Finish()
            {
                byte[] buffer=new byte[8192];
                while(Read(buffer,0,buffer.Length)!=0) { }
            }
            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override void Flush() { }
            public override long Seek(long offset,SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer,int offset,int count) { throw new NotSupportedException(); }
        }

        [DataContract]
        private sealed class ReminderBackupV2
        {
            [DataMember(Name = "inboxBackupV2", IsRequired = true)]
            public ReminderDocument Document;
        }

        private static bool HoldInboxOnPortableRestore()
        {
            if (!ReminderStore.SupportsFirstMerge) return false;
            // Only a proven unbound local profile may use restored Inbox
            // immediately; a bound/uncertain profile requires reconciliation.
            try { return ReminderStore.WithSyncWriter(store => store.HasSyncBinding()); }
            catch { return true; }
        }

        private static void WriteReminderBackup(Stream output, ReminderDocument reminders)
        {
            if (reminders.Version == 2)
                new DataContractJsonSerializer(typeof(ReminderBackupV2)).WriteObject(output,
                    new ReminderBackupV2 { Document = reminders });
            else new DataContractJsonSerializer(typeof(ReminderDocument)).WriteObject(output, reminders);
        }

        private static ReminderDocument ReadReminders(Stream stream, long length)
        {
            ReminderInput bounded=new ReminderInput(stream,length);
            // V2 portable exports deliberately do not expose a top-level
            // reminders array: an older importer must reject, not strip epochs.
            ReminderDocument reminders;
            using (var content = new MemoryStream())
            {
                bounded.CopyTo(content);
                bounded.Finish();
                content.Position = 0;
                reminders = (ReminderDocument)new DataContractJsonSerializer(
                    typeof(ReminderDocument)).ReadObject(content);
                if (reminders != null && reminders.Reminders == null)
                {
                    content.Position = 0;
                    var extended = (ReminderBackupV2)new DataContractJsonSerializer(
                        typeof(ReminderBackupV2)).ReadObject(content);
                    reminders = extended == null || extended.Document == null || extended.Document.Version != 2
                        ? null : extended.Document;
                }
                else if (reminders != null && reminders.Version != 1)
                    throw new InvalidDataException("Invalid portable reminder backup envelope.");
            }
            if (reminders == null || reminders.Reminders == null || reminders.Reminders.Count > MaxReminderRows ||
                (reminders.Version != 1 && reminders.Version != 2) || !ReminderStore.ValidHistoryBoundary(reminders))
                throw new InvalidDataException(UiLanguage.T("Некорректный файл reminders.json.", "Invalid reminders.json file."));
            foreach (ReminderItem item in reminders.Reminders)
            {
                if (!ReminderStore.IsValid(item) || (reminders.Version == 1 && (ReminderStore.IsInbox(item) || item.ScheduleEpoch != null)))
                    throw new InvalidDataException(UiLanguage.T("Некорректная запись напоминания.", "Invalid reminder entry."));
            }
            return reminders;
        }

        private static void StoreDocument<T>(ZipArchive archive, string name, T document)
        {
            ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Optimal);
            using (Stream target = entry.Open())
                new DataContractJsonSerializer(typeof(T)).WriteObject(target, document);
        }

        public static void ExportAll(string filename, AppConfig config, ReminderDocument reminders)
        {
            ExportAll(filename, config, reminders, CurrentExecutable());
        }

        internal static BackupComponents SelectedComponents(AppConfig config)
        {
            BackupComponents result = BackupComponents.Settings;
            if (config.BackupReminders != false) result |= BackupComponents.Reminders;
            if (config.BackupCollections != false)
            {
                result |= BackupComponents.Collections;
                if (config.BackupCovers != false) result |= BackupComponents.Covers;
            }
            if (config.BackupBackgrounds != false) result |= BackupComponents.Backgrounds;
            if (config.BackupWidgetLayout != false) result |= BackupComponents.WidgetLayout;
            if (config.BackupExecutable != false) result |= BackupComponents.Executable;
            if (config.BackupPluginPackages != false) result |= BackupComponents.Packages;
            if (config.BackupPluginData != false) result |= BackupComponents.PluginData;
            return result;
        }

        internal static bool Includes(BackupComponents set, BackupComponents item)
        { return (set & item) == item; }

        internal static void ApplyPolicy(AppConfig config, BackupComponents selected)
        {
            config.BackupReminders = Includes(selected, BackupComponents.Reminders);
            config.BackupCollections = Includes(selected, BackupComponents.Collections);
            config.BackupCovers = Includes(selected, BackupComponents.Covers);
            config.BackupBackgrounds = Includes(selected, BackupComponents.Backgrounds);
            config.BackupWidgetLayout = Includes(selected, BackupComponents.WidgetLayout);
            config.BackupExecutable = Includes(selected, BackupComponents.Executable);
            config.BackupPluginPackages = Includes(selected, BackupComponents.Packages);
            config.BackupPluginData = Includes(selected, BackupComponents.PluginData);
        }

        private static long Length(string path)
        { return !String.IsNullOrEmpty(path) && File.Exists(path) ? new FileInfo(path).Length : 0; }

        private static long SerializedSize<T>(T value)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value);
                return stream.Length;
            }
        }

        // Estimates use local source sizes, not a speculative compression ratio.
        internal static Dictionary<BackupComponents, long> EstimateSizes(AppConfig config, ReminderDocument reminders)
        {
            Dictionary<BackupComponents, long> sizes = new Dictionary<BackupComponents, long>();
            Action<BackupComponents, Func<long>> measure = delegate(BackupComponents item, Func<long> size)
            {
                try { sizes[item] = size(); }
                catch (Exception error) { ConfigStore.Log(error); sizes[item] = -1; }
            };
            measure(BackupComponents.Settings, delegate {
                AppConfig common = config.Copy(); PluginSettingsDocument.Clear(common);
                common.CanvasPositions = FreeCanvasLayout.SelectPositions(config.CanvasPositions, false);
                common.CanvasMonitorPositions = FreeCanvasLayout.CopyMonitorPositions(config.CanvasMonitorPositions, false);
                common.CanvasGridStep = config.CanvasGridStep; common.CanvasViewportMode = config.CanvasViewportMode;
                common.CanvasInitialized = config.CanvasInitialized;
                long size = SerializedSize(common);
                foreach (AppItem item in common.Items)
                    if (item != null && ConfigStore.IsOwnedShortcut(item.Path)) size += Length(item.Path);
                return size;
            });
            measure(BackupComponents.Reminders, delegate { return SerializedSize(reminders); });
            measure(BackupComponents.Collections, delegate {
                string warning; bool safe; CollectionDocument doc = CollectionStore.Load(out warning, out safe);
                if (!safe) throw new InvalidDataException(warning);
                doc = doc.Copy();
                foreach (CollectionDefinition group in doc.Collections)
                    foreach (CollectionEntry entry in group.Entries) entry.CoverFile = null;
                return SerializedSize(doc);
            });
            measure(BackupComponents.Covers, delegate {
                string warning; bool safe; CollectionDocument doc = CollectionStore.Load(out warning, out safe);
                if (!safe) throw new InvalidDataException(warning);
                HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                long size = 0;
                foreach (CollectionDefinition group in doc.Collections)
                    foreach (CollectionEntry entry in group.Entries)
                        if (!String.IsNullOrEmpty(entry.CoverFile) && names.Add(entry.CoverFile))
                            size += Length(CollectionStore.CoverPath(entry.CoverFile));
                return size;
            });
            measure(BackupComponents.Backgrounds, delegate {
                long size = 0;
                foreach (string preset in CustomBackgroundStore.ListPresets()) size += Length(CustomBackgroundStore.FilePath(preset));
                return size;
            });
            measure(BackupComponents.WidgetLayout, delegate {
                return SerializedSize(config.WidgetGroups) + SerializedSize(config.WidgetIndicators) +
                    SerializedSize(FreeCanvasLayout.SelectPositions(config.CanvasPositions, true)) +
                    SerializedSize(FreeCanvasLayout.CopyMonitorPositions(config.CanvasMonitorPositions, true));
            });
            measure(BackupComponents.Executable, delegate { return Length(CurrentExecutable()); });
            PluginPackageStore store = new PluginPackageStore(ConfigStore.DirectoryPath);
            measure(BackupComponents.Packages, delegate { return store.EstimatePackageBytes(); });
            measure(BackupComponents.PluginData, delegate {
                byte[] bytes = store.CaptureBackup();
                return bytes == null ? 0 : bytes.LongLength;
            });
            return sizes;
        }

        internal static void ExportAll(string filename, AppConfig config, ReminderDocument reminders, string executablePath)
        {
            ExportSelected(filename, config, reminders, executablePath, SelectedComponents(config));
        }

        internal static void ExportSelected(string filename, AppConfig config, ReminderDocument reminders,
            string executablePath, BackupComponents components)
        {
            if (config == null || (Includes(components, BackupComponents.Reminders) && reminders == null))
                throw new InvalidOperationException(UiLanguage.T("Данные приложения не загружены.", "Application data has not been loaded."));
            if (!Includes(components, BackupComponents.Settings) || (components & ~BackupComponents.All) != 0 ||
                (Includes(components, BackupComponents.Covers) && !Includes(components, BackupComponents.Collections)))
                throw new InvalidDataException(UiLanguage.T("Недопустимый состав резервной копии.", "Invalid backup composition."));
            string collectionWarning;
            bool collectionsCanSave;
            CollectionDocument collections = null;
            HashSet<string> images = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Includes(components, BackupComponents.Collections))
            {
                collections = CollectionStore.Load(out collectionWarning, out collectionsCanSave);
                if (!collectionsCanSave)
                    throw new InvalidDataException(UiLanguage.T("Нельзя создавать неполную резервную копию: ", "Cannot create an incomplete backup: ") + collectionWarning);
                CollectionStore.Validate(collections);
                collections = collections.Copy();
                foreach (CollectionDefinition group in collections.Collections)
                    foreach (CollectionEntry entry in group.Entries)
                        if (!Includes(components, BackupComponents.Covers)) entry.CoverFile = null;
                        else if (!String.IsNullOrEmpty(entry.CoverFile)) images.Add(entry.CoverFile);
            }
            // Include the full local wallpaper library, not only the selected image.
            // User images stay outside the executable, but belong in portable backups.
            List<string> backgrounds = Includes(components, BackupComponents.Backgrounds)
                ? CustomBackgroundStore.ListPresets() : new List<string>();
            // Copy through serializer: never mutate the live config while making portable paths.
            AppConfig portable;
            using (MemoryStream stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(AppConfig)).WriteObject(stream, config);
                stream.Position = 0;
                portable = ReadAppConfig(stream);
            }
            // Backup root is machine-specific and can contain a personal cloud path.
            // Keep it local rather than exporting it to a portable archive.
            portable.BackupDirectory = null;
            // Rotation only references files on this machine, not portable assets.
            portable.BackgroundRotation = null;
            portable.ArchiveComponents = (int)components;
            portable.PluginSettingsIncluded = Includes(components, BackupComponents.WidgetLayout);
            if (!portable.PluginSettingsIncluded)
            { portable.WidgetGroups = null; portable.WidgetIndicators = null;
                portable.CanvasPositions = FreeCanvasLayout.SelectPositions(portable.CanvasPositions, false);
                portable.CanvasMonitorPositions = FreeCanvasLayout.CopyMonitorPositions(portable.CanvasMonitorPositions, false);
                if (portable.CanvasPositions.Count == 0) portable.CanvasPositions = null; }
            Dictionary<string, string> owned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (AppItem item in portable.Items)
            {
                if (item == null || String.IsNullOrWhiteSpace(item.Path))
                    throw new InvalidDataException(UiLanguage.T("Недопустимая запись приложения для экспорта.", "Invalid application entry for export."));
                if (ConfigStore.IsOwnedShortcut(item.Path))
                {
                    if (!File.Exists(item.Path))
                        throw new FileNotFoundException(UiLanguage.T("Не найден собственный ярлык, резервная копия неполна.", "Managed shortcut not found; backup is incomplete."), item.Path);
                    string name = Path.GetFileName(item.Path);
                    owned[name] = item.Path;
                    item.Path = "Shortcuts/" + name;
                }
                // Don't carry the old user's desktop path as personal metadata.
                item.SourcePath = null;
            }
            PluginPackageStore pluginStore = new PluginPackageStore(ConfigStore.DirectoryPath);
            bool includePluginData = Includes(components, BackupComponents.PluginData);
            byte[] pluginBackup = includePluginData ? pluginStore.CaptureBackup() : null;
            string binaryStage = Path.Combine(Path.GetTempPath(), "AppShelfPrograms-" + Guid.NewGuid().ToString("N"));
            bool includeCore = Includes(components, BackupComponents.Executable) && !String.IsNullOrEmpty(executablePath);
            bool includePackages = Includes(components, BackupComponents.Packages);
            // Write to a temporary file; a failed export does not destroy the old backup.
            string temp = filename + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string beforeCore = includeCore ? HashFile(executablePath) : "";
                string beforePackages = includePackages ? pluginStore.PackageSignature() : "";
                List<string> packages = new List<string>();
                if (includePackages)
                {
                    Directory.CreateDirectory(binaryStage);
                    packages = pluginStore.CapturePackages(binaryStage);
                }
                if (owned.Count + images.Count + backgrounds.Count + 4 + (pluginBackup == null ? 0 : 1) +
                    (includeCore ? 1 : 0) + packages.Count > MaxEntries)
                    throw new InvalidDataException(UiLanguage.T("Слишком много файлов для резервной копии.", "Too many files for backup."));
                using (FileStream output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using (ZipArchive archive = new ZipArchive(output, ZipArchiveMode.Create, true))
                    {
                        StoreDocument(archive, "apps.json", portable);
                        if (Includes(components, BackupComponents.Reminders))
                        { using (Stream target = archive.CreateEntry("reminders.json", CompressionLevel.Optimal).Open()) WriteReminderBackup(target, reminders); }
                        if (collections != null) StoreDocument(archive, "Collections/collections.json", collections);
                        if (pluginBackup != null)
                        {
                            ZipArchiveEntry plugins = archive.CreateEntry(PluginPackageStore.BackupArchiveEntry, CompressionLevel.Optimal);
                            using (Stream target = plugins.Open()) target.Write(pluginBackup, 0, pluginBackup.Length);
                        }
                        if (includeCore) AddBinary(archive, ExecutableEntry, executablePath, MaxExecutableBytes);
                        foreach (string package in packages)
                            AddBinary(archive, PluginPackageStore.PackageArchivePrefix + Path.GetFileName(package), package, PluginPackageStore.MaxArchiveBytes);
                        foreach (string image in images)
                        {
                            string source = CollectionStore.CoverPath(image);
                            if (!File.Exists(source))
                                throw new FileNotFoundException(UiLanguage.T("Не найдена обложка, архив был бы неполным.", "Cover not found; archive would be incomplete."), source);
                            ZipArchiveEntry cover = archive.CreateEntry(
                                "Collections/Images/" + image, CompressionLevel.Optimal);
                            using (FileStream input = File.OpenRead(source))
                            {
                                if (input.Length == 0 || input.Length > MaxEntryBytes)
                                    throw new InvalidDataException(UiLanguage.T("Недопустимый размер обложки.", "Invalid cover size."));
                                using (Stream target = cover.Open()) input.CopyTo(target);
                            }
                        }
                        foreach (string preset in backgrounds)
                        {
                            string source = CustomBackgroundStore.FilePath(preset);
                            if (source == null || !File.Exists(source))
                                throw new FileNotFoundException(UiLanguage.T("Не найден пользовательский фон.", "Custom background not found."), source);
                            ZipArchiveEntry wallpaper = archive.CreateEntry(
                                "Backgrounds/" + Path.GetFileName(source), CompressionLevel.Optimal);
                            using (FileStream input = File.OpenRead(source))
                            {
                                if (input.Length == 0 || input.Length > CustomBackgroundStore.MaxFileBytes)
                                    throw new InvalidDataException(UiLanguage.T("Недопустимый размер пользовательского фона.", "Invalid custom background size."));
                                using (Stream target = wallpaper.Open()) input.CopyTo(target);
                            }
                        }
                        foreach (KeyValuePair<string, string> file in owned)
                        {
                            ZipArchiveEntry entry = archive.CreateEntry("Shortcuts/" + file.Key, CompressionLevel.Optimal);
                            using (FileStream input = File.OpenRead(file.Value))
                            {
                                if (input.Length > MaxEntryBytes) throw new InvalidDataException(UiLanguage.T("Слишком большой ярлык: ", "Shortcut too large: ") + file.Key);
                                using (Stream target = entry.Open()) input.CopyTo(target);
                            }
                        }
                        ZipArchiveEntry meta = archive.CreateEntry("backup-info.txt", CompressionLevel.Optimal);
                        using (StreamWriter writer = new StreamWriter(meta.Open()))
                        {
                            writer.WriteLine("AppShelf portable backup 2.6");
                            writer.WriteLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                            writer.WriteLine("Components: " + components.ToString());
                        }
                    }
                    output.Flush(true);
                }
                // Use the same complete validation as import before replacing a previous backup.
                ReminderDocument checkedReminders;
                Dictionary<string, string> checkedShortcuts;
                CollectionDocument checkedCollections;
                Dictionary<string, string> checkedImages;
                ReadBackup(temp, null, out checkedReminders, out checkedShortcuts,
                    out checkedCollections, out checkedImages);
                byte[] afterPlugins = includePluginData ? pluginStore.CaptureBackup() : null;
                if ((pluginBackup == null) != (afterPlugins == null) ||
                    (pluginBackup != null && !System.Linq.Enumerable.SequenceEqual(pluginBackup, afterPlugins)))
                    throw new IOException(UiLanguage.T("Данные плагинов изменились во время резервного копирования.", "Plugin data changed during backup."));
                if ((includeCore && beforeCore != HashFile(executablePath)) ||
                    (includePackages && beforePackages != pluginStore.PackageSignature()))
                    throw new IOException(UiLanguage.T("Программы изменились во время резервного копирования.", "Programs changed during backup."));
                CommitExport(temp, filename);
            }
            finally
            {
                DeleteExportTemp(temp);
                try { if (Directory.Exists(binaryStage)) Directory.Delete(binaryStage, true); }
                catch (Exception error) { ConfigStore.Log(error); }
            }
        }

        public static void ExportReminders(string filename, ReminderDocument reminders)
        {
            if (reminders == null) throw new InvalidOperationException(UiLanguage.T("Напоминания не загружены.", "Reminders have not been loaded."));
            string temp = filename + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (FileStream output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    WriteReminderBackup(output, reminders);
                    output.Flush(true);
                }
                using (FileStream input = File.OpenRead(temp)) ReadReminders(input, input.Length);
                CommitExport(temp, filename);
            }
            finally { DeleteExportTemp(temp); }
        }

        public static ReminderDocument ImportReminders(string filename)
        {
            using (FileStream input = File.OpenRead(filename))
                return ReadReminders(input, input.Length);
        }

        // A downgrade is a deliberate handoff, not a second active backend.
        // Export the same committed revision into a portable JSON and a native
        // snapshot, without replacing the live DB or original migration JSON.
        internal static string PrepareLegacyReminderHandoff(string root)
        {
            if(!ReminderStore.UsesProfileDatabase)
                throw new InvalidOperationException(UiLanguage.T("SQLite ещё не используется.", "SQLite is not in use."));
            lock(BackupAutomation.Gate)
            {
                root=BackupAutomation.ValidateRoot(root);
                Directory.CreateDirectory(root);
                string token=Guid.NewGuid().ToString("N");
                string stage=Path.Combine(root,".tmp-reminder-handoff-"+token);
                string final=Path.Combine(root,"reminder-handoff-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+token.Substring(0,8));
                Directory.CreateDirectory(stage);
                try
                {
                    string before=ReminderStore.ProfileSignature();
                    string warning; bool safe;
                    ReminderDocument document=ReminderStore.ReadPersisted(out warning,out safe);
                    if(!safe) throw new InvalidDataException(warning);
                    if(document.Version != 1)
                        throw new InvalidOperationException(UiLanguage.T("После использования Inbox возврат к старой версии не поддерживается.",
                            "Downgrading after using Inbox is not supported."));
                    ReminderStore.CreateProfileSnapshot(Path.Combine(stage,"reminders.sqlite"));
                    string json=Path.Combine(stage,"AppShelf-reminders.json");
                    ExportReminders(json,document);
                    ReminderDocument verified=ImportReminders(json);
                    if(verified.Version!=document.Version||verified.HistoryStartedLocal!=document.HistoryStartedLocal||
                        verified.Reminders.Count!=document.Reminders.Count)
                        throw new InvalidDataException("Legacy handoff document differs.");
                    for(int i=0;i<verified.Reminders.Count;i++)
                        if(!verified.Reminders[i].SameState(document.Reminders[i]))
                            throw new InvalidDataException("Legacy handoff row differs.");
                    if(!String.Equals(before,ReminderStore.ProfileSignature(),StringComparison.Ordinal))
                        throw new IOException(UiLanguage.T("Напоминания изменились во время экспорта. Повтори операцию.", "Reminders changed during export. Repeat the operation."));
                    string instructions=
                        "AppShelf — передача напоминаний старой версии / reminder handoff\r\n"+
                        "Revision: "+before+"\r\nRows: "+document.Reminders.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)+"\r\n\r\n"+
                        "RU: Закройте текущий AppShelf полностью. Запустите старую версию и до работы с напоминаниями импортируйте AppShelf-reminders.json через её настройки резервирования. Старый EXE не читает SQLite и может отбросить новые поля истории. Снимок reminders.sqlite хранит полные данные на момент экспорта. Это не автоматический откат EXE или всего профиля. Не заменяйте им открытую базу. При возврате к новой версии изменения в старом JSON вызовут конфликт; потребуется сверка двух источников. Не удаляйте SQLite, маркер активации и исходный JSON. Если после подготовки вы изменили напоминания, подготовьте новый комплект.\r\n\r\n"+
                        "EN: Exit the current AppShelf completely. Start the older version and import AppShelf-reminders.json through its backup settings before using reminders. Older EXEs cannot read SQLite and may discard newer history fields. The reminders.sqlite snapshot retains the full data at export time. This is not an automatic EXE or full-profile rollback. Never replace an open database with it. Returning to the new version after editing legacy JSON requires manual reconciliation of both sources. Keep SQLite, the activation marker and original JSON. Prepare a fresh handoff if reminders change after export.\r\n";
                    using(var output=new FileStream(Path.Combine(stage,"README.txt"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {
                        byte[] data=Encoding.UTF8.GetBytes(instructions);
                        output.Write(data,0,data.Length); output.Flush(true);
                    }
                    Directory.Move(stage,final);
                    return final;
                }
                finally
                {
                    try { if(Directory.Exists(stage)) Directory.Delete(stage,true); }
                    catch(Exception error) { ConfigStore.Log(error); }
                }
            }
        }

        private static void RequireNoSyncBindingForReminderReplace()
        {
            if(!ReminderStore.UsesProfileDatabase) return;
            // A missing or corrupt database is repaired by this restore; there
            // is no healthy binding to protect and no store to query.
            if(ReminderStore.CanRecoverProfile()) return;
            if(ReminderStore.WithSyncWriter(
                delegate(SqliteReminderStore store) { return store.HasSyncBinding(); }))
                throw new IOException(UiLanguage.T(
                    "Импорт и восстановление напоминаний недоступны при подключённой синхронизации. Сначала отключите облако в настройках напоминаний или используйте отдельный профиль.",
                    "Reminder import and restore are unavailable while cloud synchronization is connected. Disconnect the cloud first or use a separate profile."));
        }

        public static void SaveImportedReminders(ReminderDocument document)
        {
            // A bulk import in a connected profile can resurrect an id that the
            // cloud already deleted and keep it outside the sync journal. Use a
            // disconnected profile or the connected restore path instead.
            RequireNoSyncBindingForReminderReplace();
            // Preserve a complete pre-import snapshot when SQLite is active.
            if(ReminderStore.UsesProfileDatabase)
            {
                string warning; bool safe;
                AppConfig config=ConfigStore.Load(out warning,out safe);
                if(!safe) throw new InvalidDataException(warning);
                string root=String.IsNullOrWhiteSpace(config.BackupDirectory)
                    ? Path.Combine(ConfigStore.DirectoryPath,"Backups")
                    : Path.Combine(BackupAutomation.ValidateRoot(config.BackupDirectory),"BeforeRestore");
                string directory=Path.Combine(root,"before-reminder-import-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,6));
                ReminderStore.CreateProfileSnapshot(Path.Combine(directory,"reminders.sqlite"));
            }
            document.HoldRestoredReminders(HoldInboxOnPortableRestore());
            ReminderStore.Save(document);
        }

        // Read a portable archive without touching the current profile. The
        // complete existing archive validator is reused, not a second ZIP parser.
        internal static ReminderDocument ReadReminderBackup(string filename)
        {
            ReminderDocument reminders;
            Dictionary<string,string> shortcuts, images;
            CollectionDocument collections;
            ReadBackup(filename,null,out reminders,out shortcuts,out collections,out images);
            if(reminders==null) throw new InvalidDataException(UiLanguage.T("В архиве нет напоминаний.", "Archive contains no reminders."));
            return reminders;
        }

        private static AppConfig ReadBackup(string filename, string stage, out ReminderDocument reminders,
            out Dictionary<string, string> shortcuts, out CollectionDocument collections,
            out Dictionary<string, string> images, string programExtraction = null, bool extractExecutable = false, bool extractPackages = false)
        {
            AppConfig restored = null;
            reminders = null;
            collections = null;
            shortcuts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            images = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (FileStream input = File.OpenRead(filename))
            using (ZipArchive archive = new ZipArchive(input, ZipArchiveMode.Read))
            {
                if (archive.Entries.Count > MaxEntries) throw new InvalidDataException(UiLanguage.T("Слишком много файлов в архиве.", "Too many files in archive."));
                long total = 0;
                long coverTotal = 0;
                long wallpaperTotal = 0;
                long packageTotal = 0;
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string name = entry.FullName.Replace('\\', '/');
                    // Ignore only the directory marker. Unknown files and path traversal are rejected.
                    if (entry.Length == 0 && (name == "Shortcuts/" ||
                        name == "Collections/" || name == "Collections/Images/" ||
                        name == "Backgrounds/")) continue;
                    bool isCover = name.StartsWith("Collections/Images/", StringComparison.OrdinalIgnoreCase)
                        && name.LastIndexOf('/') == "Collections/Images/".Length - 1
                        && CollectionStore.ValidCoverFile(Path.GetFileName(name));
                    bool isWallpaper = name.StartsWith("Backgrounds/", StringComparison.OrdinalIgnoreCase)
                        && name.LastIndexOf('/') == "Backgrounds/".Length - 1
                        && CustomBackgroundStore.IsValidFileName(Path.GetFileName(name));
                    bool isPluginBackup = name == PluginPackageStore.BackupArchiveEntry;
                    bool isCore = name == ExecutableEntry;
                    bool isPackage = PluginPackageStore.IsPackageBackupEntry(name);
                    bool allowed = isCore || isPackage || isPluginBackup || name == "apps.json" || name == "reminders.json" ||
                        name == "backup-info.txt" || name == "Collections/collections.json" ||
                        isCover || isWallpaper ||
                        (name.StartsWith("Shortcuts/", StringComparison.OrdinalIgnoreCase) &&
                            name.LastIndexOf('/') == "Shortcuts/".Length - 1 &&
                            (name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
                             name.EndsWith(".url", StringComparison.OrdinalIgnoreCase)));
                    // Collections use a larger documented JSON limit than other entries.
                    long entryLimit = isCore ? MaxExecutableBytes : isPackage ? PluginPackageStore.MaxArchiveBytes : isPluginBackup ? PluginPackageStore.MaxBackupDocument : name == "Collections/collections.json"
                        ? CollectionStore.MaxDocumentBytes :
                        name == "reminders.json" ? MaxReminderBytes : isWallpaper ? CustomBackgroundStore.MaxFileBytes : MaxEntryBytes;
                    if (!allowed || !entries.Add(name) || entry.Length > entryLimit)
                        throw new InvalidDataException(UiLanguage.T("Небезопасный или неподдерживаемый файл в ZIP: ", "Unsafe or unsupported ZIP file: ") + name);
                    if (isCover) coverTotal += entry.Length;
                    else if (isWallpaper) wallpaperTotal += entry.Length;
                    else if (isPackage) packageTotal += entry.Length;
                    else if (name == "reminders.json") total += Math.Min(entry.Length, MaxEntryBytes);
                    else if (!isPluginBackup && !isCore) total += entry.Length;
                    if (total > MaxTotalBytes || coverTotal > MaxCoverTotalBytes ||
                        wallpaperTotal > MaxBackgroundTotalBytes || packageTotal > PluginPackageStore.MaxPackageBackupTotal)
                        throw new InvalidDataException(UiLanguage.T("Резервная копия слишком большая.", "Backup is too large."));
                    if (isCore || isPackage)
                    {
                        if (entry.FullName != name || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000 ||
                            (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                            throw new InvalidDataException(UiLanguage.T("Недопустимая запись программы в архиве.", "Invalid program entry in archive."));
                        ReadBinary(entry, name, programExtraction, extractExecutable, extractPackages);
                    }
                    else if (isPluginBackup)
                    {
                        byte[] bytes;
                        using (Stream content = entry.Open()) bytes = PluginPackageStore.ReadBackupBytes(content);
                        if (bytes.Length != entry.Length) throw new InvalidDataException(UiLanguage.T("Неполная копия данных плагинов.", "Incomplete plugin data backup."));
                        if (stage != null) File.WriteAllBytes(Path.Combine(stage, "plugin-recovery.json"), bytes);
                    }
                    else if (name == "apps.json")
                    {
                        using (Stream content = entry.Open()) restored = ReadAppConfig(content);
                    }
                    else if (name == "reminders.json")
                    {
                        using (Stream content = entry.Open()) reminders = ReadReminders(content, entry.Length);
                    }
                    else if (name == "Collections/collections.json")
                    {
                        using (Stream content = entry.Open())
                            collections = CollectionStore.ReadDocument(content);
                    }
                    else if (isCover || isWallpaper)
                    {
                        string nameOnly = Path.GetFileName(name);
                        string folder = isCover ? "Covers" : "Backgrounds";
                        string target = stage == null ? null : Path.Combine(stage, folder, nameOnly);
                        using (Stream content = entry.Open())
                        using (MemoryStream image = new MemoryStream())
                        {
                            byte[] buffer = new byte[8192];
                            int read;
                            while ((read = content.Read(buffer, 0, buffer.Length)) != 0)
                            {
                                if (image.Length + read > entryLimit)
                                    throw new InvalidDataException(UiLanguage.T("Изображение в ZIP превышает лимит.", "Image in ZIP exceeds limit."));
                                image.Write(buffer, 0, read);
                            }
                            if (image.Length != entry.Length)
                                throw new InvalidDataException(UiLanguage.T("Неполное изображение в ZIP.", "Incomplete image in ZIP."));
                            image.Position = 0;
                            CustomBackgroundStore.ValidateImage(image, Path.GetExtension(nameOnly), entryLimit);
                            if (target != null)
                            {
                                Directory.CreateDirectory(Path.GetDirectoryName(target));
                                image.Position = 0;
                                using (FileStream outFile = File.Create(target)) image.CopyTo(outFile);
                            }
                        }
                        images[name] = target;
                    }
                    else if (name.StartsWith("Shortcuts/", StringComparison.OrdinalIgnoreCase))
                    {
                        string file = Path.GetFileName(name);
                        string target = stage == null ? null : Path.Combine(stage, file);
                        using (Stream content = entry.Open())
                        {
                            if (target == null) content.CopyTo(Stream.Null);
                            else using (FileStream outFile = File.Create(target)) content.CopyTo(outFile);
                        }
                        shortcuts[name] = target;
                    }
                }
            }
            if (restored == null) throw new InvalidDataException(UiLanguage.T("Архив должен содержать apps.json.", "Archive must contain apps.json."));
            BackupComponents components = ArchiveSelection(restored, reminders, collections);
            if (restored.ArchiveComponents.HasValue)
            {
                if (Includes(components, BackupComponents.Reminders) != (reminders != null) ||
                    Includes(components, BackupComponents.Collections) != (collections != null) ||
                    Includes(components, BackupComponents.WidgetLayout) != restored.PluginSettingsIncluded ||
                    (!Includes(components, BackupComponents.WidgetLayout) &&
                        (restored.WidgetGroups != null || restored.WidgetIndicators != null ||
                            FreeCanvasLayout.SelectPositions(restored.CanvasPositions, true).Count != 0 ||
                            FreeCanvasLayout.HasMonitorWidgetPositions(restored.CanvasMonitorPositions))))
                    throw new InvalidDataException(UiLanguage.T("Состав архива не соответствует описанию.", "Archive contents do not match its description."));
                foreach (string name in entries)
                    if ((!Includes(components, BackupComponents.Backgrounds) && name.StartsWith("Backgrounds/", StringComparison.OrdinalIgnoreCase)) ||
                        (!Includes(components, BackupComponents.Covers) && name.StartsWith("Collections/Images/", StringComparison.OrdinalIgnoreCase)) ||
                        (!Includes(components, BackupComponents.PluginData) && name == PluginPackageStore.BackupArchiveEntry) ||
                        (!Includes(components, BackupComponents.Executable) && name == ExecutableEntry) ||
                        (!Includes(components, BackupComponents.Packages) && PluginPackageStore.IsPackageBackupEntry(name)))
                        throw new InvalidDataException(UiLanguage.T("В архиве есть неуказанный компонент: ", "Archive contains an undeclared component: ") + name);
            }
            else if (reminders == null)
                throw new InvalidDataException(UiLanguage.T("Архив должен содержать apps.json и reminders.json.", "Archive must contain apps.json and reminders.json."));
            // Archives created before Collections were introduced remain valid.
            // They must not overwrite or delete existing collection data.
            HashSet<string> requiredImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (collections != null)
            {
                foreach (CollectionDefinition group in collections.Collections)
                    foreach (CollectionEntry entry in group.Entries)
                        if (!String.IsNullOrEmpty(entry.CoverFile))
                            requiredImages.Add("Collections/Images/" + entry.CoverFile);
                foreach (string image in requiredImages)
                    if (!images.ContainsKey(image))
                        throw new InvalidDataException(UiLanguage.T("В архиве отсутствует обложка: ", "Cover missing from archive: ") + image);
            }
            int archivedCoverCount = 0;
            foreach (string key in images.Keys)
                if (key.StartsWith("Collections/Images/", StringComparison.OrdinalIgnoreCase))
                    archivedCoverCount++;
            if (archivedCoverCount != requiredImages.Count)
                throw new InvalidDataException(UiLanguage.T("В архиве есть обложки, не относящиеся к подборкам.", "Archive contains covers unrelated to collections."));
            if (Includes(components, BackupComponents.Backgrounds) &&
                CustomBackgroundStore.IsCustomPreset(restored.MainBackgroundPreset) &&
                !images.ContainsKey("Backgrounds/" + restored.MainBackgroundPreset.Substring(7)))
                throw new InvalidDataException(UiLanguage.T("В архиве нет выбранного пользовательского фона.", "Selected custom background missing from archive."));
            foreach (AppItem item in restored.Items)
            {
                if (item == null || String.IsNullOrWhiteSpace(item.Path))
                    throw new InvalidDataException(UiLanguage.T("Недопустимая запись приложения в архиве.", "Invalid application entry in archive."));
                if (item.Path.StartsWith("Shortcuts/", StringComparison.OrdinalIgnoreCase))
                {
                    if (!shortcuts.ContainsKey(item.Path))
                        throw new InvalidDataException(UiLanguage.T("В архиве отсутствует ярлык: ", "Shortcut missing from archive: ") + item.Path);
                    item.Path = Path.Combine(ConfigStore.ShortcutsDirectory, Path.GetFileName(item.Path));
                }
                else if (ConfigStore.IsOwnedShortcut(item.Path))
                {
                    // A raw local apps.json is not a portable backup.
                    throw new InvalidDataException(UiLanguage.T("Резервная копия содержит абсолютные пути к внутренним ярлыкам.", "Backup contains absolute paths to managed shortcuts."));
                }
            }
            return restored;
        }

        private static BackupComponents ArchiveSelection(AppConfig restored, ReminderDocument reminders, CollectionDocument collections)
        {
            if (restored.ArchiveComponents.HasValue)
            {
                BackupComponents components = (BackupComponents)restored.ArchiveComponents.Value;
                if (!Includes(components, BackupComponents.Settings) || (components & ~BackupComponents.All) != 0 ||
                    (Includes(components, BackupComponents.Covers) && !Includes(components, BackupComponents.Collections)))
                    throw new InvalidDataException(UiLanguage.T("Некорректный состав архива.", "Invalid archive composition."));
                return components;
            }
            BackupComponents legacy = BackupComponents.All;
            if (reminders == null) legacy &= ~BackupComponents.Reminders;
            if (collections == null) legacy &= ~(BackupComponents.Collections | BackupComponents.Covers);
            if (!restored.PluginSettingsIncluded && restored.WidgetGroups == null && restored.WidgetIndicators == null)
                legacy &= ~BackupComponents.WidgetLayout;
            return legacy;
        }

        internal static BackupComponents InspectComponents(string filename)
        {
            ReminderDocument reminders; Dictionary<string, string> shortcuts;
            CollectionDocument collections; Dictionary<string, string> images;
            AppConfig restored = ReadBackup(filename, null, out reminders, out shortcuts, out collections, out images);
            BackupComponents result = ArchiveSelection(restored, reminders, collections);
            using (FileStream input = File.OpenRead(filename))
            using (ZipArchive archive = new ZipArchive(input, ZipArchiveMode.Read))
            {
                if (archive.GetEntry(PluginPackageStore.BackupArchiveEntry) == null) result &= ~BackupComponents.PluginData;
                if (archive.GetEntry(ExecutableEntry) == null) result &= ~BackupComponents.Executable;
                bool packages = false;
                foreach (ZipArchiveEntry entry in archive.Entries)
                    if (PluginPackageStore.IsPackageBackupEntry(entry.FullName)) { packages = true; break; }
                if (!packages) result &= ~BackupComponents.Packages;
            }
            return result;
        }

        // Existing images may be referenced by an older .bak document. Never
        // overwrite a differently-valued image with the same internal filename.
        private static bool SameFile(string first, string second)
        {
            FileInfo a = new FileInfo(first), b = new FileInfo(second);
            if (a.Length != b.Length) return false;
            using (FileStream left = File.OpenRead(first))
            using (FileStream right = File.OpenRead(second))
            {
                byte[] x = new byte[16384], y = new byte[16384];
                int read;
                while ((read = left.Read(x, 0, x.Length)) > 0)
                {
                    int consumed = 0;
                    while (consumed < read)
                    {
                        int chunk = right.Read(y, consumed, read - consumed);
                        if (chunk == 0) return false;
                        consumed += chunk;
                    }
                    for (int i = 0; i < read; i++)
                        if (x[i] != y[i]) return false;
                }
                return right.ReadByte() == -1;
            }
        }

        private static void RollbackFile(string original, string active, bool existedBefore, List<Exception> errors)
        {
            try
            {
                if (existedBefore)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(active));
                    File.Copy(original, active, true);
                }
                else if (File.Exists(active)) File.Delete(active);
            }
            catch (Exception ex)
            {
                errors.Add(new IOException(UiLanguage.T("Не удалось восстановить ", "Could not restore ") + active + ": " + ex.Message, ex));
            }
        }

        public static string RestoreAll(string filename, string selectedBackupRoot = null)
        {
            return RestoreSelected(filename, selectedBackupRoot, BackupComponents.All);
        }

        internal static string RestoreSelected(string filename, string selectedBackupRoot, BackupComponents selected)
        {
            string stage = Path.Combine(Path.GetTempPath(), "AppShelfRestore_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try
            {
                ReminderDocument reminders;
                Dictionary<string, string> shortcuts;
                CollectionDocument collections;
                Dictionary<string, string> images;
                AppConfig restored = ReadBackup(filename, stage, out reminders, out shortcuts,
                    out collections, out images);
                selected &= ArchiveSelection(restored, reminders, collections);
                if (!Includes(selected, BackupComponents.Collections)) selected &= ~BackupComponents.Covers;
                bool restoreSettings = Includes(selected, BackupComponents.Settings);
                bool restoreWidgets = Includes(selected, BackupComponents.WidgetLayout);
                bool restoreBackgrounds = Includes(selected, BackupComponents.Backgrounds);
                bool restoreCovers = Includes(selected, BackupComponents.Covers);
                bool restoreConfig = restoreSettings || restoreWidgets || restoreBackgrounds;
                if (!Includes(selected, BackupComponents.Reminders)) reminders = null;
                // A full restore replaces reminder rows; never do that in a
                // connected profile where a cloud deletion may be resurrected.
                if(reminders!=null) RequireNoSyncBindingForReminderReplace();
                if (!Includes(selected, BackupComponents.Collections)) collections = null;
                if (!restoreSettings) shortcuts.Clear();
                if (!Includes(selected, BackupComponents.PluginData))
                    File.Delete(Path.Combine(stage, "plugin-recovery.json"));

                string currentWarning; bool currentSafe;
                AppConfig current = ConfigStore.Load(out currentWarning, out currentSafe);
                if (!currentSafe && restoreConfig && (!restoreSettings || !restoreBackgrounds ||
                    (!restoreWidgets && File.Exists(ConfigStore.PluginSettingsPath))))
                    throw new InvalidDataException(UiLanguage.T("Для выборочного восстановления нужны читаемые текущие настройки: ", "Selective restore requires readable current settings: ") + currentWarning);
                // Never apply external image paths from an imported archive.
                restored.BackgroundRotation = currentSafe ? current.BackgroundRotation : null;
                // Keep the backup policy local and preserve every unselected component.
                if (currentSafe)
                {
                    List<PluginWidgetGroupConfig> groups = restored.WidgetGroups;
                    List<PluginWidgetPlacementConfig> indicators = restored.WidgetIndicators;
                    string background = restored.MainBackgroundPreset;
                    Dictionary<string, FreeCanvasRect> archivePositions = restored.CanvasPositions;
                    var archiveMonitorPositions = restored.CanvasMonitorPositions;
                    var archiveSharedMonitors = restored.CanvasSharedMonitors;
                    int? archiveGridStep = restored.CanvasGridStep;
                    bool canvasInitialized = restoreSettings ? restored.CanvasInitialized : current.CanvasInitialized;
                    int archiveStep = FreeCanvasLayout.NormalizeStep(archiveGridStep);
                    int currentStep = FreeCanvasLayout.NormalizeStep(current.CanvasGridStep);
                    int targetStep = restoreSettings ? archiveStep : currentStep;
                    string viewportMode = restoreSettings ? restored.CanvasViewportMode : current.CanvasViewportMode;
                    if (!restoreSettings) restored = current.Copy();
                    PluginSettingsDocument.Capture(current).Apply(restored);
                    if (restoreWidgets) { restored.WidgetGroups = groups; restored.WidgetIndicators = indicators; }
                    restored.CanvasPositions = FreeCanvasLayout.MergePositions(
                        restoreSettings ? archivePositions : current.CanvasPositions, restoreSettings ? archiveStep : currentStep,
                        restoreWidgets ? archivePositions : current.CanvasPositions, restoreWidgets ? archiveStep : currentStep, targetStep);
                    restored.CanvasMonitorPositions = FreeCanvasLayout.MergeMonitorPositions(
                        restoreSettings ? archiveMonitorPositions : current.CanvasMonitorPositions,
                        restoreSettings ? archivePositions : current.CanvasPositions, restoreSettings ? archiveStep : currentStep,
                        restoreWidgets ? archiveMonitorPositions : current.CanvasMonitorPositions,
                        restoreWidgets ? archivePositions : current.CanvasPositions, restoreWidgets ? archiveStep : currentStep, targetStep);
                    restored.CanvasGridStep = restoreSettings ? archiveGridStep : current.CanvasGridStep;
                    if (restoreSettings) restored.CanvasSharedMonitors = archiveSharedMonitors;
                    restored.CanvasInitialized = canvasInitialized;
                    restored.CanvasViewportMode = viewportMode;
                    restored.MainBackgroundPreset = restoreBackgrounds ? background : current.MainBackgroundPreset;
                }
                 if (!restoreCovers && collections != null)
                {
                    string collectionWarning; bool canSave;
                    CollectionDocument local = CollectionStore.Load(out collectionWarning, out canSave);
                    if (!canSave) throw new InvalidDataException(collectionWarning);
                    foreach (CollectionDefinition group in collections.Collections)
                    {
                        CollectionDefinition old = local.Collections.Find(delegate(CollectionDefinition g) { return g.Id == group.Id; });
                        foreach (CollectionEntry entry in group.Entries)
                        {
                            CollectionEntry previous = old == null ? null : old.Entries.Find(delegate(CollectionEntry e) { return e.Id == entry.Id; });
                            entry.CoverFile = previous == null ? null : previous.CoverFile;
                        }
                    }
                }
                // Preflight explicit repair BEFORE opening the live database
                // for any safety ZIP. Even a read-only SQLite connection can
                // initialize a shared-memory sidecar if an unresolved WAL exists.
                bool databaseBackend=ReminderStore.UsesProfileDatabase;
                bool repairDatabase=databaseBackend&&reminders!=null&&ReminderStore.CanRecoverProfile();

                // Save the current state before touching it. Never delete prior backups.
                Directory.CreateDirectory(ConfigStore.DirectoryPath);
                // Current releases use the user-selected location. The no-argument
                // API stays available for legacy callers and isolated test fixtures.
                string safetyRoot = String.IsNullOrWhiteSpace(selectedBackupRoot)
                    ? Path.Combine(ConfigStore.DirectoryPath, "Backups")
                    : Path.Combine(BackupAutomation.ValidateRoot(selectedBackupRoot), "BeforeRestore");
                string backupDir = Path.Combine(safetyRoot,
                    "before-restore-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                Directory.CreateDirectory(backupDir);
                // Keep the complete valid profile even for a selective restore.
                // If a damaged document is the reason for restoring, the raw safety
                // copies below are still made; do not require a valid portable ZIP.
                if (currentSafe&&!repairDatabase)
                {
                    string reminderWarning; bool reminderSafe;
                    ReminderDocument currentReminders = ReminderStore.ReadPersisted(out reminderWarning, out reminderSafe);
                    string collectionWarning; bool collectionSafe;
                    CollectionDocument localCollections = CollectionStore.Load(out collectionWarning, out collectionSafe);
                    if (reminderSafe && collectionSafe)
                    {
                        BackupComponents safetyComponents = BackupComponents.All;
                        bool missingCover = false;
                        foreach (CollectionDefinition group in localCollections.Collections)
                            foreach (CollectionEntry entry in group.Entries)
                                if (!String.IsNullOrEmpty(entry.CoverFile) &&
                                    !File.Exists(CollectionStore.CoverPath(entry.CoverFile))) missingCover = true;
                        bool missingBackground = CustomBackgroundStore.IsCustomPreset(current.MainBackgroundPreset) &&
                            !File.Exists(CustomBackgroundStore.FilePath(current.MainBackgroundPreset));
                        // A missing asset can be the very reason for restoring.
                        // Preserve all existing assets as raw files and the original
                        // JSON below; never let a known missing asset block repair.
                        if (missingCover || missingBackground)
                        {
                            if (missingCover) safetyComponents &= ~BackupComponents.Covers;
                            if (missingBackground) safetyComponents &= ~BackupComponents.Backgrounds;
                            string[] assetFolders = { CollectionStore.ImagesPath, CustomBackgroundStore.DirectoryPath };
                            string[] assetTargets = { "Collections/Images", "Backgrounds" };
                            for (int i = 0; i < assetFolders.Length; i++)
                            {
                                if (!Directory.Exists(assetFolders[i])) continue;
                                string target = Path.Combine(backupDir, assetTargets[i]);
                                Directory.CreateDirectory(target);
                                foreach (string file in Directory.GetFiles(assetFolders[i]))
                                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0)
                                        File.Copy(file, Path.Combine(target, Path.GetFileName(file)), false);
                            }
                            File.WriteAllText(Path.Combine(backupDir, "missing-assets.txt"),
                                UiLanguage.T("Некоторые ссылки ведут на отсутствующие файлы. Существующие изображения и исходные JSON сохранены отдельно.", "Some links point to missing files. Existing images and original JSON files have been saved separately."));
                        }
                        ExportSelected(Path.Combine(backupDir, "AppShelf-before-restore.zip"), current,
                            currentReminders, CurrentExecutable(), safetyComponents);
                    }
                }
                List<string> documents = new List<string> { "apps.json", "apps.json.bak", "reminders.json",
                    "reminders.json.bak", "Collections/collections.json",
                    "Collections/collections.json.bak", ConfigStore.PluginSettingsName,
                    ConfigStore.PluginSettingsName + ".bak" };
                string reminderSnapshot=null;
                if(databaseBackend)
                {
                    documents.Remove("reminders.json"); documents.Remove("reminders.json.bak");
                    if(reminders!=null&&!repairDatabase)
                    {
                        reminderSnapshot=Path.Combine(backupDir,"reminders.sqlite");
                        ReminderStore.CreateProfileSnapshot(reminderSnapshot);
                    }
                }
                string recovered = Path.Combine(stage, "plugin-recovery.json");
                string recoveredPath = null;
                if (File.Exists(recovered))
                {
                    recoveredPath = new PluginPackageStore(ConfigStore.DirectoryPath).RecoveredPath();
                    documents.Add(PluginPackageStore.RecoveredRelativePath);
                }
                HashSet<string> savedDocuments = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string name in documents)
                {
                    string active = Path.Combine(ConfigStore.DirectoryPath, name);
                    try
                    {
                        string safeDestination = Path.Combine(backupDir, name);
                        Directory.CreateDirectory(Path.GetDirectoryName(safeDestination));
                        File.Copy(active, safeDestination);
                        savedDocuments.Add(name);
                    }
                    catch (FileNotFoundException) { }
                    // A profile upgraded from an older version may not have
                    // the Collections directory at all. This is not an error.
                    catch (DirectoryNotFoundException)
                    {
                        if (Directory.Exists(Path.GetDirectoryName(active))) throw;
                    }
                }
                HashSet<string> savedShortcuts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (Directory.Exists(ConfigStore.ShortcutsDirectory))
                {
                    string beforeShortcuts = Path.Combine(backupDir, "Shortcuts");
                    Directory.CreateDirectory(beforeShortcuts);
                    foreach (string file in Directory.GetFiles(ConfigStore.ShortcutsDirectory, "*", SearchOption.TopDirectoryOnly))
                    {
                        File.Copy(file, Path.Combine(beforeShortcuts, Path.GetFileName(file)), true);
                        savedShortcuts.Add(Path.GetFileName(file));
                    }
                }
                Directory.CreateDirectory(ConfigStore.ShortcutsDirectory);
                List<string> retiredShortcuts = ConfigStore.RetiredShortcutCandidates();
                List<string> newImages = new List<string>();
                bool remindersCommitted=false;
                try
                {
                    if (collections != null)
                    {
                        Directory.CreateDirectory(CollectionStore.ImagesPath);
                        foreach (KeyValuePair<string, string> item in images)
                        {
                            if (!restoreCovers || !item.Key.StartsWith("Collections/Images/", StringComparison.OrdinalIgnoreCase))
                                continue;
                            string destination = CollectionStore.CoverPath(Path.GetFileName(item.Key));
                            if (File.Exists(destination))
                            {
                                if (!SameFile(item.Value, destination))
                                    throw new InvalidDataException(UiLanguage.T("Конфликт обложки в локальной папке: ", "Cover conflict in local folder: ") +
                                        Path.GetFileName(destination) + UiLanguage.T(". Существующий файл сохранён.", ". Existing file retained."));
                            }
                            else
                            {
                                CustomBackgroundStore.CopyImageFile(item.Value, destination, false);
                                newImages.Add(destination);
                            }
                        }
                    }
                    foreach (KeyValuePair<string, string> item in images)
                    {
                        if (!restoreBackgrounds || !item.Key.StartsWith("Backgrounds/", StringComparison.OrdinalIgnoreCase))
                            continue;
                        Directory.CreateDirectory(CustomBackgroundStore.DirectoryPath);
                        string preset = "custom:" + Path.GetFileName(item.Key);
                        string destination = CustomBackgroundStore.FilePath(preset);
                        if (destination == null)
                            throw new InvalidDataException(UiLanguage.T("Недопустимое имя пользовательского фона.", "Invalid custom background name."));
                        if (File.Exists(destination))
                        {
                            if (!SameFile(item.Value, destination))
                                throw new InvalidDataException(UiLanguage.T("Конфликт пользовательского фона: ", "Custom background conflict: ") +
                                    Path.GetFileName(destination));
                        }
                        else
                        {
                            CustomBackgroundStore.CopyImageFile(item.Value, destination, false);
                            newImages.Add(destination);
                        }
                    }
                    foreach (KeyValuePair<string, string> item in shortcuts)
                        File.Copy(item.Value, Path.Combine(ConfigStore.ShortcutsDirectory,
                            Path.GetFileName(item.Key)), true);
                    // Archive import never grants backup consent or changes the local destination.
                    restored.BackupDirectory = !String.IsNullOrWhiteSpace(selectedBackupRoot)
                        ? BackupAutomation.ValidateRoot(selectedBackupRoot) : (currentSafe ? current.BackupDirectory : null);
                    restored.AutomaticBackupsEnabled = currentSafe && BackupAutomation.AutomaticEnabled(current);
                    restored.BackupBeforeUpdateEnabled = currentSafe ? current.BackupBeforeUpdateEnabled : true;
                    if (currentSafe)
                    {
                        restored.AutomaticBackupDays = current.AutomaticBackupDays;
                        restored.AutomaticBackupKeep = current.AutomaticBackupKeep;
                        restored.AutomaticBackupQuotaMb = current.AutomaticBackupQuotaMb;
                    }
                    if (restoreConfig) ConfigStore.Save(restored, false);
                    if (reminders != null) reminders.HoldRestoredReminders(HoldInboxOnPortableRestore());
                    if (reminders != null&&!repairDatabase)
                    {
                        ReminderStore.Save(reminders);
                        remindersCommitted=true;
                    }
                    if (collections != null) CollectionStore.Save(collections);
                    if (recoveredPath != null)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(recoveredPath));
                        File.Copy(recovered, recoveredPath, true);
                    }
                    // Repair is the last commit. Until then the missing/corrupt
                    // database remains untouched and other components can roll back.
                    if(repairDatabase) ReminderStore.RecoverProfile(reminders,backupDir);
                }
                catch (Exception importError)
                {
                    // Every component gets a rollback attempt, even if an earlier one failed.
                    List<Exception> rollbackErrors = new List<Exception>();
                    foreach (string name in documents)
                    {
                        bool touched = name.StartsWith("apps.json", StringComparison.OrdinalIgnoreCase) ||
                            name.StartsWith(ConfigStore.PluginSettingsName, StringComparison.OrdinalIgnoreCase) ? restoreConfig :
                            name.StartsWith("reminders.json", StringComparison.OrdinalIgnoreCase) ? reminders != null :
                            name.StartsWith("Collections/", StringComparison.OrdinalIgnoreCase) ? collections != null : recoveredPath != null;
                        if (touched) RollbackFile(Path.Combine(backupDir, name), Path.Combine(ConfigStore.DirectoryPath, name),
                            savedDocuments.Contains(name), rollbackErrors);
                    }
                    string oldShortcuts = Path.Combine(backupDir, "Shortcuts");
                    foreach (KeyValuePair<string, string> item in shortcuts)
                    {
                        string shortcutFileName = Path.GetFileName(item.Key);
                        string active = Path.Combine(ConfigStore.ShortcutsDirectory, shortcutFileName);
                        string original = Path.Combine(oldShortcuts, shortcutFileName);
                        RollbackFile(original, active, savedShortcuts.Contains(shortcutFileName), rollbackErrors);
                    }
                    foreach (string image in newImages)
                    {
                        try { if (File.Exists(image)) File.Delete(image); }
                        catch (Exception error) { rollbackErrors.Add(
                            new IOException(UiLanguage.T("Не удалось удалить новый файл изображения: ", "Could not delete new image file: ") + image, error)); }
                    }
                    if(databaseBackend&&remindersCommitted)
                    {
                        try { ReminderStore.RestoreProfileSnapshot(reminderSnapshot); }
                        catch(Exception error) { rollbackErrors.Add(new IOException("Reminder database rollback failed: "+error.Message,error)); }
                    }
                    foreach (Exception error in rollbackErrors) ConfigStore.Log(error);
                    throw new BackupRestoreException(importError, rollbackErrors, backupDir);
                }
                // Pruning must not run between the writes of a multi-file restore.
                if (restoreSettings) ConfigStore.CleanupRetiredShortcuts(retiredShortcuts);
                return backupDir;
            }
            finally
            {
                try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { }
            }
        }
    }


    // All automatic backups use the existing validated portable ZIP format.
    // The chosen root is deliberately outside the live AppShelf data and EXE trees.
    internal static class BackupAutomation
    {
        internal static readonly object Gate = new object();
        internal const int DefaultKeepDaily = 7;
        internal const int KeepUpdates = 3;
        internal const int DefaultQuotaMb = 1024;

        private static bool Inside(string candidate, string directory)
        {
            string root = Path.GetFullPath(directory).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            string value = Path.GetFullPath(candidate).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            return value.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }

        internal static string ValidateRoot(string directory)
        {
            if (String.IsNullOrWhiteSpace(directory))
                throw new InvalidOperationException(UiLanguage.T("Выбери папку для резервных копий.", "Select a backup folder."));
            if (!Path.IsPathRooted(directory))
                throw new InvalidOperationException(UiLanguage.T("Папка резервных копий должна иметь абсолютный путь.", "Backup folder must have an absolute path."));
            string full = Path.GetFullPath(directory.Trim()).TrimEnd('\\', '/');
            if (full.Length == 0 || Path.GetPathRoot(full).TrimEnd('\\', '/') ==
                full.TrimEnd('\\', '/'))
                throw new InvalidOperationException(UiLanguage.T("Нельзя сохранять копии в корень диска.", "Backups cannot be stored at the root of a drive."));
            string data = Path.GetFullPath(ConfigStore.DirectoryPath);
            string isolatedBackups = Path.Combine(data, "Backups");
            bool isolated = AppProfile.IsCustomDataDirectory &&
                (String.Equals(full, isolatedBackups, StringComparison.OrdinalIgnoreCase) ||
                 Inside(full, isolatedBackups));
            if (AppProfile.IsCustomDataDirectory && !isolated)
                throw new InvalidOperationException(UiLanguage.T("Резервные копии тестового профиля должны находиться в его каталоге Backups.", "Test-profile backups must stay inside its Backups folder."));
            if (Inside(full, data) && !isolated)
                throw new InvalidOperationException(UiLanguage.T("Папка копий не должна пересекаться с папкой данных AppShelf.", "Backup folder must not overlap with AppShelf data folder."));
            if (Inside(data, full))
                throw new InvalidOperationException(UiLanguage.T("Папка копий не должна пересекаться с папкой данных AppShelf.", "Backup folder must not overlap with AppShelf data folder."));
            if (AppProfile.IsCustomDataDirectory && ContainsReparsePoint(full))
                throw new InvalidOperationException(UiLanguage.T("Папка копий не должна быть junction или символической ссылкой.", "Backup folder must not be a junction or symbolic link."));
            string exe = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName);
            if (Inside(full, exe) || Inside(exe, full))
                throw new InvalidOperationException(UiLanguage.T("Папка копий не должна пересекаться с папкой программы.", "Backup folder must not overlap with program folder."));
            return full;
        }

        private static bool ContainsReparsePoint(string path)
        {
            try
            {
                string current = Path.GetFullPath(path).TrimEnd('\\', '/');
                while (!String.IsNullOrEmpty(current))
                {
                    if (Directory.Exists(current) &&
                        (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        return true;
                    DirectoryInfo parent = Directory.GetParent(current);
                    if (parent == null) break;
                    string next = parent.FullName;
                    if (next.Length >= current.Length) break; // Never loop on "C:" / drive-relative paths.
                    current = next.Length == 3 && next[1] == ':' ? next : next.TrimEnd('\\', '/');
                }
            }
            catch (Exception error) { ConfigStore.Log(error); return true; }
            return false;
        }

        internal static bool AutomaticEnabled(AppConfig config)
        {
            return config != null && !String.IsNullOrWhiteSpace(config.BackupDirectory) &&
                config.AutomaticBackupsEnabled != false;
        }

        internal static bool BeforeUpdateEnabled(AppConfig config)
        {
            return AutomaticEnabled(config) && config.BackupBeforeUpdateEnabled != false;
        }

        internal static int IntervalDays(AppConfig config)
        {
            return config != null && config.AutomaticBackupDays == 7 ? 7 : 1;
        }

        internal static int KeepDaily(AppConfig config)
        {
            return config != null && (config.AutomaticBackupKeep == 3 ||
                config.AutomaticBackupKeep == 14) ? config.AutomaticBackupKeep : DefaultKeepDaily;
        }

        internal static int QuotaMb(AppConfig config)
        {
            return config != null && (config.AutomaticBackupQuotaMb == 512 ||
                config.AutomaticBackupQuotaMb == 2048 ||
                config.AutomaticBackupQuotaMb == 4096)
                ? config.AutomaticBackupQuotaMb : DefaultQuotaMb;
        }

        private static void ReadSavedDocuments(out AppConfig config, out ReminderDocument reminders, bool full = false)
        {
            string settingsWarning, reminderWarning;
            bool settingsSafe, remindersSafe;
            config = ConfigStore.Load(out settingsWarning, out settingsSafe);
            reminders = ReminderStore.ReadPersisted(out reminderWarning, out remindersSafe);
            if (!settingsSafe || (!remindersSafe && (full || config.BackupReminders != false)))
                throw new InvalidDataException(UiLanguage.T("Нельзя создавать копию из повреждённых данных: ", "Cannot back up corrupt data: ") +
                    (settingsWarning ?? "") + " " + (reminderWarning ?? ""));
        }

        private static void AddSignatureFiles(List<string> files, string directory)
        {
            if (!Directory.Exists(directory)) return;
            foreach (string file in Directory.GetFiles(directory, "*", SearchOption.TopDirectoryOnly))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0)
                    files.Add(file);
            }
        }

        // Include only files exported into ZIP; never scan arbitrary AppData or backup roots.
        internal static string DataSignature()
        {
            return DataSignatureFor(false);
        }

        private static string DataSignatureFor(bool full)
        {
            string root = ConfigStore.DirectoryPath;
            string warning; bool canSave;
            AppConfig policy = ConfigStore.Load(out warning, out canSave);
            if (!canSave) throw new InvalidDataException(UiLanguage.T("Не удалось прочитать настройки копирования.", "Could not read backup settings."));
            BackupComponents selected = full ? BackupComponents.All : BackupStore.SelectedComponents(policy);
            List<string> files = new List<string>();
            files.Add(Path.Combine(root, "apps.json"));
            files.Add(ConfigStore.PluginSettingsPath);
            bool includeReminders=BackupStore.Includes(selected, BackupComponents.Reminders);
            if(includeReminders&&!ReminderStore.UsesProfileDatabase) files.Add(Path.Combine(root,"reminders.json"));
            if (BackupStore.Includes(selected, BackupComponents.Collections)) files.Add(Path.Combine(root, "Collections", "collections.json"));
            AddSignatureFiles(files, ConfigStore.ShortcutsDirectory);
            if (BackupStore.Includes(selected, BackupComponents.Covers)) AddSignatureFiles(files, CollectionStore.ImagesPath);
            if (BackupStore.Includes(selected, BackupComponents.Backgrounds)) AddSignatureFiles(files, CustomBackgroundStore.DirectoryPath);
            files.Sort(StringComparer.OrdinalIgnoreCase);
            StringBuilder info = new StringBuilder();
            foreach (string file in files)
            {
                info.Append(file.Substring(root.Length)).Append('|');
                FileInfo item = new FileInfo(file);
                if (item.Exists)
                {
                    // apps.json can be rewritten with identical content when the
                    // window closes. Hash documents (and small files) so that
                    // timestamp-only writes do not create duplicate backups.
                    if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                        item.Length <= 2L * 1024L * 1024L)
                    {
                        using (SHA256 fileHash = SHA256.Create())
                        using (FileStream input = File.OpenRead(file))
                            info.Append(Convert.ToBase64String(fileHash.ComputeHash(input)));
                    }
                    else info.Append(item.Length).Append('|').Append(item.LastWriteTimeUtc.Ticks);
                }
                else info.Append("missing");
                info.Append('\n');
            }
            PluginPackageStore pluginStore = new PluginPackageStore(root);
            byte[] pluginBackup = BackupStore.Includes(selected, BackupComponents.PluginData) ? pluginStore.CaptureBackup() : null;
            if(includeReminders&&ReminderStore.UsesProfileDatabase)
                info.Append("reminders|").Append(ReminderStore.ProfileSignature()).Append('\n');
            info.Append("components|").Append((int)selected).Append('\n');
            if (BackupStore.Includes(selected, BackupComponents.Packages)) info.Append(pluginStore.PackageSignature());
            string executable = BackupStore.CurrentExecutable();
            if (BackupStore.Includes(selected, BackupComponents.Executable) && executable != null)
                info.Append("program|").Append(Sha256File(executable)).Append('\n');
            if (pluginBackup != null)
                using (SHA256 hash = SHA256.Create())
                    info.Append("plugins|").Append(Convert.ToBase64String(hash.ComputeHash(pluginBackup))).Append('\n');
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(
                    Encoding.UTF8.GetBytes(info.ToString()))).Replace("-", "").ToLowerInvariant();
        }

        private static FileInfo[] ValidDailyCopies(string folder)
        {
            if (!Directory.Exists(folder)) return new FileInfo[0];
            List<FileInfo> files = new List<FileInfo>();
            foreach (string path in Directory.GetFiles(folder, "*.zip", SearchOption.TopDirectoryOnly))
            {
                FileInfo info = new FileInfo(path);
                // Only manage archives written by AppShelf, never unrelated user files.
                // Cloud on-demand files may be reparse-point placeholders; deleting a
                // file placeholder deletes that entry, not an arbitrary target folder.
                if (Regex.IsMatch(info.Name, @"\AAppShelf-\d{8}-\d{6}-[0-9a-f]{6}\.zip\z",
                    RegexOptions.IgnoreCase))
                    files.Add(info);
            }
            files.Sort(delegate(FileInfo a, FileInfo b) { return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc); });
            return files.ToArray();
        }

        internal static DateTime LastDaily(string root)
        {
            if (String.IsNullOrWhiteSpace(root)) return DateTime.MinValue;
            FileInfo[] backups = ValidDailyCopies(Path.Combine(root, "Automatic"));
            return backups.Length == 0 ? DateTime.MinValue : backups[0].LastWriteTime;
        }

        internal static string LastError(string root)
        {
            if (String.IsNullOrWhiteSpace(root)) return null;
            string path = Path.Combine(root, "Automatic", ".last-error");
            try { return File.Exists(path) ? File.ReadAllText(path) : null; }
            catch (Exception error) { ConfigStore.Log(error); return null; }
        }

        internal static void RecordError(string root, Exception error)
        {
            if (String.IsNullOrWhiteSpace(root)) return;
            try
            {
                string folder = Path.Combine(ValidateRoot(root), "Automatic");
                if (!Directory.Exists(folder)) return;
                File.WriteAllText(Path.Combine(folder, ".last-error"),
                    DateTime.Now.ToString("dd.MM.yyyy HH:mm") + ": " + error.Message);
            }
            catch (Exception exception) { ConfigStore.Log(exception); }
        }

        private static long FileLength(string file)
        {
            return File.Exists(file) ? new FileInfo(file).Length : 0;
        }

        private static long GroupSize(string folder)
        {
            long length = 0;
            if (!Directory.Exists(folder)) return 0;
            foreach (string file in Directory.GetFiles(folder, "*", SearchOption.TopDirectoryOnly))
                length += FileLength(file);
            return length;
        }

        private sealed class Retained
        {
            internal string Path;
            internal DateTime Utc;
            internal long Size;
            internal bool Folder;
            internal bool Protected;
        }

        private static List<Retained> EnumerateBackups(string root, AppConfig config)
        {
            List<Retained> entries = new List<Retained>();
            string daily = Path.Combine(root, "Automatic");
            FileInfo[] files = ValidDailyCopies(daily);
            for (int index = 0; index < files.Length; index++)
            {
                entries.Add(new Retained { Path = files[index].FullName,
                    Utc = files[index].LastWriteTimeUtc, Size = files[index].Length,
                    Protected = index == 0 });
            }
            string updates = Path.Combine(root, "BeforeUpdate");
            if (Directory.Exists(updates))
            {
                List<DirectoryInfo> groups = new List<DirectoryInfo>();
                foreach (string path in Directory.GetDirectories(updates, "*", SearchOption.TopDirectoryOnly))
                {
                    DirectoryInfo directory = new DirectoryInfo(path);
                    if ((directory.Attributes & FileAttributes.ReparsePoint) == 0 &&
                        IsCompletedUpdateSet(directory))
                        groups.Add(directory);
                }
                groups.Sort(delegate(DirectoryInfo a, DirectoryInfo b) {
                    return b.CreationTimeUtc.CompareTo(a.CreationTimeUtc);
                });
                for (int index = 0; index < groups.Count; index++)
                {
                    entries.Add(new Retained { Path = groups[index].FullName,
                        Utc = groups[index].CreationTimeUtc, Size = GroupSize(groups[index].FullName),
                        Folder = true, Protected = index == 0 });
                }
            }
            return entries;
        }

        // Old releases atomically renamed their folders. New sets use a distinct
        // suffix and a completion marker instead: cloud clients can open a new
        // EXE without FILE_SHARE_DELETE and prevent renaming its parent folder.
        private const string UpdateSetMarker = ".complete";
        private const string UpdateSetMarkerText = "AppShelf backup complete v1";

        private static bool IsUpdateSetName(string name)
        {
            return Regex.IsMatch(name,
                @"\A(?:\d{8}-\d{6}-v\d+\.\d+\.\d+(?:-beta\.[1-9]\d*)?-to-\d+\.\d+\.\d+(?:-beta\.[1-9]\d*)?|legacy-\d{8}-\d{6})-[0-9a-f]{6}(?:-set)?\z",
                RegexOptions.IgnoreCase);
        }

        private static bool IsCompletedUpdateSet(DirectoryInfo directory)
        {
            if (!IsUpdateSetName(directory.Name)) return false;
            if (!directory.Name.EndsWith("-set", StringComparison.OrdinalIgnoreCase))
                return true; // Atomic publication by older AppShelf versions.
            string marker = Path.Combine(directory.FullName, UpdateSetMarker);
            // File.Exists also returns false on access errors. Only a genuinely
            // missing marker is incomplete; an unreadable marker is preserved.
            try
            {
                return String.Equals(File.ReadAllText(marker), UpdateSetMarkerText,
                    StringComparison.Ordinal);
            }
            catch (FileNotFoundException) { return false; }
        }

        private static void CompleteUpdateSet(string folder)
        {
            // All payload streams are already closed and hashes verified.
            // No rename or deletion of a payload is needed to publish the set.
            string marker = Path.Combine(folder, UpdateSetMarker);
            using (FileStream output = new FileStream(marker, FileMode.CreateNew,
                FileAccess.Write, FileShare.Read))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(UpdateSetMarkerText);
                output.Write(bytes, 0, bytes.Length);
                output.Flush(true);
            }
        }

        // An interrupted shutdown may leave only temporary ZIPs or an unpublished
        // pre-update folder. Clean our own stale staging entries, not user archives.
        private static void CleanupStaleTemps(string root)
        {
            DateTime cutoff = DateTime.UtcNow.AddDays(-1);
            string daily = Path.Combine(root, "Automatic");
            if (Directory.Exists(daily))
                foreach (string file in Directory.GetFiles(daily, "*.tmp", SearchOption.TopDirectoryOnly))
                    try
                    {
                        if (File.GetLastWriteTimeUtc(file) < cutoff) File.Delete(file);
                    }
                    catch (Exception error) { ConfigStore.Log(error); }
            string beforeUpdate = Path.Combine(root, "BeforeUpdate");
            if (Directory.Exists(beforeUpdate))
                foreach (string folder in Directory.GetDirectories(beforeUpdate, ".tmp-*",
                    SearchOption.TopDirectoryOnly))
                    try
                    {
                        DirectoryInfo info = new DirectoryInfo(folder);
                        if ((info.Attributes & FileAttributes.ReparsePoint) == 0 &&
                            info.CreationTimeUtc < cutoff &&
                            (Regex.IsMatch(info.Name, @"\A\.tmp-\d{8}-\d{6}-v", RegexOptions.IgnoreCase) ||
                             Regex.IsMatch(info.Name, @"\A\.tmp-legacy-\d{8}-\d{6}-", RegexOptions.IgnoreCase)))
                            Directory.Delete(folder, true);
                    }
                    catch (Exception error) { ConfigStore.Log(error); }
            if (Directory.Exists(beforeUpdate))
                foreach (string folder in Directory.GetDirectories(beforeUpdate, "*-set",
                    SearchOption.TopDirectoryOnly))
                    try
                    {
                        DirectoryInfo info = new DirectoryInfo(folder);
                        if ((info.Attributes & FileAttributes.ReparsePoint) == 0 &&
                            info.CreationTimeUtc < cutoff && IsUpdateSetName(info.Name) &&
                            !IsCompletedUpdateSet(info))
                            Directory.Delete(folder, true);
                    }
                    catch (Exception error) { ConfigStore.Log(error); }
        }

        // Keep one known-good copy in each class. Never touch Manual or BeforeRestore.
        private static void Prune(string root, AppConfig config)
        {
            List<Retained> entries = EnumerateBackups(root, config);
            int dailyCount = 0, updateCount = 0;
            foreach (Retained entry in entries) if (entry.Folder) updateCount++; else dailyCount++;
            List<Retained> oldest = new List<Retained>(entries);
            oldest.Sort(delegate(Retained a, Retained b) { return a.Utc.CompareTo(b.Utc); });
            foreach (Retained entry in oldest)
            {
                bool exceed = entry.Folder ? updateCount > KeepUpdates : dailyCount > KeepDaily(config);
                if (!exceed || entry.Protected) continue;
                try
                {
                    if (entry.Folder) Directory.Delete(entry.Path, true); else File.Delete(entry.Path);
                    entries.Remove(entry);
                    if (entry.Folder) updateCount--; else dailyCount--;
                }
                catch (Exception error) { ConfigStore.Log(error); }
            }
            long total = 0;
            foreach (Retained entry in entries) total += entry.Size;
            long quota = QuotaMb(config) * 1024L * 1024L;
            foreach (Retained entry in oldest)
            {
                if (total <= quota) break;
                if (entry.Protected || !entries.Contains(entry)) continue;
                try
                {
                    if (entry.Folder) Directory.Delete(entry.Path, true); else File.Delete(entry.Path);
                    total -= entry.Size;
                    entries.Remove(entry);
                }
                catch (Exception error) { ConfigStore.Log(error); }
            }
        }

        internal static bool CreateAutomatic(AppConfig config)
        {
            if (!AutomaticEnabled(config) || String.IsNullOrWhiteSpace(config.BackupDirectory))
                return false;
            lock (Gate)
            {
                string root = ValidateRoot(config.BackupDirectory);
                CleanupStaleTemps(root);
                string daily = Path.Combine(root, "Automatic");
                Directory.CreateDirectory(daily);
                FileInfo[] files = ValidDailyCopies(daily);
                if (files.Length > 0 && DateTime.UtcNow - files[0].LastWriteTimeUtc <
                    TimeSpan.FromDays(IntervalDays(config))) return false;
                string before = DataSignature();
                string stamp = Path.Combine(daily, ".last-signature");
                if (files.Length > 0 && File.Exists(stamp) &&
                    String.Equals(File.ReadAllText(stamp).Trim(), before,
                        StringComparison.OrdinalIgnoreCase)) return false;

                string filename = Path.Combine(daily, "AppShelf-" +
                    DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" +
                    Guid.NewGuid().ToString("N").Substring(0, 6) + ".zip");
                try
                {
                    AppConfig savedConfig;
                    ReminderDocument savedReminders;
                    ReadSavedDocuments(out savedConfig, out savedReminders);
                    BackupStore.ExportAll(filename, savedConfig, savedReminders);
                    if (!String.Equals(before, DataSignature(), StringComparison.Ordinal))
                        throw new IOException(UiLanguage.T("Данные изменились во время создания резервной копии.", "Data changed during backup creation."));
                }
                catch
                {
                    try { if (File.Exists(filename)) File.Delete(filename); } catch { }
                    throw;
                }
                try
                {
                    File.WriteAllText(stamp, before);
                    string errorFile = Path.Combine(daily, ".last-error");
                    if (File.Exists(errorFile)) File.Delete(errorFile);
                }
                catch (Exception error) { ConfigStore.Log(error); }
                try { Prune(root, config); }
                catch (Exception error) { ConfigStore.Log(error); }
                return true;
            }
        }

        private static string Sha256File(string file)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream input = File.OpenRead(file))
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
        }

        // The first transition from 2.22.0 still runs its old updater, which
        // creates .previous beside the EXE. Preserve it in the chosen backup
        // folder and remove the adjacent file only after verified copy.
        internal static string MigrateLegacyPreviousExe(AppConfig config, string currentExe)
        {
            if (config == null || String.IsNullOrWhiteSpace(config.BackupDirectory)) return null;
            lock (Gate)
            {
                string legacy = currentExe + ".previous";
                if (!File.Exists(legacy)) return null;
                string root = ValidateRoot(config.BackupDirectory);
                CleanupStaleTemps(root);
                string parent = Path.Combine(root, "BeforeUpdate");
                Directory.CreateDirectory(parent);
                string id = "legacy-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" +
                    Guid.NewGuid().ToString("N").Substring(0, 6);
                string destination = Path.Combine(parent, id + "-set");
                Directory.CreateDirectory(destination);
                bool completed = false;
                try
                {
                    string candidate = Path.Combine(destination, "AppShelf-previous.exe");
                    string originalHash = Sha256File(legacy);
                    File.Copy(legacy, candidate, false);
                    if (!String.Equals(originalHash, Sha256File(candidate),
                        StringComparison.OrdinalIgnoreCase))
                        throw new IOException(UiLanguage.T("Не удалось проверить прежнюю копию EXE.", "Could not verify previous EXE backup."));
                    CompleteUpdateSet(destination);
                    completed = true;
                    // If another process changed the original, preserve it.
                    try
                    {
                        if (File.Exists(legacy) &&
                            String.Equals(Sha256File(legacy), originalHash,
                                StringComparison.OrdinalIgnoreCase))
                            File.Delete(legacy);
                    }
                    catch (Exception error) { ConfigStore.Log(error); }
                    try { Prune(root, config); }
                    catch (Exception error) { ConfigStore.Log(error); }
                    return destination;
                }
                finally
                {
                    try { if (!completed && Directory.Exists(destination)) Directory.Delete(destination, true); }
                    catch (Exception error) { ConfigStore.Log(error); }
                }
            }
        }

        private sealed class BackupDataChangedException : IOException
        {
            internal BackupDataChangedException()
                : base(UiLanguage.T("Данные изменились во время резервного копирования.", "Data changed during backup.")) { }
        }

        internal static string CreateBeforeUpdate(AppConfig config,
            string oldExecutable, string installedVersion, string newVersion)
        {
            // Retry only concurrent data changes, not disk-full, access or hash errors.
            for (int attempt = 1; ; attempt++)
            {
                try { return CreateBeforeUpdateOnce(config, oldExecutable, installedVersion, newVersion); }
                catch (BackupDataChangedException)
                {
                    if (attempt >= 3) throw;
                    Thread.Sleep(attempt * 1000);
                }
            }
        }

        private static string CreateBeforeUpdateOnce(AppConfig config,
            string oldExecutable, string installedVersion, string newVersion)
        {
            lock (Gate)
            {
                string root = ValidateRoot(config.BackupDirectory);
                CleanupStaleTemps(root);
                string baseFolder = Path.Combine(root, "BeforeUpdate");
                Directory.CreateDirectory(baseFolder);
                string name = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-v" +
                    installedVersion + "-to-" + newVersion + "-" +
                    Guid.NewGuid().ToString("N").Substring(0, 6);
                string result = Path.Combine(baseFolder, name + "-set");
                Directory.CreateDirectory(result);
                bool completed = false;
                try
                {
                    string before = DataSignatureFor(true);
                    string archive = Path.Combine(result, "AppShelf-data.zip");
                    AppConfig savedConfig;
                    ReminderDocument savedReminders;
                    ReadSavedDocuments(out savedConfig, out savedReminders, true);
                    BackupStore.ExportSelected(archive, savedConfig, savedReminders, BackupStore.CurrentExecutable(), BackupComponents.All);
                    if (!String.Equals(before, DataSignatureFor(true), StringComparison.Ordinal))
                        throw new BackupDataChangedException();
                    string executable = Path.Combine(result, "AppShelf-" + installedVersion + ".exe");
                    File.Copy(oldExecutable, executable, false);
                    if (!String.Equals(Sha256File(executable), Sha256File(oldExecutable),
                        StringComparison.OrdinalIgnoreCase))
                        throw new IOException(UiLanguage.T("Копия исполняемого файла не прошла проверку.", "Executable backup failed verification."));
                    CompleteUpdateSet(result);
                    completed = true;
                }
                finally
                {
                    try { if (!completed && Directory.Exists(result)) Directory.Delete(result, true); }
                    catch (Exception error) { ConfigStore.Log(error); }
                }
                try { Prune(root, config); }
                catch (Exception error) { ConfigStore.Log(error); }
                return result;
            }
        }
    }

    public sealed partial class MainWindow
    {
        private DispatcherTimer _automaticBackupTimer;
        private bool _automaticBackupInProgress;
        private bool _legacyBackupMigrationRunning;

        private void StartAutomaticBackupMonitor()
        {
            if (_automaticBackupTimer != null) return;
            _automaticBackupTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(3) };
            _automaticBackupTimer.Tick += delegate
            {
                _automaticBackupTimer.Interval = TimeSpan.FromMinutes(30);
                QueueAutomaticBackup();
                MigrateLegacyExeIfPossible();
            };
            _automaticBackupTimer.Start();
        }

        private async void QueueAutomaticBackup()
        {
            if (_automaticBackupInProgress || !_canSave || !_remindersCanSave ||
                !BackupAutomation.AutomaticEnabled(_config) ||
                String.IsNullOrWhiteSpace(_config.BackupDirectory) ||
                Dispatcher.HasShutdownStarted) return;
            _automaticBackupInProgress = true;
            try
            {
                // Capture only the policy on the UI thread. Validated persisted
                // documents are loaded and compressed entirely in the worker.
                AppConfig policy = _config.Copy();
                await Task.Run(delegate { BackupAutomation.CreateAutomatic(policy); });
            }
            catch (Exception error)
            {
                ConfigStore.Log(error);
                BackupAutomation.RecordError(_config == null ? null : _config.BackupDirectory, error);
            }
            finally { _automaticBackupInProgress = false; }
        }

        private async void MigrateLegacyExeIfPossible()
        {
            if (_legacyBackupMigrationRunning || !BackupAutomation.AutomaticEnabled(_config) ||
                Dispatcher.HasShutdownStarted) return;
            _legacyBackupMigrationRunning = true;
            try
            {
                AppConfig policy = _config.Copy();
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                await Task.Run(delegate {
                    BackupAutomation.MigrateLegacyPreviousExe(policy, exe);
                });
            }
            catch (Exception error) { ConfigStore.Log(error); }
            finally { _legacyBackupMigrationRunning = false; }
        }

        // The configured root is shared by daily, pre-update and pre-restore backups.
        private string PickBackupFolder(Window owner, string initial)
        {
            using (Forms.FolderBrowserDialog picker = new Forms.FolderBrowserDialog())
            {
                picker.Description = UiLanguage.T("Выбери папку для резервных копий AppShelf (можно Dropbox или OneDrive).", "Choose an AppShelf backup folder (Dropbox or OneDrive can be used).");
                picker.ShowNewFolderButton = true;
                picker.SelectedPath = !String.IsNullOrWhiteSpace(initial) &&
                    Directory.Exists(initial) ? initial :
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (picker.ShowDialog() != Forms.DialogResult.OK) return null;
                try
                {
                    return BackupAutomation.ValidateRoot(picker.SelectedPath);
                }
                catch (Exception error)
                {
                    MessageBox.Show(owner, UiLanguage.T("Не удалось выбрать папку копий:\n", "Could not select backup folder:\n") + error.Message,
                        "AppShelf", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return null;
                }
            }
        }

        private bool SelectBackupDirectory(Window owner)
        {
            string chosen = PickBackupFolder(owner, _config.BackupDirectory);
            if (chosen == null) return false;
            AppConfig pending = _config.Copy();
            pending.BackupDirectory = chosen;
            if (!SaveConfigChanges(pending)) return false;
            MigrateLegacyExeIfPossible();
            return true;
        }

        private bool EnsureBackupDirectory(Window owner)
        {
            if (String.IsNullOrWhiteSpace(_config.BackupDirectory))
                return SelectBackupDirectory(owner);
            try
            {
                BackupAutomation.ValidateRoot(_config.BackupDirectory);
                return true;
            }
            catch (Exception error)
            {
                MessageBox.Show(owner, UiLanguage.T("Папка резервных копий недоступна или выбрана неправильно:\n", "Backup folder is unavailable or invalid:\n") +
                    error.Message, "AppShelf", MessageBoxButton.OK, MessageBoxImage.Warning);
                return SelectBackupDirectory(owner);
            }
        }

        private BackupComponents? _pendingRestoreComponents;

        private string RestoreBackup(string filename)
        {
            BackupComponents components = _pendingRestoreComponents ?? BackupComponents.All;
            _pendingRestoreComponents = null;
            if (_collectionsWindow != null)
                throw new InvalidOperationException(UiLanguage.T("Закрой окно «Подборки» перед восстановлением архива.", "Close Collections before restoring the archive."));
            bool couldSaveConfig = _canSave;
            bool couldSaveReminders = _remindersCanSave;
            bool placementTimerWasEnabled = _windowPlacementSaveTimer != null && _windowPlacementSaveTimer.IsEnabled;
            bool remindersTimerWasEnabled = _remindersTimer != null && _remindersTimer.IsEnabled;
            bool restored = false;
            bool rollbackIncomplete = false;

            // Block stale callbacks as well as Closing while imported data is on disk.
            _canSave = false;
            _remindersCanSave = false;
            if (_windowPlacementSaveTimer != null) _windowPlacementSaveTimer.Stop();
            if (_remindersTimer != null) _remindersTimer.Stop();
            try
            {
                string safetyCopy = BackupStore.RestoreSelected(filename, _config.BackupDirectory, components);
                restored = true;
                return safetyCopy;
            }
            catch (BackupRestoreException error)
            {
                rollbackIncomplete = error.RollbackErrors.Count != 0;
                throw;
            }
            finally
            {
                // Success or an incomplete rollback must not allow stale in-memory saves.
                if (!restored && !rollbackIncomplete)
                {
                    _canSave = couldSaveConfig;
                    _remindersCanSave = couldSaveReminders;
                    if (placementTimerWasEnabled) _windowPlacementSaveTimer.Start();
                    if (remindersTimerWasEnabled) _remindersTimer.Start();
                }
            }
        }

        private bool CompleteZipRestore(string filename, Window dialog)
        {
            try
            {
                string safetyCopy = RestoreBackup(filename);
                MessageBox.Show(dialog, UiLanguage.T("Восстановление завершено. Запусти AppShelf заново.\n", "Restore complete. Restart AppShelf.\n") +
                    UiLanguage.T("Предыдущие файлы сохранены в:\n", "Previous files are saved in:\n") + safetyCopy, "AppShelf",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                if (!Object.ReferenceEquals(dialog, this)) dialog.Close();
                _explicitExitRequested = true;
                Close();
                return true;
            }
            catch (Exception ex)
            {
                ShowError(UiLanguage.T("Не удалось восстановить данные. Текущие файлы проверь в папке резервных копий.", "Could not restore data. Check current files in the backup folder."), ex);
                return false;
            }
        }

        private static readonly BackupComponents[] BackupItems = {
            BackupComponents.Settings, BackupComponents.Reminders, BackupComponents.Collections,
            BackupComponents.Covers, BackupComponents.Backgrounds, BackupComponents.WidgetLayout,
            BackupComponents.Executable, BackupComponents.Packages, BackupComponents.PluginData
        };
        private static readonly string[] BackupItemTitles = {
            UiLanguage.T("Основные настройки, ярлыки и группы", "Main settings, shortcuts and groups"), UiLanguage.T("Напоминания", "Reminders"), UiLanguage.T("Подборки", "Collections"), UiLanguage.T("Обложки подборок", "Collection covers"),
            UiLanguage.T("Пользовательские обои", "Custom wallpapers"), UiLanguage.T("Настройки раскладки виджетов", "Widget layout settings"), "AppShelf.exe",
            UiLanguage.T("Установленные пакеты плагинов", "Installed plugin packages"), UiLanguage.T("Разрешённые данные плагинов", "Authorized plugin data")
        };

        private sealed class BackupChoice
        {
            internal readonly StackPanel Panel = new StackPanel();
            private readonly Dictionary<BackupComponents, CheckBox> boxes = new Dictionary<BackupComponents, CheckBox>();
            private readonly Dictionary<BackupComponents, long> sizes;
            private readonly BackupComponents available;
            private readonly bool required;
            private readonly TextBlock total;

            internal BackupChoice(BackupComponents allowed, BackupComponents initial, bool settingsRequired,
                Dictionary<BackupComponents, long> estimates)
            {
                available = allowed; required = settingsRequired; sizes = estimates;
                for (int i = 0; i < BackupItems.Length; i++)
                {
                    BackupComponents item = BackupItems[i];
                    if (!BackupStore.Includes(allowed, item)) continue;
                    DockPanel row = new DockPanel { Margin = new Thickness(0, 3, 0, 3), LastChildFill = true };
                    long length;
                    if (sizes != null && sizes.TryGetValue(item, out length))
                    {
                        TextBlock size = new TextBlock { Text = length < 0 ? UiLanguage.T("н/д", "n/a") : FormatBytes(length),
                            Foreground = FluentUi.Secondary, Margin = new Thickness(6, 0, 0, 0),
                            VerticalAlignment = VerticalAlignment.Center };
                        DockPanel.SetDock(size, Dock.Right); row.Children.Add(size);
                    }
                    CheckBox box = new CheckBox { Content = BackupItemTitles[i], Foreground = FluentUi.Foreground,
                        IsChecked = BackupStore.Includes(initial, item), IsEnabled = !(required && item == BackupComponents.Settings) };
                    if (required && item == BackupComponents.Settings) box.IsChecked = true;
                    boxes.Add(item, box); row.Children.Add(box); Panel.Children.Add(row);
                    box.Checked += delegate { Refresh(); }; box.Unchecked += delegate { Refresh(); };
                }
                StackPanel commands = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 4) };
                Button all = ActionButton(UiLanguage.T("Выбрать всё", "Select all"), false);
                all.Margin = new Thickness(0, 0, 6, 0);
                all.Click += delegate { Set(available); };
                Button minimum = ActionButton(required ? UiLanguage.T("Минимальный набор", "Minimum selection") : UiLanguage.T("Снять выбор", "Clear selection"), false);
                minimum.Margin = new Thickness(0);
                minimum.Click += delegate { Set(required ? BackupComponents.Settings : (BackupComponents)0); };
                commands.Children.Add(all); commands.Children.Add(minimum); Panel.Children.Add(commands);
                total = new TextBlock { Foreground = FluentUi.Secondary, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 8) };
                Panel.Children.Add(total);
                Refresh();
            }

            internal BackupComponents Selected
            {
                get
                {
                    BackupComponents selected = 0;
                    foreach (KeyValuePair<BackupComponents, CheckBox> pair in boxes)
                        if (pair.Value.IsChecked == true) selected |= pair.Key;
                    if (!BackupStore.Includes(selected, BackupComponents.Collections)) selected &= ~BackupComponents.Covers;
                    return selected;
                }
            }

            private void Set(BackupComponents selected)
            {
                foreach (KeyValuePair<BackupComponents, CheckBox> pair in boxes)
                    pair.Value.IsChecked = BackupStore.Includes(selected, pair.Key) || (required && pair.Key == BackupComponents.Settings);
                Refresh();
            }

            private static string FormatBytes(long bytes)
            {
                if (bytes < 1024) return bytes + UiLanguage.T(" Б", " B");
                if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#") + UiLanguage.T(" КБ", " KB");
                return (bytes / (1024.0 * 1024)).ToString("0.##") + UiLanguage.T(" МБ", " MB");
            }

            private void Refresh()
            {
                CheckBox covers;
                if (boxes.TryGetValue(BackupComponents.Covers, out covers))
                    covers.IsEnabled = BackupStore.Includes(Selected, BackupComponents.Collections);
                if (total == null) return;
                if (sizes == null) { total.Visibility = Visibility.Collapsed; return; }
                long size = 0; bool unknown = false;
                foreach (KeyValuePair<BackupComponents, long> pair in sizes)
                    if (BackupStore.Includes(Selected, pair.Key))
                    { if (pair.Value < 0) unknown = true; else size += pair.Value; }
                total.Text = UiLanguage.T("Оценка до сжатия: ", "Estimated size before compression: ") + FormatBytes(size) + (unknown ? UiLanguage.T(" + компоненты неизвестного размера", " + components of unknown size") : "");
            }
        }

        private BackupComponents? ChooseBackupComponents(Window owner, BackupComponents allowed,
            BackupComponents initial, bool export, Dictionary<BackupComponents, long> sizes)
        {
            Window choice = new Window { Owner = owner, Title = export ? UiLanguage.T("Состав резервной копии", "Backup contents") : UiLanguage.T("Компоненты восстановления", "Restore components"),
                Width = 500, Height = 580, MinWidth = 440, MinHeight = 340, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            FluentUi.PrepareWindow(choice);
            ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            StackPanel panel = new StackPanel { Margin = new Thickness(18) };
            scroll.Content = panel; choice.Content = scroll;
            TextBlock note = Text(export
                ? UiLanguage.T("Основные настройки обязательны. Обложки включаются только вместе с подборками.", "Main settings are required. Covers are included only with collections.")
                : UiLanguage.T("Невыбранные компоненты останутся без изменений. Программы извлекаются отдельно; данные плагинов только подготавливаются к восстановлению.", "Unselected components will remain unchanged. Programs are extracted separately; plugin data is only prepared for restoration."),
                12, MutedBrush);
            note.TextWrapping = TextWrapping.Wrap; panel.Children.Add(note);
            BackupChoice picker = new BackupChoice(allowed, initial, export, sizes);
            panel.Children.Add(picker.Panel);
            Button proceed = ActionButton(export ? UiLanguage.T("Продолжить…", "Continue…") : UiLanguage.T("Восстановить выбранное…", "Restore selected…"), true);
            proceed.Click += delegate { if (picker.Selected != 0) choice.DialogResult = true; };
            panel.Children.Add(proceed);
            return choice.ShowDialog() == true ? (BackupComponents?)picker.Selected : null;
        }

        private CheckBox BackupAutomaticSwitch()
        {
            return new CheckBox
            {
                Content = UiLanguage.T("Включить автоматическое резервное копирование", "Enable automatic backups"),
                Tag = "BackupAutomaticEnabled",
                IsChecked = BackupAutomation.AutomaticEnabled(_config),
                Foreground = WhiteBrush, Margin = new Thickness(0, 6, 0, 8)
            };
        }

        private Action<AppConfig> BackupSchedule(StackPanel options)
        {
            CheckBox beforeUpdate = new CheckBox
            {
                Content = UiLanguage.T("Создавать копии перед обновлением AppShelf и плагинов", "Create backups before AppShelf and plugin updates"),
                Tag = "BackupBeforeUpdateEnabled", IsChecked = _config.BackupBeforeUpdateEnabled != false,
                Foreground = WhiteBrush, Margin = new Thickness(0, 6, 0, 8)
            };

            TextBlock cadenceLabel = Text(UiLanguage.T("Периодичность", "Frequency"), 12, MutedBrush);
            cadenceLabel.Margin = new Thickness(0, 3, 0, 4);

            ComboBox cadence = new ComboBox { MinHeight = 30, Margin = new Thickness(0, 0, 0, 8) };
            cadence.Items.Add(UiLanguage.T("Раз в сутки", "Once a day"));
            cadence.Items.Add(UiLanguage.T("Раз в неделю", "Once a week"));
            cadence.SelectedIndex = BackupAutomation.IntervalDays(_config) == 7 ? 1 : 0;

            TextBlock countLabel = Text(UiLanguage.T("Количество ежедневных архивов", "Number of daily archives"), 12, MutedBrush);
            countLabel.Margin = new Thickness(0, 3, 0, 4);

            ComboBox count = new ComboBox { MinHeight = 30, Margin = new Thickness(0, 0, 0, 8) };
            count.Items.Add("3"); count.Items.Add("7"); count.Items.Add("14");
            count.SelectedIndex = BackupAutomation.KeepDaily(_config) == 3 ? 0 :
                BackupAutomation.KeepDaily(_config) == 14 ? 2 : 1;

            TextBlock quotaLabel = Text(UiLanguage.T("Лимит автоматических копий и копий перед обновлением", "Limit for automatic and pre-update backups"), 12, MutedBrush);
            quotaLabel.TextWrapping = TextWrapping.Wrap;
            quotaLabel.Margin = new Thickness(0, 3, 0, 4);

            ComboBox quota = new ComboBox { MinHeight = 30, Margin = new Thickness(0, 0, 0, 8) };
            quota.Items.Add(UiLanguage.T("512 МБ", "512 MB")); quota.Items.Add(UiLanguage.T("1 ГБ", "1 GB"));
            quota.Items.Add(UiLanguage.T("2 ГБ", "2 GB")); quota.Items.Add(UiLanguage.T("4 ГБ", "4 GB"));
            int currentQuota = BackupAutomation.QuotaMb(_config);
            quota.SelectedIndex = currentQuota == 512 ? 0 : currentQuota == 2048 ? 2 :
                currentQuota == 4096 ? 3 : 1;
            foreach (ComboBox field in new[] { cadence, count, quota }) FluentUi.StyleComboBox(field);

            foreach (UIElement item in new UIElement[] { beforeUpdate, cadenceLabel, cadence, countLabel, count, quotaLabel, quota })
                options.Children.Add(item);
            return delegate(AppConfig pending)
            {
                pending.BackupBeforeUpdateEnabled = beforeUpdate.IsChecked == true;
                pending.AutomaticBackupDays = cadence.SelectedIndex == 1 ? 7 : 1;
                pending.AutomaticBackupKeep = count.SelectedIndex == 0 ? 3 :
                    count.SelectedIndex == 2 ? 14 : 7;
                pending.AutomaticBackupQuotaMb = quota.SelectedIndex == 0 ? 512 :
                    quota.SelectedIndex == 2 ? 2048 : quota.SelectedIndex == 3 ? 4096 : 1024;
            };
        }

        private static bool SameBackupPolicy(AppConfig a, AppConfig b)
        {
            return a.BackupDirectory == b.BackupDirectory &&
                a.AutomaticBackupsEnabled == b.AutomaticBackupsEnabled &&
                a.BackupBeforeUpdateEnabled == b.BackupBeforeUpdateEnabled &&
                a.AutomaticBackupDays == b.AutomaticBackupDays &&
                a.AutomaticBackupKeep == b.AutomaticBackupKeep &&
                a.AutomaticBackupQuotaMb == b.AutomaticBackupQuotaMb &&
                BackupStore.SelectedComponents(a) == BackupStore.SelectedComponents(b);
        }

        private StackPanel SettingsBackups(Window owner, out Func<bool> validate, out Func<AppConfig, bool> apply)
        {
            // No file scans or directory writes when the user just opens Settings.
            StackPanel panel = new StackPanel();
            CheckBox automatic = BackupAutomaticSwitch();
            panel.Children.Add(automatic);
            StackPanel options = new StackPanel { Tag = "SettingsBackupOptions" };
            TextBlock location = Text("", 12, MutedBrush);
            location.TextWrapping = TextWrapping.Wrap;
            location.Margin = new Thickness(0, 2, 0, 6);
            string folder = _config.BackupDirectory;
            BackupComponents selected = BackupStore.SelectedComponents(_config);
            Button choose = ActionButton(UiLanguage.T("Выбрать папку копий…", "Choose backup folder…"), false);
            choose.HorizontalAlignment = HorizontalAlignment.Left;
            Action refresh = delegate {
                options.Visibility = automatic.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                location.Text = String.IsNullOrWhiteSpace(folder) ? UiLanguage.T("Папка не выбрана", "No folder selected") : folder;
            };
            choose.Click += delegate {
                string path = PickBackupFolder(owner, folder);
                if (path != null) { folder = path; refresh(); }
            };
            options.Children.Add(location);
            options.Children.Add(choose);
            Action<AppConfig> applySchedule = BackupSchedule(options);
            Button composition = ActionButton(UiLanguage.T("Состав архива…", "Backup contents…"), false);
            composition.HorizontalAlignment = HorizontalAlignment.Left;
            composition.Click += delegate {
                BackupComponents? result = ChooseBackupComponents(owner, BackupComponents.All,
                    selected, true, BackupStore.EstimateSizes(_config, _reminderDocument));
                if (result.HasValue) selected = result.Value;
            };
            options.Children.Add(composition);
            TextBlock warning = Text(UiLanguage.T("ZIP не шифруется. Проверьте состав архива, особенно данные приватных плагинов.",
                "ZIP files are not encrypted. Review the contents, especially private plugin data."), 12, MutedBrush);
            warning.TextWrapping = TextWrapping.Wrap;
            warning.Margin = new Thickness(0, 4, 0, 12);
            options.Children.Add(warning);
            automatic.Checked += delegate { refresh(); };
            automatic.Unchecked += delegate { refresh(); };
            panel.Children.Add(options);
            refresh();
            bool dirty = false;
            bool wasEnabled = automatic.IsChecked == true;
            string oldFolder = folder;
            BackupComponents oldSelection = selected;
            foreach (UIElement item in options.Children)
            {
                ComboBox field = item as ComboBox;
                if (field != null) field.SelectionChanged += delegate { dirty = true; };
                CheckBox box = item as CheckBox;
                if (box != null) { box.Checked += delegate { dirty = true; }; box.Unchecked += delegate { dirty = true; }; }
            }
            validate = delegate {
                dirty = dirty || automatic.IsChecked != wasEnabled || oldFolder != folder || selected != oldSelection;
                if (!dirty || automatic.IsChecked != true) return true;
                if (String.IsNullOrWhiteSpace(folder)) folder = PickBackupFolder(owner, folder);
                refresh();
                if (String.IsNullOrWhiteSpace(folder)) return false;
                try { folder = BackupAutomation.ValidateRoot(folder); return true; }
                catch (Exception error) { ShowError(UiLanguage.T("Проверьте папку резервных копий.", "Check the backup folder."), error); return false; }
            };
            apply = delegate(AppConfig pending) {
                if (!dirty) return false;
                pending.AutomaticBackupsEnabled = automatic.IsChecked == true;
                pending.BackupDirectory = folder;
                applySchedule(pending);
                BackupStore.ApplyPolicy(pending, selected);
                return true;
            };
            return panel;
        }

        private void ShowBackupMenuWindow() { ShowBackupMenuWindow(this, null); }

        private void ShowBackupMenuWindow(Window owner, Action<string> deferRestore)
        {
            Window dialog = new Window
            {
                Title = UiLanguage.T("AppShelf — резервные копии", "AppShelf — Backups"), Owner = owner,
                Width = 530, Height = 445, MinWidth = 440, MinHeight = 380,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            FluentUi.PrepareWindow(dialog);
            ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            FluentUi.StyleSettingsScroll(scroll);
            StackPanel layout = new StackPanel { Margin = new Thickness(22) };
            scroll.Content = layout;
            dialog.Content = scroll;
            TextBlock title = Text(UiLanguage.T("Резервные копии", "Backups"), 23, WhiteBrush);
            title.FontWeight = FontWeights.Bold;
            layout.Children.Add(title);
            TextBlock note = Text(UiLanguage.T("Выберите состав ручного ZIP. При восстановлении можно выбрать компоненты из архива. Программы не запускаются автоматически. Журнал ошибок не экспортируется.", "Choose what to include in a manual ZIP backup. During restore, you can select components from the archive. Programs are not run automatically. Error logs are not exported."), 12, MutedBrush);
            note.TextWrapping = TextWrapping.Wrap;
            note.Margin = new Thickness(0, 7, 0, 13);
            // Keep the compact status visible even when every group is collapsed.
            title.Margin = new Thickness(0, 0, 0, 12);
            TextBlock configuredFolder = Text("", 12, WhiteBrush);
            configuredFolder.TextWrapping = TextWrapping.Wrap;
            configuredFolder.Margin = new Thickness(0, 0, 0, 7);
            layout.Children.Add(configuredFolder);
            TextBlock lastBackup = Text("", 12, MutedBrush);
            lastBackup.TextWrapping = TextWrapping.Wrap;
            lastBackup.Margin = new Thickness(0, 0, 0, 10);
            layout.Children.Add(lastBackup);
            TextBlock backupStatus = Text("", 12, MutedBrush);
            backupStatus.TextWrapping = TextWrapping.Wrap;
            backupStatus.Margin = new Thickness(0, 0, 0, 8);
            layout.Children.Add(backupStatus);
            backupStatus.Visibility = Visibility.Collapsed;
            Action refreshInfo = delegate
            {
                configuredFolder.Text = UiLanguage.T("Папка: ", "Folder: ") + (String.IsNullOrWhiteSpace(_config.BackupDirectory)
                    ? UiLanguage.T("не выбрана", "not selected") : _config.BackupDirectory);
                DateTime recent = DateTime.MinValue;
                try { recent = BackupAutomation.LastDaily(_config.BackupDirectory); }
                catch (Exception error) { ConfigStore.Log(error); }
                lastBackup.Text = recent == DateTime.MinValue
                    ? UiLanguage.T("Ежедневных копий пока нет.", "No daily backups yet.")
                    : UiLanguage.T("Последняя ежедневная копия: ", "Last daily backup: ") + recent.ToString("dd.MM.yyyy HH:mm");
                string lastIssue = BackupAutomation.LastError(_config.BackupDirectory);
                backupStatus.Text = String.IsNullOrWhiteSpace(lastIssue) ? "" :
                    UiLanguage.T("Последняя ошибка: ", "Last error: ") + lastIssue;
                if (!String.IsNullOrWhiteSpace(_config.BackupDirectory))
                {
                    try
                    {
                        DriveInfo drive = new DriveInfo(Path.GetPathRoot(_config.BackupDirectory));
                        if (drive.IsReady)
                            backupStatus.Text += UiLanguage.T("\nСвободно на диске: ", "\nFree disk space: ") +
                                (drive.AvailableFreeSpace / (1024L * 1024L)) + UiLanguage.T(" МБ.", " MB.");
                    }
                    catch (Exception) { /* Network/cloud folder may not expose drive metrics. */ }
                }
                backupStatus.Text = backupStatus.Text.Trim();
                backupStatus.Visibility = String.IsNullOrWhiteSpace(backupStatus.Text)
                    ? Visibility.Collapsed : Visibility.Visible;
            };
            refreshInfo();
            Button chooseFolder = ActionButton(UiLanguage.T("Выбрать папку копий…", "Choose backup folder…"), false);
            chooseFolder.Click += delegate { if (SelectBackupDirectory(dialog)) refreshInfo(); };

            CheckBox automatic = BackupAutomaticSwitch();
            StackPanel automaticOptions = new StackPanel { Tag = "BackupAutomaticOptions" };
            automaticOptions.Children.Add(chooseFolder);
            Action<AppConfig> applySchedule = BackupSchedule(automaticOptions);
            TextBlock compositionTitle = Text(UiLanguage.T("Состав автоматических копий", "Automatic backup contents"), 13, WhiteBrush);
            compositionTitle.Margin = new Thickness(0, 6, 0, 4);
            BackupChoice automaticChoice = new BackupChoice(BackupComponents.All, BackupStore.SelectedComponents(_config),
                true, BackupStore.EstimateSizes(_config, _reminderDocument));
            TextBlock privateWarning = Text(UiLanguage.T("В архив попадут и приватные плагины. ZIP не шифруется.", "Private plugins are included in the archive. ZIP is not encrypted."), 12, MutedBrush);
            privateWarning.TextWrapping = TextWrapping.Wrap;
            privateWarning.Margin = new Thickness(0, 0, 0, 10);
            Button savePolicy = ActionButton(UiLanguage.T("Сохранить настройки бэкапа", "Save backup settings"), false);
            savePolicy.Click += delegate
            {
                if (automatic.IsChecked == true && !EnsureBackupDirectory(dialog)) return;
                AppConfig pending = _config.Copy();
                pending.AutomaticBackupsEnabled = automatic.IsChecked == true;
                applySchedule(pending);
                BackupStore.ApplyPolicy(pending, automaticChoice.Selected);
                if (SaveConfigChanges(pending))
                {
                    refreshInfo();
                    QueueAutomaticBackup();
                    MigrateLegacyExeIfPossible();
                }
            };

            Button openBackupFolder = ActionButton(UiLanguage.T("Открыть папку резервных копий", "Open backup folder"), false);
            openBackupFolder.Click += delegate
            {
                if (!EnsureBackupDirectory(dialog)) return;
                try
                {
                    Directory.CreateDirectory(_config.BackupDirectory);
                    Process.Start(new ProcessStartInfo("explorer.exe",
                        "\"" + _config.BackupDirectory + "\"") { UseShellExecute = true });
                }
                catch (Exception error) { ShowError(UiLanguage.T("Не удалось открыть папку копий.", "Could not open backup folder."), error); }
            };

            TextBlock backupHelp = Text(
                UiLanguage.T("Ежедневные копии создаются в фоне, только если данные изменились. ", "Daily backups are created in the background only when data changes. ") +
                UiLanguage.T("Копии перед обновлением создаются только при включённой опции; технический откат обновления и страховка восстановления остаются доступны всегда. ", "Pre-update backups are created only when enabled; technical update rollback and restore safety copies are always available. ") +
                UiLanguage.T("Dropbox/OneDrive могут синхронизировать выбранную папку, но AppShelf не проверяет загрузку в облако.", "Dropbox/OneDrive can sync the selected folder, but AppShelf does not verify cloud uploads."),
                12, MutedBrush);
            backupHelp.TextWrapping = TextWrapping.Wrap;
            backupHelp.Margin = new Thickness(0, 0, 0, 12);

            Button exportAll = ActionButton(UiLanguage.T("Создать резервную копию ZIP…", "Create ZIP backup…"), true);
            exportAll.Click += delegate
            {
                if (!_canSave) { ShowSaveDisabled(); return; }
                BackupComponents? selection = ChooseBackupComponents(dialog, BackupComponents.All,
                    automaticChoice.Selected, true, BackupStore.EstimateSizes(_config, _reminderDocument));
                if (!selection.HasValue) return;
                if (!_remindersCanSave && BackupStore.Includes(selection.Value, BackupComponents.Reminders))
                { ShowSaveDisabled(); return; }
                string manualDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (!String.IsNullOrWhiteSpace(_config.BackupDirectory) && Directory.Exists(_config.BackupDirectory))
                {
                    string preferred = Path.Combine(_config.BackupDirectory, "Manual");
                    manualDirectory = Directory.Exists(preferred) ? preferred : _config.BackupDirectory;
                }
                SaveFileDialog picker = new SaveFileDialog { Title = UiLanguage.T("Экспорт AppShelf", "Export AppShelf"),
                    InitialDirectory = manualDirectory,
                    Filter = UiLanguage.T("Архив AppShelf (*.zip)|*.zip", "AppShelf archive (*.zip)|*.zip"), FileName = "AppShelf-backup-" + DateTime.Now.ToString("yyyy-MM-dd") + ".zip" };
                if (picker.ShowDialog(dialog) != true) return;
                try
                {
                    BackupStore.ExportSelected(picker.FileName, _config, _reminderDocument,
                        BackupStore.CurrentExecutable(), selection.Value);
                    MessageBox.Show(dialog, UiLanguage.T("Резервная копия сохранена:\n", "Backup saved:\n") + picker.FileName +
                        UiLanguage.T("\nРазмер ZIP: ", "\nZIP size: ") + new FileInfo(picker.FileName).Length.ToString("N0") + UiLanguage.T(" байт", " bytes"),
                        "AppShelf", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex) { ShowError(UiLanguage.T("Не удалось экспортировать данные.", "Could not export data."), ex); }
            };

            Button importAll = ActionButton(UiLanguage.T("Восстановить из ZIP…", "Restore from ZIP…"), false);
            importAll.Click += delegate
            {
                OpenFileDialog picker = new OpenFileDialog { Title = UiLanguage.T("Восстановление AppShelf", "Restore AppShelf"),
                    InitialDirectory = Directory.Exists(_config.BackupDirectory) ? _config.BackupDirectory :
                        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    Filter = UiLanguage.T("Архив AppShelf (*.zip)|*.zip", "AppShelf archive (*.zip)|*.zip") };
                if (picker.ShowDialog(dialog) != true) return;
                BackupComponents? selection;
                try
                {
                    BackupComponents available = BackupStore.InspectComponents(picker.FileName) &
                        ~(BackupComponents.Executable | BackupComponents.Packages);
                    selection = ChooseBackupComponents(dialog, available, available, false, null);
                }
                catch (Exception error) { ShowError(UiLanguage.T("Не удалось прочитать архив.", "Could not read archive."), error); return; }
                if (!selection.HasValue) return;
                if (MessageBox.Show(dialog, UiLanguage.T("Заменить выбранные компоненты содержимым архива?\n", "Replace selected components with archive contents?\n") +
                    UiLanguage.T("Перед заменой будет создана резервная копия текущих файлов.\n", "A backup of current files will be created before replacement.\n") +
                    UiLanguage.T("Данные плагинов будут доступны для отдельного восстановления в менеджере.\n", "Plugin data will be available for separate restore in the manager.\n") +
                    (deferRestore != null ? UiLanguage.T("Несохранённые изменения в настройках будут отменены; окно настроек закроется перед импортом.\n", "Unsaved settings changes will be discarded; Settings will close before import.\n") : "") +
                    UiLanguage.T("AppShelf закроется после импорта.", "AppShelf will close after import."), "AppShelf", MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                _pendingRestoreComponents = selection.Value;
                if (deferRestore != null)
                {
                    // The settings workflow must finish cancelling previews and staged
                    // wallpapers before imported files are written to disk.
                    string filename = picker.FileName;
                    dialog.Close();
                    deferRestore(filename);
                    return;
                }
                CompleteZipRestore(picker.FileName, dialog);
            };

            Button extractPrograms = ActionButton(UiLanguage.T("Извлечь программу и плагины из ZIP…", "Extract program and plugins from ZIP…"), false);
            extractPrograms.Click += async delegate
            {
                OpenFileDialog picker = new OpenFileDialog { Title = UiLanguage.T("Выберите резервную копию", "Select backup"),
                    Filter = UiLanguage.T("Архив AppShelf (*.zip)|*.zip", "AppShelf archive (*.zip)|*.zip") };
                if (picker.ShowDialog(dialog) != true) return;
                Window choice = new Window { Owner = dialog, Title = UiLanguage.T("AppShelf — Извлечение программ", "AppShelf — Extract programs"),
                    Width = 460, Height = 280, MinWidth = 400, MinHeight = 250, WindowStartupLocation = WindowStartupLocation.CenterOwner };
                FluentUi.PrepareWindow(choice);
                StackPanel options = new StackPanel { Margin = new Thickness(18) };
                choice.Content = options;
                CheckBox core = new CheckBox { Content = "AppShelf.exe", IsChecked = true, Foreground = WhiteBrush };
                CheckBox plugins = new CheckBox { Content = UiLanguage.T("Пакеты плагинов (.asplugin)", "Plugin packages (.asplugin)"), IsChecked = true,
                    Foreground = WhiteBrush, Margin = new Thickness(0, 12, 0, 12) };
                options.Children.Add(core); options.Children.Add(plugins);
                TextBlock info = Text(UiLanguage.T("Файлы будут извлечены в новую папку. Текущая программа и плагины не заменяются и не запускаются. Устанавливайте только доверенные пакеты.", "Files will be extracted to a new folder. The current program and plugins are not replaced or run. Install only trusted packages."), 12, MutedBrush);
                info.TextWrapping = TextWrapping.Wrap; options.Children.Add(info);
                Button proceed = ActionButton(UiLanguage.T("Выбрать папку и извлечь…", "Select folder and extract…"), true);
                proceed.Click += delegate { if (core.IsChecked == true || plugins.IsChecked == true) choice.DialogResult = true; };
                options.Children.Add(proceed);
                if (choice.ShowDialog() != true) return;
                using (Forms.FolderBrowserDialog folder = new Forms.FolderBrowserDialog())
                {
                    folder.Description = UiLanguage.T("Выберите папку для извлечения программы и пакетов", "Choose a folder to extract the program and packages");
                    if (folder.ShowDialog() != Forms.DialogResult.OK) return;
                    string destination = folder.SelectedPath, archive = picker.FileName;
                    bool copyCore = core.IsChecked == true, copyPlugins = plugins.IsChecked == true;
                    extractPrograms.IsEnabled = false;
                    try
                    {
                        string result = await Task.Run(delegate { return BackupStore.ExtractPrograms(archive, destination, copyCore, copyPlugins); });
                        MessageBox.Show(dialog, UiLanguage.T("Файлы извлечены:\n", "Files extracted:\n") + result + UiLanguage.T("\n\nДля установки плагинов используйте менеджер плагинов.", "\n\nUse the plugin manager to install plugins."),
                            "AppShelf", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                    catch (Exception error) { ShowError(UiLanguage.T("Не удалось извлечь программы.", "Could not extract programs."), error); }
                    finally { extractPrograms.IsEnabled = true; }
                }
            };

            Button exportRem = ActionButton(UiLanguage.T("Экспортировать напоминания в JSON…", "Export reminders to JSON…"), false);
            exportRem.Click += delegate
            {
                SaveFileDialog picker = new SaveFileDialog { Title = UiLanguage.T("Экспорт напоминаний", "Export reminders"),
                    Filter = UiLanguage.T("Напоминания (*.json)|*.json", "Reminders (*.json)|*.json"), FileName = "AppShelf-reminders.json" };
                if (picker.ShowDialog(dialog) != true) return;
                try { BackupStore.ExportReminders(picker.FileName, _reminderDocument); }
                catch (Exception ex) { ShowError(UiLanguage.T("Не удалось экспортировать напоминания.", "Could not export reminders."), ex); }
            };

            Button importRem = ActionButton(UiLanguage.T("Импортировать напоминания из JSON…", "Import reminders from JSON…"), false);
            importRem.Click += delegate
            {
                if (!_remindersCanSave) { ShowSaveDisabled(); return; }
                OpenFileDialog picker = new OpenFileDialog { Title = UiLanguage.T("Импорт напоминаний", "Import reminders"),
                    Filter = UiLanguage.T("Напоминания (*.json)|*.json", "Reminders (*.json)|*.json") };
                if (picker.ShowDialog(dialog) != true) return;
                if (MessageBox.Show(dialog, UiLanguage.T("Заменить текущие напоминания содержимым выбранного файла?", "Replace current reminders with the contents of the selected file?"),
                    "AppShelf", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                try
                {
                    ReminderDocument imported = BackupStore.ImportReminders(picker.FileName);
                    BackupStore.SaveImportedReminders(imported);
                    _reminderDocument = imported;
                    UpdateReminderChip();
                    UpdateReminderList();
                    MessageBox.Show(dialog, ReminderStore.UsesProfileDatabase
                        ? UiLanguage.T("Напоминания импортированы. Предыдущая база сохранена в резервных копиях.", "Reminders imported. The previous database was saved in backups.")
                        : UiLanguage.T("Напоминания импортированы. Старый файл сохранён рядом как reminders.json.bak.", "Reminders imported. Previous file saved alongside as reminders.json.bak."),
                        "AppShelf", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex) { ShowError(UiLanguage.T("Не удалось импортировать напоминания.", "Could not import reminders."), ex); }
            };

            Button legacyHandoff = ActionButton(UiLanguage.T("Подготовить напоминания для старой версии…", "Prepare reminders for an older version…"), false);
            legacyHandoff.Visibility = ReminderStore.UsesProfileDatabase ? Visibility.Visible : Visibility.Collapsed;
            legacyHandoff.Click += delegate
            {
                if(!_remindersCanSave) { ShowSaveDisabled(); return; }
                using(var folder=new Forms.FolderBrowserDialog())
                {
                    folder.Description=UiLanguage.T("Выбери папку для JSON и снимка SQLite.", "Choose a folder for JSON and the SQLite snapshot.");
                    folder.ShowNewFolderButton=true;
                    folder.SelectedPath=String.IsNullOrWhiteSpace(_config.BackupDirectory)?
                        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments):_config.BackupDirectory;
                    if(folder.ShowDialog()!=Forms.DialogResult.OK) return;
                    try
                    {
                        string result=BackupStore.PrepareLegacyReminderHandoff(folder.SelectedPath);
                        MessageBox.Show(dialog,UiLanguage.T("Комплект сохранён:\n", "Handoff saved:\n")+result+
                            UiLanguage.T("\n\nПеред запуском старой версии полностью закрой AppShelf, затем импортируй AppShelf-reminders.json в старой версии до работы с напоминаниями. Старые версии могут не сохранить новые поля. Сохрани снимок SQLite и прочитай README.txt. Если данные изменились после экспорта, создай новый комплект.",
                                "\n\nExit AppShelf before starting the older version, then import AppShelf-reminders.json before using reminders. Older versions may discard new fields. Keep the SQLite snapshot and read README.txt. Prepare a new handoff if data changed after export."),
                            "AppShelf",MessageBoxButton.OK,MessageBoxImage.Information);
                    }
                    catch(Exception error) { ShowError(UiLanguage.T("Не удалось подготовить напоминания для старой версии.", "Could not prepare reminders for an older version."),error); }
                }
            };

            Button openFolder = ActionButton(UiLanguage.T("Открыть папку данных AppShelf", "Open AppShelf data folder"), false);
            openFolder.Margin = new Thickness(0, 16, 0, 0);
            openFolder.Click += delegate
            {
                Directory.CreateDirectory(ConfigStore.DirectoryPath);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + ConfigStore.DirectoryPath + "\"")
                { UseShellExecute = true });
            };
            StackPanel backupRows = new StackPanel();
            Border backupFrame = new Border
            {
                Tag = "BackupSectionsFrame",
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                BorderBrush = FluentUi.Brush("#344A66"),
                Background = FluentUi.Brush("#152135"),
                Padding = new Thickness(4),
                Child = backupRows
            };
            layout.Children.Add(backupFrame);

            // Reuse the same accordion rows, arrows and selection treatment as
            // Appearance. The controls are created once; collapsing a group
            // does not discard changes or invoke any backup operation.
            Dictionary<string, Border> bodies = new Dictionary<string, Border>();
            Dictionary<string, System.Windows.Shapes.Path> arrows =
                new Dictionary<string, System.Windows.Shapes.Path>();
            Dictionary<string, Border> headers = new Dictionary<string, Border>();
            LinearGradientBrush selectedHeading = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#223751"),
                (Color)ColorConverter.ConvertFromString("#1D314A"), 0);
            selectedHeading.Freeze();
            Action<string> toggleBackupSection = delegate(string key)
            {
                bool expand = bodies[key].Visibility != Visibility.Visible;
                foreach (KeyValuePair<string, Border> part in bodies)
                {
                    bool active = expand && part.Key == key;
                    part.Value.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                    SetSettingsArrow(arrows[part.Key], active);
                    headers[part.Key].Background = active ? (Brush)selectedHeading : Brushes.Transparent;
                }
            };
            foreach (UIElement element in new UIElement[] { compositionTitle, automaticChoice.Panel, privateWarning, openBackupFolder, backupHelp })
                automaticOptions.Children.Add(element);
            Action updateAutomaticOptions = delegate
            {
                automaticOptions.Visibility = automatic.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            };
            automatic.Checked += delegate { updateAutomaticOptions(); };
            automatic.Unchecked += delegate { updateAutomaticOptions(); };
            updateAutomaticOptions();
            AddSettingsSection(backupRows, "backup-automatic", UiLanguage.T("Автоматические копии", "Automatic backups"),
                new List<UIElement> { automatic, automaticOptions, savePolicy },
                bodies, arrows, headers, toggleBackupSection);
            AddSettingsSection(backupRows, "backup-full", UiLanguage.T("Экспорт и восстановление", "Export and restore"),
                new List<UIElement> { note, exportAll, importAll, extractPrograms },
                bodies, arrows, headers, toggleBackupSection);
            AddSettingsSection(backupRows, "backup-reminders", UiLanguage.T("Только напоминания", "Reminders only"),
                new List<UIElement> { exportRem, importRem, legacyHandoff },
                bodies, arrows, headers, toggleBackupSection);
            layout.Children.Add(openFolder);
            dialog.ShowDialog();
        }
    }
}
