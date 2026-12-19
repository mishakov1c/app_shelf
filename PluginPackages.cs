// AppShelf plugin package storage. No code is loaded or executed by this layer.
// Compatible with C# 5 / .NET Framework 4.8 and .NET 8.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace AppShelf
{
    [DataContract]
    internal sealed class PluginUpdateSource
    {
        [DataMember(Name = "provider", IsRequired = true)] public string Provider { get; set; }
        [DataMember(Name = "repository", IsRequired = true)] public string Repository { get; set; }
    }

    [DataContract]
    internal sealed class PluginManifest
    {
        [DataMember(Name = "schemaVersion", IsRequired = true)] public int SchemaVersion { get; set; }
        [DataMember(Name = "apiVersion", IsRequired = true)] public int ApiVersion { get; set; }
        [DataMember(Name = "id", IsRequired = true)] public string Id { get; set; }
        [DataMember(Name = "name", IsRequired = true)] public string Name { get; set; }
        [DataMember(Name = "nameRu", EmitDefaultValue = false)] public string NameRu { get; set; }
        [DataMember(Name = "nameEn", EmitDefaultValue = false)] public string NameEn { get; set; }
        internal string DisplayName { get { return PluginPackageStore.GetDisplayName(Id, Name, NameRu, NameEn); } }
        [DataMember(Name = "version", IsRequired = true)] public string Version { get; set; }
        [DataMember(Name = "entryPoint", IsRequired = true)] public string EntryPoint { get; set; }
        [DataMember(Name = "description", EmitDefaultValue = false)] public string Description { get; set; }
        [DataMember(Name = "publisher", EmitDefaultValue = false)] public string Publisher { get; set; }
        [DataMember(Name = "capabilities", IsRequired = true)] public string[] Capabilities { get; set; }
        [DataMember(Name = "backupFiles", EmitDefaultValue = false)] public string[] BackupFiles { get; set; }
        [DataMember(Name = "update", EmitDefaultValue = false)] public PluginUpdateSource Update { get; set; }
    }

    internal sealed class InstalledPlugin
    {
        internal string Id;
        internal PluginManifest Manifest;
        internal bool Enabled;
        internal string Error;
    }

    [DataContract]
    internal sealed class PluginBackupFile
    {
        [DataMember(Name = "path", IsRequired = true)] public string Path { get; set; }
        [DataMember(Name = "base64", IsRequired = true)] public string Base64 { get; set; }
    }

    [DataContract]
    internal sealed class PluginBackupItem
    {
        [DataMember(Name = "id", IsRequired = true)] public string Id { get; set; }
        [DataMember(Name = "name", IsRequired = true)] public string Name { get; set; }
        [DataMember(Name = "version", IsRequired = true)] public string Version { get; set; }
        [DataMember(Name = "enabled", IsRequired = true)] public bool Enabled { get; set; }
        [DataMember(Name = "dataIncluded", IsRequired = true)] public bool DataIncluded { get; set; }
        [DataMember(Name = "files", IsRequired = true)] public List<PluginBackupFile> Files { get; set; }
    }

    [DataContract]
    internal sealed class PluginBackupDocument
    {
        [DataMember(Name = "schemaVersion", IsRequired = true)] public int SchemaVersion { get; set; }
        [DataMember(Name = "plugins", IsRequired = true)] public List<PluginBackupItem> Plugins { get; set; }
    }

    internal sealed class PluginPackageStore
    {
        // Standalone compatibility tests and installer helpers retain the Russian fallback.
        internal static Func<string, string, string> LocalizeText = delegate(string russian, string english) { return russian; };

        // Display metadata is independent of package identity, version and data paths.
        // Keep old packages readable; built-in aliases apply only to known legacy IDs.
        internal static string GetDisplayName(string id, string name, string nameRu = null, string nameEn = null)
        {
            string legacyDisplay = null;
            switch (id)
            {
                case "mishakov1c.clipboard": legacyDisplay = LocalizeText("Буфер обмена", "Clipboard"); break;
                case "mishakov1c.clipboard.rustpreview": legacyDisplay = LocalizeText("Буфер обмена (экспериментальный)", "Clipboard (experimental)"); break;
                case "appshelf.network": legacyDisplay = LocalizeText("Сеть", "Network"); break;
                case "appshelf.happ": legacyDisplay = "Happ"; break;
                case "example.notes": legacyDisplay = LocalizeText("Заметки (демо)", "Notes (demo)"); break;
                case "example.stocks": legacyDisplay = LocalizeText("Курсы акций (демо)", "Stock quotes (demo)"); break;
            }
            // The legacy fallback is already in the current UI language.
            string fallback = String.IsNullOrWhiteSpace(nameEn) ? (legacyDisplay ?? name ?? id) : nameEn;
            return LocalizeText(WithoutTechnicalSuffix(String.IsNullOrWhiteSpace(nameRu) ? fallback : nameRu),
                WithoutTechnicalSuffix(fallback));
        }

        private static string WithoutTechnicalSuffix(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return value;
            value = value.Trim();
            const string suffix = "Plugin";
            if (value.Length > suffix.Length && value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                string display = value.Substring(0, value.Length - suffix.Length).TrimEnd();
                if (display.Length > 0) return display;
            }
            return value;
        }

        private static bool ValidOptionalDisplayName(string value)
        {
            return value == null || (!String.IsNullOrWhiteSpace(value) && value.Length <= 100);
        }

        internal const int SchemaVersion = 1;
        internal const int ApiVersion = 1;
        internal const long MaxArchiveBytes = 128L * 1024 * 1024;
        internal const long MaxManifestBytes = 64L * 1024;
        private const int MaxEntries = 2048;
        private readonly string root;
        // All store instances in the single AppShelf process share this commit gate.
        // Never hold it during the trust dialog or while acquiring the runtime gate.
        private static readonly object CommitGate = new object();
        private string InstalledRoot { get { return Path.Combine(root, "Installed"); } }
        private string DataRoot { get { return Path.Combine(root, "Data"); } }
        private static readonly Regex IdPattern = new Regex(
            @"\A[a-z][a-z0-9-]{0,31}(?:\.[a-z][a-z0-9-]{0,31}){1,3}\z",
            RegexOptions.CultureInvariant);
        private static readonly Regex SegmentPattern = new Regex(
            @"\A[A-Za-z0-9_-][A-Za-z0-9_.-]{0,79}\z", RegexOptions.CultureInvariant);
        private static readonly Regex VersionPattern = new Regex(
            @"\A(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})\z",
            RegexOptions.CultureInvariant);
        private static readonly HashSet<string> Capabilities = new HashSet<string>(
            new[] { "command", "window", "background", "settings", "notification", "widget", "reminders.read", "reminders.write", "reminders.history" },
            StringComparer.Ordinal);

        internal PluginPackageStore(string profileRoot)
        {
            if (String.IsNullOrWhiteSpace(profileRoot)) throw new ArgumentException("profileRoot");
            root = Path.Combine(Path.GetFullPath(profileRoot), "Plugins");
        }

        private static void Reject(string reason) { throw new InvalidDataException(reason); }

        private static bool ValidSegment(string value)
        {
            if (!SegmentPattern.IsMatch(value) || value.EndsWith(".", StringComparison.Ordinal)) return false;
            string stem = value.Split('.')[0].ToUpperInvariant();
            return stem != "CON" && stem != "PRN" && stem != "AUX" && stem != "NUL" &&
                !Regex.IsMatch(stem, @"\A(?:COM|LPT)[0-9]\z", RegexOptions.CultureInvariant);
        }

        private static void ValidateId(string id)
        {
            if (id == null || id.Length > 100 || !IdPattern.IsMatch(id))
                Reject(LocalizeText("Недопустимый идентификатор плагина.", "Invalid plugin identifier."));
            foreach (string segment in id.Split('.'))
                if (!ValidSegment(segment)) Reject(LocalizeText("Недопустимый идентификатор плагина.", "Invalid plugin identifier."));
        }

        // Archive paths must be relative, canonical, ASCII, and portable on Windows.
        // Reject ADS, traversal, drive/UNC paths, DOS devices and ambiguous trailing dots.
        private static string SafeRelative(string value, bool directory)
        {
            if (String.IsNullOrEmpty(value) || value.Length > 180 || value.IndexOf('\\') >= 0)
                Reject(LocalizeText("Недопустимый путь в пакете.", "Invalid package path."));
            if (directory) value = value.Substring(0, value.Length - 1);
            foreach (string segment in value.Split('/'))
                if (!ValidSegment(segment)) Reject(LocalizeText("Недопустимый путь в пакете: ", "Invalid package path: ") + value);
            if (value != "plugin.json" && value != "bin" &&
                !value.StartsWith("bin/", StringComparison.Ordinal))
                Reject(LocalizeText("Пакет может содержать только plugin.json и bin/.", "Package may contain only plugin.json and bin/."));
            if (directory && value == "plugin.json") Reject(LocalizeText("Манифест должен быть файлом.", "Manifest must be a file."));
            if (!directory && value == "bin") Reject(LocalizeText("bin должен быть каталогом.", "bin must be a directory."));
            return value;
        }

        private static string Child(string parent, string relative)
        {
            string full = Path.GetFullPath(Path.Combine(parent, relative.Replace('/', Path.DirectorySeparatorChar)));
            string prefix = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) Reject(LocalizeText("Путь выходит за пределы пакета.", "Path escapes the package directory."));
            return full;
        }

        private static void EnsurePlainDirectory(string path)
        {
            Directory.CreateDirectory(path);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                Reject(LocalizeText("Каталоги-ссылки для плагинов не поддерживаются.", "Directory links are not supported for plugins."));
        }

        private void EnsureInstalledRoot()
        {
            EnsurePlainDirectory(root);
            EnsurePlainDirectory(InstalledRoot);
        }

        // Do not traverse reparse points when reading/removing installed package trees.
        private static void CheckPlainTree(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                Reject(LocalizeText("Ссылки внутри плагина не поддерживаются.", "Links inside plugins are not supported."));
            foreach (string item in Directory.GetFileSystemEntries(path))
            {
                FileAttributes attributes = File.GetAttributes(item);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    Reject(LocalizeText("Ссылки внутри плагина не поддерживаются.", "Links inside plugins are not supported."));
                if ((attributes & FileAttributes.Directory) != 0) CheckPlainTree(item);
            }
        }

        private static PluginManifest ReadManifest(string directory)
        {
            string filename = Path.Combine(directory, "plugin.json");
            FileInfo info = new FileInfo(filename);
            if (!info.Exists || info.Length == 0 || info.Length > MaxManifestBytes)
                Reject(LocalizeText("Отсутствует или превышает лимит plugin.json.", "plugin.json is missing or exceeds its limit."));
            PluginManifest manifest;
            using (FileStream input = File.OpenRead(filename))
            {
                try
                {
                    manifest = (PluginManifest)new DataContractJsonSerializer(typeof(PluginManifest)).ReadObject(input);
                }
                catch (SerializationException error)
                {
                    throw new InvalidDataException(LocalizeText("Некорректный plugin.json.", "Invalid plugin.json."), error);
                }
            }
            if (manifest == null || manifest.SchemaVersion != SchemaVersion || manifest.ApiVersion != ApiVersion)
                Reject(LocalizeText("Несовместимая версия схемы или API плагина.", "Incompatible plugin schema or API version."));
            ValidateId(manifest.Id);
            if (String.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Length > 100 ||
                !ValidOptionalDisplayName(manifest.NameRu) || !ValidOptionalDisplayName(manifest.NameEn) ||
                (manifest.Description != null && manifest.Description.Length > 2000) ||
                (manifest.Publisher != null && manifest.Publisher.Length > 100))
                Reject(LocalizeText("Некорректное название или описание плагина.", "Invalid plugin name or description."));
            if (manifest.Version == null || !VersionPattern.IsMatch(manifest.Version))
                Reject(LocalizeText("Версия плагина должна иметь формат X.Y.Z.", "Plugin version must have the format X.Y.Z."));
            if (manifest.EntryPoint == null || !manifest.EntryPoint.StartsWith("bin/", StringComparison.Ordinal) ||
                !manifest.EntryPoint.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                Reject(LocalizeText("Точка входа должна быть EXE внутри bin/.", "Entry point must be an EXE within bin/."));
            string entry = SafeRelative(manifest.EntryPoint, false);
            if (!File.Exists(Child(directory, entry))) Reject(LocalizeText("Исполняемый файл плагина отсутствует.", "Plugin executable is missing."));
            if (manifest.Capabilities == null || manifest.Capabilities.Length == 0 ||
                manifest.Capabilities.Length > Capabilities.Count)
                Reject(LocalizeText("Не указаны возможности плагина.", "Plugin capabilities are not specified."));
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string capability in manifest.Capabilities)
                if (capability == null || !Capabilities.Contains(capability) || !seen.Add(capability))
                    Reject(LocalizeText("Неизвестная или повторяющаяся возможность плагина.", "Unknown or duplicate plugin capability."));
            if (seen.Contains("reminders.write") && !seen.Contains("reminders.read"))
                Reject(LocalizeText("Изменение напоминаний требует разрешения на чтение.", "Reminder write access requires read access."));
            if (seen.Contains("reminders.history") && !seen.Contains("reminders.read"))
                Reject(LocalizeText("История напоминаний требует разрешения на чтение.", "Reminder history requires read access."));
            ValidateBackupPaths(manifest.BackupFiles);
            if (manifest.Update != null && (manifest.Update.Provider != "github" ||
                manifest.Update.Repository == null || !Regex.IsMatch(manifest.Update.Repository,
                    @"\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9_][A-Za-z0-9_.-]{0,99}\z", RegexOptions.CultureInvariant) ||
                manifest.Update.Repository.EndsWith(".", StringComparison.Ordinal)))
                Reject(LocalizeText("Некорректный источник обновлений плагина.", "Invalid plugin update source."));
            return manifest;
        }

        private static void ExtractPackage(string package, string stage, string expectedSha256 = null)
        {
            if (!String.Equals(Path.GetExtension(package), ".asplugin", StringComparison.OrdinalIgnoreCase))
                Reject(LocalizeText("Ожидается пакет .asplugin.", "Expected an .asplugin package."));
            using (FileStream input = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (input.Length == 0 || input.Length > MaxArchiveBytes) Reject(LocalizeText("Недопустимый размер пакета.", "Invalid package size."));
                // Bind the release digest to the same locked stream used for extraction.
                if (expectedSha256 != null)
                {
                    using (SHA256 hash = SHA256.Create())
                        if (!String.Equals(BitConverter.ToString(hash.ComputeHash(input)).Replace("-", ""), expectedSha256, StringComparison.OrdinalIgnoreCase))
                            Reject(LocalizeText("SHA-256 пакета не соответствует выбранному релизу.", "Package SHA-256 does not match the selected release."));
                    input.Position = 0;
                }
                using (ZipArchive archive = new ZipArchive(input, ZipArchiveMode.Read))
                {
                    if (archive.Entries.Count == 0 || archive.Entries.Count > MaxEntries)
                        Reject(LocalizeText("Недопустимое количество файлов.", "Invalid file count."));
                    HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    long total = 0;
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        bool directory = entry.FullName.EndsWith("/", StringComparison.Ordinal);
                        string relative = SafeRelative(entry.FullName, directory);
                        if (!seen.Add(relative)) Reject(LocalizeText("Повторяющийся путь в пакете: ", "Duplicate package path: ") + relative);
                        // ZIP Unix symlink and Windows reparse attributes are not supported.
                        int mode = (entry.ExternalAttributes >> 16) & 0xF000;
                        if (mode == 0xA000 || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                            Reject(LocalizeText("Ссылки в пакете не поддерживаются.", "Links in packages are not supported."));
                        long limit = relative == "plugin.json" ? MaxManifestBytes : MaxArchiveBytes;
                        if (entry.Length < 0 || entry.Length > limit || entry.Length > MaxArchiveBytes - total)
                            Reject(LocalizeText("Превышен лимит распакованных данных.", "Unpacked data limit exceeded."));
                        string destination = Child(stage, relative);
                        if (directory)
                        {
                            if (entry.Length != 0) Reject(LocalizeText("Некорректная запись каталога.", "Invalid directory entry."));
                            Directory.CreateDirectory(destination);
                            continue;
                        }
                        Directory.CreateDirectory(Path.GetDirectoryName(destination));
                        using (Stream source = entry.Open())
                        using (FileStream output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            byte[] buffer = new byte[81920];
                            long copied = 0;
                            int read;
                            while ((read = source.Read(buffer, 0, buffer.Length)) != 0)
                            {
                                if (read > limit - copied || read > MaxArchiveBytes - total - copied ||
                                    read > entry.Length - copied) Reject(LocalizeText("Превышен лимит распакованных данных.", "Unpacked data limit exceeded."));
                                output.Write(buffer, 0, read);
                                copied += read;
                            }
                            if (copied != entry.Length) Reject(LocalizeText("Повреждённая запись ZIP.", "Corrupt ZIP entry."));
                            output.Flush(true);
                            total += copied;
                        }
                    }
                }
            }
        }

        [DataContract]
        private sealed class UpdateJournal
        {
            [DataMember(Name = "id", IsRequired = true)] public string Id { get; set; }
            [DataMember(Name = "token", IsRequired = true)] public string Token { get; set; }
            [DataMember(Name = "oldVersion", IsRequired = true)] public string OldVersion { get; set; }
            [DataMember(Name = "newVersion", IsRequired = true)] public string NewVersion { get; set; }
            [DataMember(Name = "reinstall", EmitDefaultValue = false)] public bool Reinstall { get; set; }
            [DataMember(Name = "format", EmitDefaultValue = false)] public int Format { get; set; }
            [DataMember(Name = "oldCode", EmitDefaultValue = false)] public string OldCode { get; set; }
            [DataMember(Name = "newCode", EmitDefaultValue = false)] public string NewCode { get; set; }
            [DataMember(Name = "oldData", EmitDefaultValue = false)] public string OldData { get; set; }
            [DataMember(Name = "newData", EmitDefaultValue = false)] public string NewData { get; set; }
        }

        private string JournalPath(string id) { return Child(InstalledRoot, ".update-" + id + ".json"); }
        private string StagePath(string token) { return Child(InstalledRoot, ".stage-" + token); }
        private string PreviousPath(string token) { return Child(InstalledRoot, ".previous-" + token); }

        private static void WriteApproval(string directory, string version)
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(version);
            using (FileStream output = new FileStream(Path.Combine(directory, "approved.flag"), FileMode.CreateNew))
            {
                output.Write(bytes, 0, bytes.Length);
                output.Flush(true);
            }
        }

        private void WriteJournal(UpdateJournal journal)
        {
            string path = JournalPath(journal.Id);
            string temporary = Child(InstalledRoot, ".journal-" + journal.Token + ".tmp");
            try
            {
                using (FileStream output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    new DataContractJsonSerializer(typeof(UpdateJournal)).WriteObject(output, journal);
                    output.Flush(true);
                }
                File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private UpdateJournal ReadJournal(string id)
        {
            string path = JournalPath(id);
            FileInfo file = new FileInfo(path);
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length < 1 || file.Length > 4096)
                Reject(LocalizeText("Некорректный журнал обновления плагина.", "Invalid plugin update journal."));
            UpdateJournal journal;
            using (FileStream input = File.OpenRead(path))
                journal = (UpdateJournal)new DataContractJsonSerializer(typeof(UpdateJournal)).ReadObject(input);
            if (journal == null || journal.Id != id || journal.Token == null ||
                !Regex.IsMatch(journal.Token, @"\A[0-9a-f]{32}\z", RegexOptions.CultureInvariant) ||
                journal.OldVersion == null || journal.NewVersion == null ||
                !VersionPattern.IsMatch(journal.OldVersion) || !VersionPattern.IsMatch(journal.NewVersion))
                Reject(LocalizeText("Некорректный журнал обновления плагина.", "Invalid plugin update journal."));
            int order = new Version(journal.NewVersion).CompareTo(new Version(journal.OldVersion));
            bool valid = journal.Format == 0 && order >= 0 && ((order == 0) == journal.Reinstall) &&
                journal.OldCode == null && journal.NewCode == null && journal.OldData == null && journal.NewData == null;
            // Legacy hosts reject descending version order and must fail closed;
            // this marker intentionally occupies their ordinary update journal path.
            if (journal.Format == 2)
                valid = order < 0 && !journal.Reinstall && IsTreeDigest(journal.OldCode, false) &&
                    IsTreeDigest(journal.NewCode, false) && IsTreeDigest(journal.OldData, true) &&
                    IsTreeDigest(journal.NewData, true);
            if (!valid) Reject(LocalizeText("Некорректный журнал обновления плагина.", "Invalid plugin update journal."));
            return journal;
        }

        private static PluginManifest CheckedVersion(string path, string id, string version, bool requireApproval)
        {
            CheckPlainTree(path);
            PluginManifest manifest = ReadManifest(path);
            if (manifest.Id != id || manifest.Version != version || (requireApproval && !Approved(path, manifest)))
                Reject(LocalizeText("Версия или идентификатор пакета не совпадает с журналом обновления.", "Package version or identifier does not match the update journal."));
            return manifest;
        }

        private static void DeleteTransactionTree(string path)
        {
            if (!Directory.Exists(path)) return;
            CheckPlainTree(path);
            Directory.Delete(path, true);
        }

        // Recovery is called under CommitGate before discovery or execution.
        // The journal exists only after approval and after the old process is stopped.
        // Never guess from unassociated .stage/.previous directories.
        private void RecoverOne(string id)
        {
            ValidateId(id);
            string journalPath = JournalPath(id);
            if (!File.Exists(journalPath)) return;
            UpdateJournal journal = ReadJournal(id);
            if (journal.Format == 2) { RecoverCatalogDowngrade(journal, journalPath); return; }
            string target = Child(InstalledRoot, id);
            string stage = StagePath(journal.Token), previous = PreviousPath(journal.Token);
            if (Directory.Exists(target))
            {
                CheckPlainTree(target);
                PluginManifest current = ReadManifest(target);
                if (current.Id != id) Reject(LocalizeText("Конфликт идентификаторов при восстановлении плагина.", "Plugin ID conflict during recovery."));
                if (journal.Reinstall && current.Version == journal.NewVersion)
                {
                    // Equal versions are distinguished by transaction directories, not version text.
                    // Before swap: old target + stage. After swap: new target + previous.
                    if (Directory.Exists(stage))
                    {
                        if (Directory.Exists(previous)) Reject(LocalizeText("Конфликт каталогов переустановки.", "Conflicting reinstall directories."));
                        DeleteTransactionTree(stage);
                    }
                    else
                    {
                        CheckedVersion(target, id, journal.NewVersion, true);
                        DeleteTransactionTree(previous);
                    }
                }
                else if (current.Version == journal.OldVersion)
                {
                    // Crash before moving old, or after rollback. No second old tree is expected.
                    if (Directory.Exists(previous)) Reject(LocalizeText("Два каталога старой версии; требуется проверка.", "Two directories contain the previous version; inspection required."));
                    DeleteTransactionTree(stage);
                }
                else if (current.Version == journal.NewVersion && Approved(target, current))
                {
                    // New version is installed. Verify old before deletion; a missing old tree
                    // is valid if cleanup completed just before the crash.
                    if (Directory.Exists(stage)) Reject(LocalizeText("Конфликт каталогов новой версии.", "Conflicting directories for the new version."));
                    // The old tree may be partially deleted by a previous cleanup attempt.
                    // The validated new target is authoritative at this point; never follow links.
                    DeleteTransactionTree(previous);
                }
                else Reject(LocalizeText("Не удалось однозначно определить установленную версию плагина.", "Could not uniquely identify the installed plugin version."));
            }
            else
            {
                // Crash between renames. Restore only the exact old version; never
                // activate staged code in the absence of a valid old package.
                if (!Directory.Exists(previous)) Reject(LocalizeText("Не найдена предыдущая версия плагина.", "Previous plugin version not found."));
                CheckedVersion(previous, id, journal.OldVersion, false);
                Directory.Move(previous, target);
                DeleteTransactionTree(stage);
            }
            File.Delete(journalPath);
        }

        private void RecoverOrThrow(string id)
        {
            try { RecoverOne(id); }
            catch (Exception error)
            {
                throw new InvalidDataException(LocalizeText("Не завершено восстановление обновления ", "Update recovery incomplete for ") + id +
                    LocalizeText(". Файлы сохранены. ", ". Files retained. ") + error.Message, error);
            }
        }

        // Stage and validate before replacing the installed code. Runtime reservation
        // is obtained after confirmation, before the atomic directory swap.
        internal PluginManifest Install(string package, Func<PluginManifest, bool> confirm, string expectedId = null,
            Func<string, IDisposable> beforeCommit = null, string previousBackupRoot = null, bool requirePreviousBackup = false, string expectedSha256 = null, bool allowReinstall = false)
        {
            if (confirm == null) throw new ArgumentNullException("confirm");
            EnsureInstalledRoot();
            string token = Guid.NewGuid().ToString("N");
            string stage = StagePath(token);
            string pendingId = null;
            Directory.CreateDirectory(stage);
            try
            {
                ExtractPackage(package, stage, expectedSha256);
                PluginManifest manifest = ReadManifest(stage);
                if (expectedId != null && manifest.Id != expectedId)
                    Reject(LocalizeText("Пакет относится к другому плагину.", "Package belongs to a different plugin."));
                string target = Child(InstalledRoot, manifest.Id);
                lock (CommitGate)
                {
                    RecoverOrThrow(manifest.Id);
                    CheckReplacement(target, manifest, allowReinstall);
                }
                using (IDisposable reservation = ConfirmCommit(manifest, confirm, beforeCommit))
                {
                    if (reservation == null) return null;
                    lock (CommitGate)
                    {
                        RecoverOrThrow(manifest.Id);
                        CheckReplacement(target, manifest, allowReinstall);
                        WriteApproval(stage, manifest.Version);
                        if (!Directory.Exists(target))
                        {
                            Directory.Move(stage, target);
                            return manifest;
                        }
                        PluginManifest previous = ReadManifest(target);
                        if (requirePreviousBackup) BackupPreviousPackage(manifest.Id, previous.Version, previousBackupRoot);
                        UpdateJournal journal = new UpdateJournal { Id = manifest.Id, Token = token,
                            OldVersion = previous.Version, NewVersion = manifest.Version, Reinstall = previous.Version == manifest.Version };
                        WriteJournal(journal);
                        // The user's enable choice is a persistent state, separate from the
                        // temporary process stop performed for the package swap. Carry it to
                        // the approved staged version instead of silently disabling the
                        // plugin; recovery paths restore or discard the whole tree atomically.
                        string enabledFlag = Path.Combine(target, "enabled.flag");
                        bool enabledBefore = File.Exists(enabledFlag) && new FileInfo(enabledFlag).Length == 0;
                        if (enabledBefore) PreserveEnabledFlag(stage);
                        pendingId = manifest.Id;
                        try
                        {
                            Directory.Move(target, PreviousPath(token));
                            Directory.Move(stage, target);
                        }
                        catch
                        {
                            // Roll back using the same recovery logic as startup.
                            // If rollback fails, retain the journal and all remaining files.
                            RecoverOrThrow(manifest.Id);
                            throw;
                        }
                        RecoverOrThrow(manifest.Id);
                        return manifest;
                    }
                }
            }
            finally
            {
                lock (CommitGate)
                {
                    if (pendingId == null || !File.Exists(JournalPath(pendingId))) TryRemoveStage(stage);
                }
            }
        }

        private const int MaxRollbackTreeItems = 2048;
        private const long MaxRollbackTreeBytes = 128L * 1024 * 1024;
        private static readonly Regex TreeDigest = new Regex(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
        private static readonly Regex RollbackToken = new Regex(@"\A[0-9a-f]{32}\z", RegexOptions.CultureInvariant);
        private string RollbackRoot { get { return Path.Combine(root, "CatalogRollback-v2"); } }
        private static bool IsTreeDigest(string digest, bool missingAllowed)
        {
            return digest != null && ((missingAllowed && digest == "-") || TreeDigest.IsMatch(digest));
        }

        private string RollbackHome(string id, bool create)
        {
            ValidateId(id);
            string home = Child(RollbackRoot, id);
            PlainIfPresent(root);
            PlainIfPresent(RollbackRoot);
            PlainIfPresent(home);
            if (create)
            {
                EnsurePlainDirectory(root);
                EnsurePlainDirectory(RollbackRoot);
                EnsurePlainDirectory(home);
            }
            return home;
        }

        private static void CheckRollbackQuota(string home, long bytesNeeded)
        {
            int count = 0;
            foreach (string previous in Directory.EnumerateDirectories(home))
                if (++count >= 16)
                    Reject(LocalizeText("Достигнут лимит локальных копий отката. Существующие данные не изменены.",
                        "Local rollback-copy limit reached. Existing data were not changed."));
            if (bytesNeeded > 0 && new DriveInfo(Path.GetPathRoot(home)).AvailableFreeSpace < bytesNeeded)
                Reject(LocalizeText("Недостаточно места для безопасной локальной копии отката. Данные не изменены.",
                    "Not enough disk space for a safe local rollback copy. Data were not changed."));
        }

        private static void FingerprintFile(BinaryWriter plan, SHA256 hash, string path, ref long total, string destination)
        {
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                Reject(LocalizeText("Небезопасный файл в копии отката.", "Unsafe rollback file."));
            using (FileStream input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (input.Length > MaxRollbackTreeBytes - total)
                    Reject(LocalizeText("Лимит размера локальной копии отката.", "Local rollback snapshot size limit."));
                total += input.Length;
                plan.Write(input.Length);
                plan.Write(hash.ComputeHash(input));
                if (destination != null)
                {
                    input.Position = 0;
                    using (FileStream output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        input.CopyTo(output);
                        output.Flush(true);
                    }
                }
            }
        }

        private static string DigestHex(byte[] bytes)
        {
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }

        private static string CodeFingerprint(string folder)
        {
            long total = 0;
            using (MemoryStream memory = new MemoryStream())
            using (BinaryWriter plan = new BinaryWriter(memory, Encoding.UTF8))
            using (SHA256 hash = SHA256.Create())
            {
                plan.Write("AppShelf.PluginCode.v2");
                foreach (string file in PackageFiles(folder))
                {
                    plan.Write(file);
                    FingerprintFile(plan, hash, Child(folder, file), ref total, null);
                }
                plan.Flush();
                return DigestHex(hash.ComputeHash(memory.ToArray()));
            }
        }

        private static bool RollbackDirectoryPresent(string folder)
        {
            PlainIfPresent(folder);
            if (!Directory.Exists(folder))
            {
                if (File.Exists(folder)) Reject(LocalizeText("Вместо папки отката найден файл.", "Rollback directory is a file."));
                return false;
            }
            return true;
        }

        private static string DataFingerprint(string folder, string copyTo, out int items)
        {
            items = 0;
            if (!RollbackDirectoryPresent(folder)) return "-";
            long total = 0;
            if (copyTo != null)
            {
                if (Directory.Exists(copyTo) || File.Exists(copyTo))
                    Reject(LocalizeText("Папка копии отката уже существует.", "Rollback copy destination already exists."));
                Directory.CreateDirectory(copyTo);
            }
            using (MemoryStream memory = new MemoryStream())
            using (BinaryWriter plan = new BinaryWriter(memory, Encoding.UTF8))
            using (SHA256 hash = SHA256.Create())
            {
                plan.Write("AppShelf.PluginData.v2");
                FingerprintDataChildren(folder, "", copyTo, plan, hash, 0, ref items, ref total);
                plan.Flush();
                return DigestHex(hash.ComputeHash(memory.ToArray()));
            }
        }

        private static void FingerprintDataChildren(string folder, string prefix, string copyTo, BinaryWriter plan,
            SHA256 hash, int depth, ref int items, ref long total)
        {
            if (depth > 32) Reject(LocalizeText("Слишком глубокое дерево данных плагина.", "Plugin data tree exceeds the rollback depth limit."));
            PlainIfPresent(folder);
            List<string> children = new List<string>();
            foreach (string name in Directory.EnumerateFileSystemEntries(folder))
            {
                if (++items > MaxRollbackTreeItems)
                    Reject(LocalizeText("Слишком много элементов в данных плагина.", "Plugin data tree exceeds the rollback item limit."));
                children.Add(name);
            }
            children.Sort(StringComparer.Ordinal);
            foreach (string child in children)
            {
                string leaf = Path.GetFileName(child);
                if (leaf.Length == 0 || leaf.Length > 180 || leaf.IndexOf(':') >= 0)
                    Reject(LocalizeText("Имя файла данных не поддерживает откат.", "Plugin data name is unsupported for rollback."));
                string relative = prefix + leaf;
                FileAttributes flags = File.GetAttributes(child);
                if ((flags & FileAttributes.ReparsePoint) != 0)
                    Reject(LocalizeText("Ссылки в данных плагина не поддерживают откат.", "Linked plugin data cannot be rolled back."));
                bool directory = (flags & FileAttributes.Directory) != 0;
                plan.Write(directory);
                plan.Write(relative);
                string next = copyTo == null ? null : Child(copyTo, leaf);
                if (directory)
                {
                    if (next != null) Directory.CreateDirectory(next);
                    FingerprintDataChildren(child, relative + "/", next, plan, hash, depth + 1, ref items, ref total);
                }
                else FingerprintFile(plan, hash, child, ref total, next);
            }
        }

        private static string DataFingerprint(string folder)
        {
            int items;
            return DataFingerprint(folder, null, out items);
        }

        [DataContract]
        private sealed class CatalogRollbackPoint
        {
            [DataMember(Name = "id", IsRequired = true)] public string Id { get; set; }
            [DataMember(Name = "version", IsRequired = true)] public string Version { get; set; }
            [DataMember(Name = "source", IsRequired = true)] public string Source { get; set; }
            [DataMember(Name = "code", IsRequired = true)] public string Code { get; set; }
            [DataMember(Name = "data", IsRequired = true)] public string Data { get; set; }
            [DataMember(Name = "archive", EmitDefaultValue = false)] public string Archive { get; set; }
        }

        private static bool SameCatalogSource(PluginManifest manifest, string repository)
        {
            return manifest.Update != null && manifest.Update.Provider == "github" &&
                String.Equals(manifest.Update.Repository, repository, StringComparison.OrdinalIgnoreCase);
        }

        internal void CreateCatalogRollbackPoint(string id, string version, Func<string, IDisposable> reserve)
        {
            if (reserve == null) throw new ArgumentNullException("reserve");
            ValidateId(id);
            if (version == null || !VersionPattern.IsMatch(version))
                Reject(LocalizeText("Не подтверждена версия плагина.", "Plugin version is not verified."));
            using (IDisposable reservation = reserve(id))
            {
                if (reservation == null) return;
                lock (CommitGate)
                {
                    RecoverOrThrow(id);
                    string target = Child(InstalledRoot, id);
                    PluginManifest current = CheckedVersion(target, id, version, true);
                    if (current.Update == null || current.Update.Provider != "github")
                        Reject(LocalizeText("Не установлен подтверждённый источник GitHub.", "No verified GitHub source is installed."));
                    string home = RollbackHome(id, true);
                    CheckRollbackQuota(home, 3L * MaxRollbackTreeBytes + 16L * 1024 * 1024);
                    string token = Guid.NewGuid().ToString("N");
                    string stage = Child(home, "pending-" + token), validatedCode = Child(stage, "verify-package");
                    Directory.CreateDirectory(stage);
                    try
                    {
                        string code = CodeFingerprint(target);
                        string source = Child(DataRoot, current.Id), copy = Child(stage, "data");
                        PlainIfPresent(DataRoot);
                        int items;
                        string data = DataFingerprint(source, copy, out items);
                        if (DataFingerprint(source) != data || DataFingerprint(copy) != data)
                            Reject(LocalizeText("Данные изменились при создании копии отката.", "Plugin data changed during rollback snapshot."));
                        string archive = Child(stage, "package.asplugin");
                        WriteInstalledPackage(current.Id, archive);
                        Directory.CreateDirectory(validatedCode);
                        ExtractPackage(archive, validatedCode);
                        CheckedVersion(validatedCode, id, version, false);
                        if (CodeFingerprint(validatedCode) != code || CodeFingerprint(target) != code)
                            Reject(LocalizeText("Пакет изменился при создании копии отката.", "Plugin package changed during rollback snapshot."));
                        DeleteTransactionTree(validatedCode);
                        var point = new CatalogRollbackPoint
                        {
                            Id = current.Id, Version = current.Version, Source = current.Update.Repository,
                            Code = code, Data = data, Archive = RollbackArchiveFingerprint(archive)
                        };
                        PublishCatalogRollbackPoint(stage, point);
                        Directory.Move(stage, Child(home, "point-" + token));
                    }
                    finally { TryRemoveStage(stage); } // Remove only our temporary copies on failure.
                }
            }
        }

        private static string RollbackArchiveFingerprint(string path)
        {
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
            using (FileStream input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (SHA256 hash = SHA256.Create())
                return input.Length < 1 || input.Length > MaxArchiveBytes ? null : DigestHex(hash.ComputeHash(input));
        }

        private static void PublishCatalogRollbackPoint(string folder, CatalogRollbackPoint point)
        {
            string path = Child(folder, "point.json");
            if (File.Exists(path))
            {
                CatalogRollbackPoint saved = ReadCatalogRollbackPoint(folder);
                if (saved == null || saved.Id != point.Id || saved.Source != point.Source || saved.Version != point.Version ||
                    saved.Code != point.Code || saved.Data != point.Data || saved.Archive != point.Archive)
                    Reject(LocalizeText("Сохранённая пара отката не совпадает с журналом.", "The retained rollback pair does not match the journal."));
                return;
            }
            string temporary = Child(folder, "point-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (FileStream output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    new DataContractJsonSerializer(typeof(CatalogRollbackPoint)).WriteObject(output, point);
                    output.Flush(true);
                }
                File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private static CatalogRollbackPoint ReadCatalogRollbackPoint(string folder)
        {
            PlainIfPresent(folder);
            string path = Child(folder, "point.json");
            FileInfo file = new FileInfo(path);
            if (!file.Exists || file.Length < 1 || file.Length > 4096 ||
                (file.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            using (FileStream input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                return (CatalogRollbackPoint)new DataContractJsonSerializer(typeof(CatalogRollbackPoint)).ReadObject(input);
        }

        private string FindCatalogRollbackData(PluginManifest older, string repository, string code, out string digest)
        {
            digest = null;
            string home = RollbackHome(older.Id, false);
            if (!Directory.Exists(home)) return null;
            string match = null, matchDigest = null;
            int checkedCount = 0;
            foreach (string folder in Directory.EnumerateDirectories(home))
            {
                if (++checkedCount > 16) break;
                string leaf = Path.GetFileName(folder);
                bool retained = leaf.StartsWith("retained-", StringComparison.Ordinal);
                string prefix = retained ? "retained-" : "point-";
                if (!leaf.StartsWith(prefix, StringComparison.Ordinal) ||
                    leaf.Length != prefix.Length + 32 || !RollbackToken.IsMatch(leaf.Substring(prefix.Length))) continue;
                try
                {
                    CatalogRollbackPoint point = ReadCatalogRollbackPoint(folder);
                    if (point == null || point.Id != older.Id || point.Version != older.Version ||
                        !String.Equals(point.Source, repository, StringComparison.OrdinalIgnoreCase) ||
                        point.Code != code || !IsTreeDigest(point.Data, true)) continue;
                    if (retained)
                    {
                        string package = Child(folder, "package");
                        if (!Directory.Exists(package) || point.Archive != null || CodeFingerprint(package) != point.Code) continue;
                        if (!SameCatalogSource(CheckedVersion(package, older.Id, older.Version, true), repository)) continue;
                    }
                    else if (!IsTreeDigest(point.Archive, false) ||
                        RollbackArchiveFingerprint(Child(folder, "package.asplugin")) != point.Archive) continue;
                    string data = Child(folder, "data");
                    if (DataFingerprint(data) != point.Data) continue;
                    // More than one equally valid but different data snapshot is ambiguous.
                    if (match != null && matchDigest != point.Data) return null;
                    match = data;
                    matchDigest = point.Data;
                }
                catch (IOException error)
                {
                    System.Diagnostics.Trace.TraceWarning("Catalog rollback point: " + error.GetType().Name);
                }
            }
            digest = matchDigest;
            return match;
        }

        private static string CurrentRollbackDataFingerprint(string data, out int items)
        {
            try { return DataFingerprint(data, null, out items); }
            catch (IOException error)
            {
                int code = error.HResult & 0xffff;
                if (code == 32 || code == 33)
                    throw new IOException(LocalizeText(
                        "Файл данных плагина занят. Остановите плагин, закройте программы, работающие с его данными, и повторите.",
                        "A plugin data file is locked. Stop the plugin, close programs using its data, and retry."), error);
                throw;
            }
        }

        private PluginManifest CheckCatalogDowngradeCurrent(string target, PluginManifest older, string repository,
            string currentVersion, string expectedCode)
        {
            PluginManifest current = CheckedVersion(target, older.Id, currentVersion, true);
            if (!SameCatalogSource(current, repository) || !SameCatalogSource(older, repository) ||
                new Version(older.Version) >= new Version(current.Version) ||
                (expectedCode != null && CodeFingerprint(target) != expectedCode))
                Reject(LocalizeText("Установленная версия или источник плагина изменились.", "The installed plugin version or source changed."));
            return current;
        }

        // This is NOT an extension of ordinary install/reinstall. It accepts only
        // an exact pinned catalog package, source and prior installed version.
        internal PluginManifest InstallOlderCatalog(string package, string expectedId, string expectedVersion,
            string repository, string currentVersion, string expectedSha256,
            Func<PluginManifest, bool> confirm, Func<string, IDisposable> beforeCommit)
        {
            return InstallOlderCatalogWithRecovery(package, expectedId, expectedVersion, repository, currentVersion, expectedSha256, confirm, beforeCommit, null);
        }

        internal PluginManifest InstallOlderCatalogWithRecovery(string package, string expectedId, string expectedVersion,
            string repository, string currentVersion, string expectedSha256, Func<PluginManifest, bool> confirm,
            Func<string, IDisposable> beforeCommit, Action<string> resumePrevious)
        {
            if (confirm == null || beforeCommit == null) throw new ArgumentNullException("confirm");
            ValidateId(expectedId);
            if (!IsTreeDigest(expectedSha256, false) || expectedVersion == null || currentVersion == null ||
                !VersionPattern.IsMatch(expectedVersion) || !VersionPattern.IsMatch(currentVersion) ||
                String.IsNullOrWhiteSpace(repository))
                Reject(LocalizeText("Не подтверждены точные метаданные старой версии.", "The older version metadata is not verified."));
            EnsureInstalledRoot();
            string token = Guid.NewGuid().ToString("N");
            string stage = StagePath(token), stagingRetention = null;
            bool pending = false;
            Directory.CreateDirectory(stage);
            try
            {
                ExtractPackage(package, stage, expectedSha256);
                PluginManifest older = CheckedVersion(stage, expectedId, expectedVersion, false);
                string target = Child(InstalledRoot, expectedId), data = Child(DataRoot, expectedId);
                string oldCode, newCode = CodeFingerprint(stage);
                lock (CommitGate)
                {
                    RecoverOrThrow(expectedId);
                    CheckCatalogDowngradeCurrent(target, older, repository, currentVersion, null);
                    oldCode = CodeFingerprint(target);
                    PlainIfPresent(DataRoot);
                    int items;
                    CurrentRollbackDataFingerprint(data, out items);
                    string backupDigest;
                    if (items != 0 && FindCatalogRollbackData(older, repository, newCode, out backupDigest) == null)
                        Reject(LocalizeText("Старая версия доступна для скачивания. Нет однозначно проверенной копии её данных; установленный плагин не изменён.",
                            "The older version is available for download. No unambiguous verified snapshot matches its data; the installed plugin was not changed."));
                }
                using (IDisposable reservation = ConfirmCommit(older, confirm, beforeCommit))
                {
                    if (reservation == null) return null;
                    string verifiedData = null;
                    try
                    {
                        lock (CommitGate)
                        {
                            RecoverOrThrow(expectedId);
                            CheckCatalogDowngradeCurrent(target, older, repository, currentVersion, oldCode);
                            if (CodeFingerprint(stage) != newCode)
                                Reject(LocalizeText("Проверенный пакет старой версии изменился.", "The verified older package changed."));
                            PlainIfPresent(DataRoot);
                            int items;
                            string oldData = CurrentRollbackDataFingerprint(data, out items);
                            verifiedData = oldData;
                            string backupDigest = null;
                            string matched = FindCatalogRollbackData(older, repository, newCode, out backupDigest);
                            if (items != 0 && matched == null)
                                Reject(LocalizeText("Данные изменились, а подходящая копия не найдена. Откат отменён.", "The data changed and no matching snapshot is available. Rollback canceled."));
                            string home = RollbackHome(expectedId, true);
                            CheckRollbackQuota(home, matched != null ? MaxRollbackTreeBytes + 16L * 1024 * 1024 : 0);
                            string tx = Child(home, "retained-" + token);
                            if (Directory.Exists(tx) || File.Exists(tx))
                                Reject(LocalizeText("Каталог операции отката уже существует.", "Rollback transaction directory already exists."));
                            Directory.CreateDirectory(tx);
                            stagingRetention = tx;
                            string newDataPath = Child(tx, "candidate-data");
                            string newData = "-";
                            if (matched != null)
                            {
                                int copyItems;
                                newData = DataFingerprint(matched, newDataPath, out copyItems);
                                if (newData != backupDigest || DataFingerprint(newDataPath) != newData || DataFingerprint(matched) != newData)
                                    Reject(LocalizeText("Проверенная копия данных изменилась.", "The verified data snapshot changed."));
                            }
                            if (CurrentRollbackDataFingerprint(data, out items) != oldData)
                                Reject(LocalizeText("Текущие данные плагина изменились.", "The current plugin data changed."));
                            WriteApproval(stage, older.Version); // Never inherit the enable flag for older code.
                            var journal = new UpdateJournal { Id = expectedId, Token = token, Format = 2,
                                OldVersion = currentVersion, NewVersion = older.Version, OldCode = oldCode, NewCode = newCode,
                                OldData = oldData, NewData = newData };
                            WriteJournal(journal);
                            pending = true;
                            try
                            {
                                Directory.Move(target, Child(tx, "package"));
                                if (oldData != "-") Directory.Move(data, Child(tx, "data"));
                                if (newData != "-")
                                {
                                    EnsurePlainDirectory(DataRoot);
                                    Directory.Move(newDataPath, data);
                                }
                                Directory.Move(stage, target);
                            }
                            catch
                            {
                                RecoverOrThrow(expectedId);
                                throw;
                            }
                            RecoverOrThrow(expectedId);
                            return older;
                        }
                    }
                    catch
                    {
                        if (resumePrevious != null && PriorCatalogPairVerified(target, data, older, repository, currentVersion, oldCode, verifiedData))
                            try { resumePrevious(expectedId); } catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Catalog rollback recovery: " + error.GetType().Name); }
                        throw;
                    }
                }
            }
            finally
            {
                lock (CommitGate)
                {
                    bool hasJournal = File.Exists(JournalPath(expectedId));
                    if (!pending || !hasJournal) TryRemoveStage(stage);
                    // No move can have happened before WriteJournal succeeds.
                    // Delete only our fresh staging copies; never clean up a
                    // journaled or complete retained pair on this path.
                    if (!pending && !hasJournal && stagingRetention != null &&
                        !Directory.Exists(Child(stagingRetention, "package")) && !File.Exists(Child(stagingRetention, "package")) &&
                        !Directory.Exists(Child(stagingRetention, "data")) && !File.Exists(Child(stagingRetention, "data")) &&
                        !File.Exists(Child(stagingRetention, "point.json")))
                        TryRemoveStage(stagingRetention);
                }
            }
        }

        private bool PriorCatalogPairVerified(string target, string data, PluginManifest candidate, string source,
            string version, string code, string dataHash)
        {
            if (dataHash == null) return false;
            try
            {
                lock (CommitGate)
                {
                    string marker = JournalPath(candidate.Id);
                    PlainIfPresent(marker);
                    if (File.Exists(marker) || Directory.Exists(marker) || !File.Exists(Child(target, "enabled.flag"))) return false;
                    CheckCatalogDowngradeCurrent(target, candidate, source, version, code);
                    PlainIfPresent(DataRoot);
                    return DataFingerprint(data) == dataHash;
                }
            }
            catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Catalog rollback recovery: " + error.GetType().Name); return false; }
        }

        private void RecoverCatalogDowngrade(UpdateJournal journal, string marker)
        {
            string target = Child(InstalledRoot, journal.Id), stage = StagePath(journal.Token);
            string data = Child(DataRoot, journal.Id);
            PlainIfPresent(DataRoot);
            string tx = Child(RollbackHome(journal.Id, false), "retained-" + journal.Token);
            if (!RollbackDirectoryPresent(tx))
                Reject(LocalizeText("Не найден каталог безопасного отката.", "The rollback retention directory is missing."));
            string previous = Child(tx, "package"), previousData = Child(tx, "data"), candidateData = Child(tx, "candidate-data");
            string dataHash = DataFingerprint(data), previousDataHash = DataFingerprint(previousData),
                candidateDataHash = DataFingerprint(candidateData);
            bool targetPresent = RollbackDirectoryPresent(target), oldPresent = RollbackDirectoryPresent(previous);
            if (targetPresent)
            {
                string targetCode = CodeFingerprint(target);
                if (targetCode == journal.NewCode)
                {
                    CheckedVersion(target, journal.Id, journal.NewVersion, true);
                    if (!oldPresent || CodeFingerprint(previous) != journal.OldCode ||
                        dataHash != journal.NewData || previousDataHash != journal.OldData ||
                        candidateDataHash != "-" || RollbackDirectoryPresent(stage) ||
                        File.Exists(Path.Combine(target, "enabled.flag")))
                        Reject(LocalizeText("Нельзя подтвердить завершение отката; файлы сохранены.", "Cannot verify completed rollback; files retained."));
                    PluginManifest retained = CheckedVersion(previous, journal.Id, journal.OldVersion, true);
                    if (retained.Update == null || retained.Update.Provider != "github")
                        Reject(LocalizeText("Источник оставленного пакета не подтверждён.", "The retained package source was not verified."));
                    PublishCatalogRollbackPoint(tx, new CatalogRollbackPoint
                    {
                        Id = retained.Id, Version = retained.Version, Source = retained.Update.Repository,
                        Code = journal.OldCode, Data = journal.OldData
                    });
                    // Expose only complete, verified retained pairs after replay is closed.
                    File.Delete(marker);
                    return;
                }
                if (targetCode != journal.OldCode || oldPresent ||
                    dataHash != journal.OldData || previousDataHash != "-")
                    Reject(LocalizeText("Пакет или данные не совпадают с журналом отката.", "Package or data do not match the rollback journal."));
                CheckedVersion(target, journal.Id, journal.OldVersion, true);
            }
            else
            {
                if (!oldPresent || CodeFingerprint(previous) != journal.OldCode)
                    Reject(LocalizeText("Прежний пакет отсутствует или изменён.", "The previous package is missing or changed."));
                CheckedVersion(previous, journal.Id, journal.OldVersion, true);
                bool oldAtTarget = previousDataHash == "-" && dataHash == journal.OldData;
                if (!oldAtTarget)
                {
                    if (previousDataHash != journal.OldData || (dataHash != "-" && dataHash != journal.NewData))
                        Reject(LocalizeText("Невозможно однозначно восстановить данные отката.", "Rollback data cannot be recovered unambiguously."));
                    if (dataHash != "-")
                    {
                        if (candidateDataHash != "-")
                            Reject(LocalizeText("Две копии данных старой версии; требуется проверка.", "Two older-version data copies require inspection."));
                        Directory.Move(data, candidateData); // Retain, never delete a data tree.
                    }
                    if (previousDataHash != "-")
                    {
                        EnsurePlainDirectory(DataRoot);
                        Directory.Move(previousData, data);
                    }
                }
                Directory.Move(previous, target);
            }
            if (RollbackDirectoryPresent(stage))
            {
                CheckedVersion(stage, journal.Id, journal.NewVersion, true);
                if (CodeFingerprint(stage) != journal.NewCode)
                    Reject(LocalizeText("Промежуточный пакет отката изменён; файлы сохранены.", "Staged rollback package changed; files retained."));
                DeleteTransactionTree(stage); // Only downloaded candidate code, never data.
            }
            CheckedVersion(target, journal.Id, journal.OldVersion, true);
            if (CodeFingerprint(target) != journal.OldCode || DataFingerprint(data) != journal.OldData)
                Reject(LocalizeText("Не удалось подтвердить восстановление прежнего плагина.", "Could not verify the restored plugin."));
            File.Delete(marker);
            try
            {
                string[] entries = Directory.GetFileSystemEntries(tx);
                if (entries.Length == 0 || (entries.Length == 1 &&
                    String.Equals(entries[0], candidateData, StringComparison.Ordinal) &&
                    RollbackDirectoryPresent(candidateData) && DataFingerprint(candidateData) == journal.NewData))
                    DeleteTransactionTree(tx);
            }
            catch (IOException error) { System.Diagnostics.Trace.TraceWarning("Catalog rollback recovery: " + error.GetType().Name); }
            catch (UnauthorizedAccessException error) { System.Diagnostics.Trace.TraceWarning("Catalog rollback recovery: " + error.GetType().Name); }
            catch (InvalidDataException error) { System.Diagnostics.Trace.TraceWarning("Catalog rollback recovery: " + error.GetType().Name); }
        }

        private sealed class EmptyReservation : IDisposable { public void Dispose() { } }

        private static IDisposable ConfirmCommit(PluginManifest manifest, Func<PluginManifest, bool> confirm,
            Func<string, IDisposable> beforeCommit)
        {
            if (!confirm(manifest)) return null;
            return beforeCommit == null ? new EmptyReservation() : beforeCommit(manifest.Id);
        }

        private static void CheckReplacement(string target, PluginManifest manifest, bool allowReinstall)
        {
            if (!Directory.Exists(target)) return;
            CheckPlainTree(target);
            PluginManifest previous = ReadManifest(target);
            if (previous.Id != manifest.Id) Reject(LocalizeText("Идентификатор установленного плагина не совпадает.", "Installed plugin ID does not match."));
            int comparison = new Version(manifest.Version).CompareTo(new Version(previous.Version));
            if (comparison < 0 || (comparison == 0 && !allowReinstall))
                Reject(LocalizeText("Для обновления требуется более новая версия плагина.", "A newer plugin version is required to update."));
        }

        internal bool HasInstalledDirectory { get { return Directory.Exists(InstalledRoot); } }

        internal PluginManifest ReadEnabled(string id, out string executable)
        {
            lock (CommitGate)
            {
                PluginManifest manifest = ReadInstalled(id);
                string directory = Child(InstalledRoot, id);
                string flag = Path.Combine(directory, "enabled.flag");
                if (!Approved(directory, manifest) || !File.Exists(flag) || new FileInfo(flag).Length != 0)
                    Reject(LocalizeText("Плагин отключён или не подтверждён.", "Plugin is disabled or not approved."));
                executable = Child(directory, manifest.EntryPoint);
                return manifest;
            }
        }

        private static void TryRemoveStage(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    CheckPlainTree(path);
                    Directory.Delete(path, true);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal PluginManifest ReadInstalled(string id)
        {
            ValidateId(id);
            EnsureInstalledRoot();
            lock (CommitGate)
            {
                RecoverOrThrow(id);
                string path = Child(InstalledRoot, id);
                CheckPlainTree(path);
                PluginManifest manifest = ReadManifest(path);
                if (manifest.Id != id) Reject(LocalizeText("Идентификатор установленного плагина не совпадает.", "Installed plugin ID does not match."));
                return manifest;
            }
        }

        internal string GetDataDirectory(string id)
        {
            ValidateId(id);
            EnsurePlainDirectory(root);
            EnsurePlainDirectory(DataRoot);
            string directory = Child(DataRoot, id);
            EnsurePlainDirectory(directory);
            return directory;
        }

        internal const long MaxPackageBackupTotal = 512L * 1024 * 1024;
        internal const string PackageArchivePrefix = "Plugins/Packages/";

        internal static bool IsPackageBackupEntry(string name)
        {
            if (!name.StartsWith(PackageArchivePrefix, StringComparison.Ordinal) ||
                !name.EndsWith(".asplugin", StringComparison.Ordinal)) return false;
            string id = name.Substring(PackageArchivePrefix.Length,
                name.Length - PackageArchivePrefix.Length - ".asplugin".Length);
            try { ValidateId(id); return true; }
            catch (InvalidDataException) { return false; }
        }

        private static List<string> PackageFiles(string folder)
        {
            CheckPlainTree(folder);
            List<string> files = new List<string> { "plugin.json" };
            string bin = Path.Combine(folder, "bin");
            foreach (string file in Directory.GetFiles(bin, "*", SearchOption.AllDirectories))
            {
                string relative = file.Substring(folder.Length + 1).Replace('\\', '/');
                SafeRelative(relative, false);
                files.Add(relative);
            }
            files.Sort(StringComparer.Ordinal);
            if (files.Count > MaxEntries) Reject(LocalizeText("Слишком много файлов плагина.", "Too many plugin files."));
            return files;
        }

        // Only manifest + bin are package code. Runtime approval and enabled flags,
        // private data and diagnostic files outside bin never become installation trust.
        private void WriteInstalledPackage(string id, string destination)
        {
            string folder = Child(InstalledRoot, id);
            PluginManifest manifest = ReadInstalled(id);
            if (!Approved(folder, manifest)) Reject(LocalizeText("Плагин не подтверждён: ", "Plugin is not approved: ") + id);
            List<string> files = PackageFiles(folder);
            long total = 0;
            using (FileStream output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (ZipArchive zip = new ZipArchive(output, ZipArchiveMode.Create, true))
                {
                    foreach (string name in files)
                    {
                        using (FileStream input = File.OpenRead(Child(folder, name)))
                        {
                            long length = input.Length;
                            if (length > MaxArchiveBytes - total) Reject(LocalizeText("Слишком большой пакет плагина.", "Plugin package is too large."));
                            total += length;
                            ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                            entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                            using (Stream target = entry.Open()) input.CopyTo(target);
                        }
                    }
                }
                output.Flush(true);
            }
            if (new FileInfo(destination).Length > MaxArchiveBytes) Reject(LocalizeText("Слишком большой архив плагина.", "Plugin archive is too large."));
        }

        internal List<string> CapturePackages(string directory)
        {
            lock (CommitGate)
            {
                List<string> result = new List<string>();
                if (!HasInstalledDirectory) return result;
                long total = 0;
                foreach (InstalledPlugin item in List())
                {
                    if (item.Error != null || item.Manifest == null) Reject(LocalizeText("Нельзя создать полную копию плагина: ", "Cannot create a complete plugin backup: ") + item.Id);
                    string filename = Path.Combine(directory, item.Id + ".asplugin");
                    WriteInstalledPackage(item.Id, filename);
                    total += new FileInfo(filename).Length;
                    if (total > MaxPackageBackupTotal) Reject(LocalizeText("Превышен общий лимит пакетов плагинов.", "Total plugin package limit exceeded."));
                    result.Add(filename);
                }
                return result;
            }
        }

        internal long EstimatePackageBytes()
        {
            lock (CommitGate)
            {
                long total = 0;
                if (!HasInstalledDirectory) return total;
                foreach (InstalledPlugin item in List())
                {
                    if (item.Error != null || item.Manifest == null) Reject(LocalizeText("Нельзя оценить пакет: ", "Cannot estimate package: ") + item.Id);
                    string folder = Child(InstalledRoot, item.Id);
                    foreach (string name in PackageFiles(folder))
                        total += new FileInfo(Child(folder, name)).Length;
                }
                return total;
            }
        }

        internal string PackageSignature()
        {
            lock (CommitGate)
            {
                if (!HasInstalledDirectory) return "";
                StringBuilder info = new StringBuilder();
                List<InstalledPlugin> installed = List();
                installed.Sort(delegate(InstalledPlugin a, InstalledPlugin b) { return StringComparer.Ordinal.Compare(a.Id,b.Id); });
                foreach (InstalledPlugin item in installed)
                {
                    if (item.Error != null || item.Manifest == null) Reject(LocalizeText("Нельзя создать полную копию плагина: ", "Cannot create a complete plugin backup: ") + item.Id);
                    string folder = Child(InstalledRoot, item.Id);
                    foreach (string name in PackageFiles(folder))
                        using (FileStream input = File.OpenRead(Child(folder, name)))
                        using (SHA256 sha = SHA256.Create())
                            info.Append(item.Id).Append('/').Append(name).Append('|')
                                .Append(Convert.ToBase64String(sha.ComputeHash(input))).Append('\n');
                }
                return info.ToString();
            }
        }

        internal static void ValidateArchivedPackage(string filename, string expectedId)
        {
            ReadArchivedManifest(filename, expectedId);
        }

        internal static PluginManifest ReadArchivedManifest(string filename, string expectedId)
        {
            ValidateId(expectedId);
            string stage = Path.Combine(Path.GetTempPath(), "AppShelfPkg-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try
            {
                ExtractPackage(filename, stage);
                PluginManifest manifest = ReadManifest(stage);
                if (manifest.Id != expectedId) Reject(LocalizeText("Идентификатор пакета не совпадает с архивом.", "Package identifier does not match the archive."));
                return manifest;
            }
            finally { TryRemoveStage(stage); }
        }

        private void BackupPreviousPackage(string id, string version, string backupRoot)
        {
            if (String.IsNullOrWhiteSpace(backupRoot)) Reject(LocalizeText("Перед обновлением плагина выберите папку резервных копий AppShelf.", "Choose an AppShelf backup folder before updating the plugin."));
            string directory = Path.Combine(backupRoot, "BeforePluginUpdate");
            Directory.CreateDirectory(directory);
            string target = Path.Combine(directory, id + "-" + version + "-" + Guid.NewGuid().ToString("N") + ".asplugin");
            string temporary = Path.Combine(directory, ".stage-" + Guid.NewGuid().ToString("N") + ".asplugin");
            try
            {
                WriteInstalledPackage(id, temporary);
                ValidateArchivedPackage(temporary, id);
                File.Move(temporary, target);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal const int MaxBackupDocument = 16 * 1024 * 1024;
        private const int MaxBackupFile = 4 * 1024 * 1024;
        private const int MaxBackupTotal = 8 * 1024 * 1024;
        internal const string BackupArchiveEntry = "Plugins/backup.json";
        internal const string RecoveredRelativePath = "Plugins/recovered-backup.json";

        private static void ValidateBackupPaths(string[] paths)
        {
            if (paths == null) return;
            if (paths.Length > 64) Reject(LocalizeText("Слишком много файлов данных плагина для копирования.", "Too many plugin data files for backup."));
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths)
            {
                if (String.IsNullOrEmpty(path) || path.Length > 180 || path.IndexOf('\\') >= 0)
                    Reject(LocalizeText("Недопустимый путь данных плагина.", "Invalid plugin data path."));
                foreach (string part in path.Split('/'))
                    if (!ValidSegment(part)) Reject(LocalizeText("Недопустимый путь данных плагина: ", "Invalid plugin data path: ") + path);
                if (!seen.Add(path)) Reject(LocalizeText("Повторяющийся путь данных плагина.", "Duplicate plugin data path."));
            }
            foreach (string path in paths)
                foreach (string other in paths)
                    if (other.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase))
                        Reject(LocalizeText("Конфликт путей данных плагина.", "Conflicting plugin data paths."));
        }

        // No links in host-owned policy/recovery locations or declared data paths.
        private static void PlainIfPresent(string path)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    Reject(LocalizeText("Ссылки в данных плагина не поддерживаются.", "Links in plugin data are not supported."));
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }

        private string PolicyPath(string id)
        {
            ValidateId(id);
            PlainIfPresent(root);
            string folder = Path.Combine(root, "BackupPolicy");
            PlainIfPresent(folder);
            string path = Child(folder, id + ".flag");
            PlainIfPresent(path);
            return path;
        }

        private static string BackupConsent(PluginManifest manifest)
        {
            string[] names = (string[])(manifest.BackupFiles ?? new string[0]).Clone();
            Array.Sort(names, StringComparer.Ordinal);
            using (SHA256 hash = SHA256.Create())
                return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(
                    manifest.Id + "\n" + manifest.Version + "\n" + String.Join("\n", names))));
        }

        private bool BackupPolicyExists(string id)
        {
            return File.Exists(PolicyPath(id));
        }

        internal bool BackupDataEnabled(string id)
        {
            lock (CommitGate)
            {
                string path = PolicyPath(id);
                if (!File.Exists(path) || new FileInfo(path).Length > 128) return false;
                PluginManifest manifest = ReadInstalled(id);
                return manifest.BackupFiles != null && manifest.BackupFiles.Length != 0 &&
                    File.ReadAllText(path) == BackupConsent(manifest);
            }
        }

        internal void SetBackupDataEnabled(string id, bool enabled)
        {
            lock (CommitGate)
            {
                string path = PolicyPath(id);
                if (!enabled) { if (File.Exists(path)) File.Delete(path); return; }
                PluginManifest manifest = ReadInstalled(id);
                if (manifest.BackupFiles == null || manifest.BackupFiles.Length == 0)
                    Reject(LocalizeText("Плагин не объявляет файлы для резервирования.", "Plugin does not declare files for backup."));
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                byte[] bytes = Encoding.UTF8.GetBytes(BackupConsent(manifest));
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (FileStream output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    { output.Write(bytes, 0, bytes.Length); output.Flush(true); }
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        }

        private string DataFile(string id, string relative)
        {
            ValidateId(id);
            ValidateBackupPaths(new[] { relative });
            string folder = Child(DataRoot, id);
            PlainIfPresent(root); PlainIfPresent(DataRoot); PlainIfPresent(folder);
            string current = folder;
            foreach (string part in relative.Split('/'))
            {
                current = Child(current, part);
                PlainIfPresent(current);
            }
            return current;
        }

        private static byte[] ReadBounded(Stream input, int max)
        {
            using (MemoryStream output = new MemoryStream())
            {
                byte[] buffer = new byte[8192];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
                {
                    if (read > max - output.Length) Reject(LocalizeText("Превышен лимит резервной копии плагинов.", "Plugin backup size limit exceeded."));
                    output.Write(buffer, 0, read);
                }
                return output.ToArray();
            }
        }

        internal byte[] CaptureBackup()
        {
            lock (CommitGate)
            {
                if (!HasInstalledDirectory) return null;
                PluginBackupDocument document = new PluginBackupDocument
                { SchemaVersion = 1, Plugins = new List<PluginBackupItem>() };
                int total = 0;
                List<InstalledPlugin> installed = List();
                installed.Sort(delegate(InstalledPlugin a, InstalledPlugin b) { return StringComparer.Ordinal.Compare(a.Id,b.Id); });
                foreach (InstalledPlugin plugin in installed)
                {
                    if (plugin.Error != null || plugin.Manifest == null)
                    {
                        // Don't silently omit data that the user opted into.
                        if (plugin.Id != null && IdPattern.IsMatch(plugin.Id) && BackupPolicyExists(plugin.Id))
                            Reject(LocalizeText("Нельзя сохранить данные повреждённого плагина: ", "Cannot save data from a damaged plugin: ") + plugin.Id);
                        continue;
                    }
                    PluginManifest m = plugin.Manifest;
                    PluginBackupItem item = new PluginBackupItem { Id = m.Id, Name = m.Name,
                        Version = m.Version, Enabled = plugin.Enabled,
                        DataIncluded = BackupDataEnabled(m.Id) && m.BackupFiles != null && m.BackupFiles.Length != 0,
                        Files = new List<PluginBackupFile>() };
                    if (item.DataIncluded)
                    {
                        string[] names = (string[])m.BackupFiles.Clone();
                        Array.Sort(names, StringComparer.Ordinal);
                        foreach (string name in names)
                        {
                            string path = DataFile(m.Id, name);
                            if (Directory.Exists(path)) Reject(LocalizeText("Ожидался файл данных плагина: ", "Expected a plugin data file: ") + name);
                            if (!File.Exists(path)) continue; // optional declared file
                            byte[] bytes;
                            using (FileStream input = File.OpenRead(path))
                                bytes = ReadBounded(input, Math.Min(MaxBackupFile, MaxBackupTotal - total));
                            total += bytes.Length;
                            item.Files.Add(new PluginBackupFile { Path = name, Base64 = Convert.ToBase64String(bytes) });
                        }
                    }
                    document.Plugins.Add(item);
                }
                if (document.Plugins.Count == 0) return null;
                return EncodeBackup(document);
            }
        }

        private static byte[] EncodeBackup(PluginBackupDocument document)
        {
            ValidateBackup(document);
            using (MemoryStream output = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(PluginBackupDocument)).WriteObject(output, document);
                if (output.Length > MaxBackupDocument) Reject(LocalizeText("Слишком большой архив данных плагинов.", "Plugin data archive is too large."));
                return output.ToArray();
            }
        }

        private static void ValidateBackup(PluginBackupDocument document)
        {
            if (document == null || document.SchemaVersion != 1 || document.Plugins == null ||
                document.Plugins.Count > 256) Reject(LocalizeText("Некорректный список резервных копий плагинов.", "Invalid plugin backup list."));
            HashSet<string> ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int total = 0;
            foreach (PluginBackupItem item in document.Plugins)
            {
                if (item == null) Reject(LocalizeText("Некорректная запись плагина.", "Invalid plugin entry."));
                ValidateId(item.Id);
                if (!ids.Add(item.Id) || String.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 100 ||
                    item.Version == null || !VersionPattern.IsMatch(item.Version) || item.Files == null ||
                    item.Files.Count > 64 || (!item.DataIncluded && item.Files.Count != 0))
                    Reject(LocalizeText("Некорректная запись плагина в архиве.", "Invalid plugin entry in archive."));
                List<string> paths = new List<string>();
                foreach (PluginBackupFile file in item.Files)
                {
                    if (file == null || file.Base64 == null || file.Base64.Length > ((MaxBackupFile + 2) / 3) * 4)
                        Reject(LocalizeText("Некорректный файл данных плагина.", "Invalid plugin data file."));
                    paths.Add(file.Path);
                    byte[] bytes;
                    try { bytes = Convert.FromBase64String(file.Base64); }
                    catch (FormatException error) { throw new InvalidDataException(LocalizeText("Некорректные данные плагина.", "Invalid plugin data."), error); }
                    if (bytes.Length > MaxBackupFile || bytes.Length > MaxBackupTotal - total)
                        Reject(LocalizeText("Превышен лимит данных плагинов.", "Plugin data size limit exceeded."));
                    total += bytes.Length;
                }
                ValidateBackupPaths(paths.ToArray());
            }
        }

        internal static byte[] ReadBackupBytes(Stream input)
        {
            byte[] bytes = ReadBounded(input, MaxBackupDocument);
            DecodeBackup(bytes);
            return bytes;
        }

        private static PluginBackupDocument DecodeBackup(byte[] bytes)
        {
            PluginBackupDocument document;
            using (MemoryStream input = new MemoryStream(bytes, false))
                document = (PluginBackupDocument)new DataContractJsonSerializer(typeof(PluginBackupDocument)).ReadObject(input);
            ValidateBackup(document);
            return document;
        }

        internal string RecoveredPath()
        {
            PlainIfPresent(root);
            string path = Path.Combine(root, "recovered-backup.json");
            PlainIfPresent(path);
            return path;
        }

        internal List<PluginBackupItem> ReadRecovered()
        {
            lock (CommitGate)
            {
                string path = RecoveredPath();
                if (!File.Exists(path)) return new List<PluginBackupItem>();
                using (FileStream input = File.OpenRead(path))
                    return DecodeBackup(ReadBounded(input, MaxBackupDocument)).Plugins;
            }
        }

        internal void ApplyRecoveredData(string id, string version, string backupRoot)
        {
            lock (CommitGate)
            {
                PluginManifest manifest = ReadInstalled(id);
                if (manifest.Version != version) Reject(LocalizeText("Для восстановления нужна та же версия плагина.", "Restoring requires the same plugin version."));
                if (!Approved(Child(InstalledRoot, id), manifest)) Reject(LocalizeText("Плагин не подтверждён.", "Plugin is not approved."));
                PluginBackupItem item = ReadRecovered().Find(delegate(PluginBackupItem x) { return x.Id == id; });
                if (item == null || item.Version != version || !item.DataIncluded || item.Files.Count == 0)
                    Reject(LocalizeText("Нет подходящих сохранённых данных плагина.", "No suitable saved plugin data found."));
                HashSet<string> allowed = new HashSet<string>(manifest.BackupFiles ?? new string[0], StringComparer.Ordinal);
                foreach (PluginBackupFile file in item.Files)
                    if (!allowed.Contains(file.Path)) Reject(LocalizeText("Плагин не разрешает восстановление файла: ", "Plugin does not allow restoring file: ") + file.Path);
                if (String.IsNullOrWhiteSpace(backupRoot)) Reject(LocalizeText("Сначала выберите папку резервных копий AppShelf.", "Choose an AppShelf backup folder first."));
                // Keep the plugin disabled even if rollback fails; never automatically
                // run code against a partly restored data set after restart.
                SetEnabled(id, false);
                string safety = Path.Combine(backupRoot, "BeforeRestore", "plugin-" + id + "-" + Guid.NewGuid().ToString("N"));
                // Save only affected existing files; never copy or delete other plugin data.
                List<string> touched = new List<string>();
                HashSet<string> existed = new HashSet<string>(StringComparer.Ordinal);
                foreach (PluginBackupFile file in item.Files)
                {
                    string active = DataFile(id, file.Path);
                    if (Directory.Exists(active)) Reject(LocalizeText("Конфликт файла данных: ", "Data file conflict: ") + file.Path);
                    if (File.Exists(active))
                    {
                        string old = Child(safety, file.Path);
                        Directory.CreateDirectory(Path.GetDirectoryName(old));
                        File.Copy(active, old);
                        existed.Add(file.Path);
                    }
                }
                try
                {
                    foreach (PluginBackupFile file in item.Files)
                    {
                        string active = DataFile(id, file.Path);
                        Directory.CreateDirectory(Path.GetDirectoryName(active));
                        string temp = active + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try
                        {
                            byte[] bytes = Convert.FromBase64String(file.Base64);
                            using (FileStream output = new FileStream(temp, FileMode.CreateNew))
                            { output.Write(bytes, 0, bytes.Length); output.Flush(true); }
                            if (existed.Contains(file.Path)) File.Replace(temp, active, null);
                            else File.Move(temp, active);
                            touched.Add(file.Path);
                        }
                        finally { if (File.Exists(temp)) File.Delete(temp); }
                    }
                }
                catch (Exception error)
                {
                    List<Exception> rollback = new List<Exception>();
                    foreach (string name in touched)
                    {
                        try
                        {
                            string active = DataFile(id, name);
                            if (existed.Contains(name)) File.Copy(Child(safety, name), active, true);
                            else File.Delete(active);
                        }
                        catch (Exception failure) { rollback.Add(failure); }
                    }
                    if (rollback.Count != 0)
                        throw new IOException(LocalizeText("Не удалось полностью отменить восстановление. Предыдущие файлы: ", "Could not fully roll back restore. Previous files: ") + safety,
                            new AggregateException(rollback));
                    throw new IOException(LocalizeText("Восстановление данных отменено. Предыдущие файлы: ", "Data restore rolled back. Previous files: ") + safety, error);
                }
            }
        }

        private static bool Approved(string directory, PluginManifest manifest)
        {
            string file = Path.Combine(directory, "approved.flag");
            return File.Exists(file) && new FileInfo(file).Length <= 32 &&
                File.ReadAllText(file) == manifest.Version;
        }

        internal List<InstalledPlugin> List()
        {
            EnsureInstalledRoot();
            lock (CommitGate)
            {
            List<InstalledPlugin> result = new List<InstalledPlugin>();
            HashSet<string> pending = new HashSet<string>(StringComparer.Ordinal);
            foreach (string file in Directory.GetFiles(InstalledRoot, ".update-*.json"))
            {
                string name = Path.GetFileName(file);
                string id = name.Substring(8, name.Length - 13);
                try { RecoverOrThrow(id); }
                catch (Exception error)
                {
                    pending.Add(id);
                    result.Add(new InstalledPlugin { Id = id, Error = error.Message });
                }
            }
            foreach (string directory in Directory.GetDirectories(InstalledRoot))
            {
                string id = Path.GetFileName(directory);
                if (id.StartsWith(".stage-", StringComparison.Ordinal) ||
                    id.StartsWith(".previous-", StringComparison.Ordinal) || pending.Contains(id)) continue;
                InstalledPlugin row = new InstalledPlugin { Id = id };
                try
                {
                    row.Manifest = ReadInstalled(id);
                    if (!Approved(directory, row.Manifest))
                        Reject(LocalizeText("Нет подтверждения доверия для этой версии.", "No trust approval for this version."));
                    string flag = Path.Combine(directory, "enabled.flag");
                    row.Enabled = File.Exists(flag) && new FileInfo(flag).Length == 0;
                }
                catch (Exception error) { row.Error = error.Message; row.Enabled = false; }
                result.Add(row);
            }
            result.Sort(delegate(InstalledPlugin a, InstalledPlugin b)
            {
                return StringComparer.CurrentCultureIgnoreCase.Compare(
                    a.Manifest == null ? a.Id : a.Manifest.DisplayName,
                    b.Manifest == null ? b.Id : b.Manifest.DisplayName);
            });
            return result;
            }
        }

        // Mirror SetEnabled's on-disk marker for the approved staged version so an
        // update keeps the user's enable state across the atomic directory swap.
        private static void PreserveEnabledFlag(string directory)
        {
            using (FileStream output = new FileStream(Path.Combine(directory, "enabled.flag"),
                FileMode.Create, FileAccess.Write, FileShare.None))
                output.Flush(true);
        }

        // The user's persistent enable choice, without approval or manifest checks;
        // callers that need an executable must still use ReadEnabled.
        internal bool IsEnabled(string id)
        {
            lock (CommitGate)
            {
                string flag = Path.Combine(Child(InstalledRoot, id), "enabled.flag");
                return File.Exists(flag) && new FileInfo(flag).Length == 0;
            }
        }

        internal void SetEnabled(string id, bool enabled)
        {
            lock (CommitGate)
            {
            PluginManifest manifest = ReadInstalled(id);
            string directory = Child(InstalledRoot, id);
            string flag = Path.Combine(directory, "enabled.flag");
            if (enabled)
            {
                if (!Approved(directory, manifest)) Reject(LocalizeText("Нет подтверждения доверия для этой версии.", "No trust approval for this version."));
                using (FileStream output = new FileStream(flag, FileMode.Create, FileAccess.Write, FileShare.None))
                    output.Flush(true);
            }
            else File.Delete(flag);
            }
        }

        // Uninstall package code only. Data deletion requires a separate explicit action.
        internal void Remove(string id)
        {
            ValidateId(id);
            EnsureInstalledRoot();
            lock (CommitGate)
            {
                RecoverOrThrow(id);
                string path = Child(InstalledRoot, id);
                CheckPlainTree(path);
                Directory.Delete(path, true);
                // Consent is not inherited by a later reinstall.
                SetBackupDataEnabled(id, false);
            }
        }
    }
}
