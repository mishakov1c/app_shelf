// AppShelf 2.0 visual system. Pure WPF, no external themes/packages.
// Compatible with the in-box .NET Framework compiler used by Build-AppShelf.cmd.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace AppShelf
{
    // User wallpapers live outside the EXE and remain available when the application updates.
    // A GUID prefix avoids collisions and prevents arbitrary paths in apps.json.
    internal static class CustomBackgroundStore
    {
        internal const long MaxFileBytes = 20L * 1024 * 1024;
        internal static readonly string DirectoryPath =
            Path.Combine(ConfigStore.DirectoryPath, "Backgrounds");

        internal static bool IsValidFileName(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length < 38 || name.Length > 130 ||
                name[32] != '_' || name != Path.GetFileName(name) ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0)
                return false;
            Guid id;
            if (!Guid.TryParseExact(name.Substring(0, 32), "N", out id)) return false;
            string extension = Path.GetExtension(name).ToLowerInvariant();
            return extension == ".jpg" || extension == ".jpeg" || extension == ".png";
        }

        internal static bool IsCustomPreset(string preset)
        {
            return !String.IsNullOrEmpty(preset) &&
                preset.StartsWith("custom:", StringComparison.Ordinal) &&
                IsValidFileName(preset.Substring(7));
        }

        internal static string FilePath(string preset)
        {
            return IsCustomPreset(preset)
                ? Path.Combine(DirectoryPath, preset.Substring(7)) : null;
        }

        internal static string DisplayName(string preset)
        {
            if (!IsCustomPreset(preset)) return "";
            // Keep the original file name, including its extension, in the UI.
            // Only the GUID prefix is an internal implementation detail.
            return preset.Substring(7 + 33);
        }

        internal static List<string> ListPresets()
        {
            List<string> presets = new List<string>();
            if (!Directory.Exists(DirectoryPath)) return presets;
            foreach (string path in Directory.GetFiles(DirectoryPath, "*", SearchOption.TopDirectoryOnly))
            {
                string name = Path.GetFileName(path);
                if (IsValidFileName(name)) presets.Add("custom:" + name);
            }
            presets.Sort(delegate(string a, string b)
            {
                return StringComparer.CurrentCultureIgnoreCase.Compare(DisplayName(a), DisplayName(b));
            });
            return presets;
        }

        private static bool FitsStoredImage(int width, int height)
        {
            return width > 0 && height > 0 && width <= 8192 && height <= 8192 &&
                (long)width * height <= 36000000;
        }

        internal static void ValidateImage(Stream stream, string extension, long maxBytes)
        {
            extension = extension.ToLowerInvariant();
            if (extension != ".jpg" && extension != ".jpeg" && extension != ".png")
                throw new InvalidDataException(UiLanguage.T("Поддерживаются только JPG и PNG.", "Only JPG and PNG are supported."));
            if (stream.Length == 0 || stream.Length > maxBytes)
                throw new InvalidDataException(UiLanguage.T("Недопустимый размер изображения.", "Invalid image size."));
            BitmapDecoder decoder = BitmapDecoder.Create(stream,
                BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder.Frames.Count < 1)
                throw new InvalidDataException(UiLanguage.T("В файле нет изображения.", "File contains no image."));
            BitmapFrame frame = decoder.Frames[0];
            if (!FitsStoredImage(frame.PixelWidth, frame.PixelHeight))
                throw new InvalidDataException(UiLanguage.T("Разрешение изображения слишком большое.", "Image resolution is too high."));
            bool isJpeg = decoder is JpegBitmapDecoder;
            bool isPng = decoder is PngBitmapDecoder;
            if ((extension == ".png" && !isPng) || (extension != ".png" && !isJpeg))
                throw new InvalidDataException(UiLanguage.T("Содержимое изображения не соответствует расширению.", "Image contents do not match its extension."));
            // Reading metadata alone does not detect truncated pixel data.
            int stride = checked((frame.PixelWidth * frame.Format.BitsPerPixel + 7) / 8);
            byte[] row = new byte[stride];
            for (int y = 0; y < frame.PixelHeight; y++)
                frame.CopyPixels(new Int32Rect(0, y, frame.PixelWidth, 1), row, stride, 0);
        }

        // Publish only complete files. A failed copy never occupies a valid library name.
        internal static void CopyImageFile(string source, string destination, bool validate)
        {
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (FileStream input = File.OpenRead(source))
                using (FileStream output = new FileStream(temporary, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None))
                {
                    if (validate && (input.Length == 0 || input.Length > MaxFileBytes))
                        throw new InvalidDataException(UiLanguage.T("Недопустимый размер изображения.", "Invalid image size."));
                    input.CopyTo(output);
                    output.Flush(true);
                }
                if (validate)
                    using (FileStream image = File.OpenRead(temporary))
                        ValidateImage(image, Path.GetExtension(destination), MaxFileBytes);
                File.Move(temporary, destination);
            }
            catch (Exception copyError)
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (Exception cleanupError)
                {
                    throw new AggregateException(UiLanguage.T("Не удалось удалить временный файл изображения.", "Could not delete temporary image file."),
                        copyError, cleanupError);
                }
                throw;
            }
        }

        private const int MaxWallpaperWidth = 3840;
        private const int MaxWallpaperHeight = 2160;

        // Only the imported copy is resized; never rewrite the user's source.
        // Keep the same temporary-file and atomic-publish guarantees as CopyImageFile.
        private static void ImportResizedImage(string source, string destination,
            string extension, int sourceWidth, int sourceHeight)
        {
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                BitmapImage resized = new BitmapImage();
                using (FileStream input = File.OpenRead(source))
                {
                    resized.BeginInit();
                    resized.CacheOption = BitmapCacheOption.OnLoad;
                    resized.StreamSource = input;
                    // Decode at the limiting dimension rather than constructing
                    // a full-resolution bitmap and scaling it in WPF memory.
                    if ((long)MaxWallpaperWidth * sourceHeight <=
                        (long)MaxWallpaperHeight * sourceWidth)
                        resized.DecodePixelWidth = MaxWallpaperWidth;
                    else
                        resized.DecodePixelHeight = MaxWallpaperHeight;
                    resized.EndInit();
                    resized.Freeze();
                }
                if (resized.PixelWidth < 1 || resized.PixelHeight < 1 ||
                    resized.PixelWidth > MaxWallpaperWidth ||
                    resized.PixelHeight > MaxWallpaperHeight)
                    throw new InvalidDataException(UiLanguage.T("Не удалось уменьшить изображение до 3840 × 2160.", "Could not resize image to 3840 × 2160."));

                BitmapEncoder encoder;
                if (extension == ".png")
                    encoder = new PngBitmapEncoder();
                else
                {
                    JpegBitmapEncoder jpeg = new JpegBitmapEncoder();
                    jpeg.QualityLevel = 90;
                    encoder = jpeg;
                }
                encoder.Frames.Add(BitmapFrame.Create(resized));
                using (FileStream output = new FileStream(temporary, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None))
                {
                    encoder.Save(output);
                    output.Flush(true);
                }
                // Validate the final encoded file before making it visible in
                // the library (including all pixels and the existing 20 MiB cap).
                using (FileStream image = File.OpenRead(temporary))
                    ValidateImage(image, extension, MaxFileBytes);
                File.Move(temporary, destination);
            }
            catch (Exception importError)
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (Exception cleanupError)
                {
                    throw new AggregateException(UiLanguage.T("Не удалось удалить временный файл фона.", "Could not delete temporary background file."),
                        importError, cleanupError);
                }
                throw;
            }
        }

        internal static string Import(string source)
        {
            return ImportWithResolution(source, false);
        }

        internal static string ImportWithResolution(string source, bool keepResolution)
        {
            if (!File.Exists(source)) throw new FileNotFoundException(UiLanguage.T("Изображение не найдено.", "Image not found."), source);
            FileInfo details = new FileInfo(source);
            string extension = details.Extension.ToLowerInvariant();
            if (extension != ".jpg" && extension != ".jpeg" && extension != ".png")
                throw new InvalidDataException(UiLanguage.T("Поддерживаются только JPG и PNG.", "Only JPG and PNG are supported."));
            if (details.Length == 0 || details.Length > MaxFileBytes)
                throw new InvalidDataException(UiLanguage.T("Размер изображения должен быть не больше 20 МиБ.", "Image must be no larger than 20 MiB."));

            int sourceWidth;
            int sourceHeight;
            using (FileStream input = File.OpenRead(source))
            {
                BitmapDecoder decoder = BitmapDecoder.Create(input,
                    BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (decoder.Frames.Count < 1)
                    throw new InvalidDataException(UiLanguage.T("В файле нет изображения.", "File contains no image."));
                bool isJpeg = decoder is JpegBitmapDecoder;
                bool isPng = decoder is PngBitmapDecoder;
                if ((extension == ".png" && !isPng) || (extension != ".png" && !isJpeg))
                    throw new InvalidDataException(UiLanguage.T("Содержимое изображения не соответствует расширению.", "Image contents do not match its extension."));
                BitmapFrame frame = decoder.Frames[0];
                sourceWidth = frame.PixelWidth;
                sourceHeight = frame.PixelHeight;
                // Even with decoder downsampling, reject pathological sources.
                if (sourceWidth < 1 || sourceHeight < 1 ||
                    sourceWidth > 16384 || sourceHeight > 16384 ||
                    (long)sourceWidth * sourceHeight > 160000000)
                    throw new InvalidDataException(UiLanguage.T("Исходное изображение слишком большое для безопасной обработки.", "Source image is too large for safe processing."));
            }

            if (keepResolution && !FitsStoredImage(sourceWidth, sourceHeight))
                throw new InvalidDataException(UiLanguage.T(
                    "Для исходного разрешения допустимы до 8192 пикселей по каждой стороне и до 36 Мп. Выберите «До 4K».",
                    "Original resolution allows up to 8192 pixels per side and 36 MP. Select “Up to 4K”."));

            // FileInfo already points to a valid local filename. Preserve its
            // original characters (including spaces, punctuation and Cyrillic).
            // Limit only the stored basename length to keep backup paths bounded.
            string displayName = Path.GetFileNameWithoutExtension(source);
            if (displayName.Length > 90) displayName = displayName.Substring(0, 90);
            displayName = displayName.Trim(' ', '.');
            if (displayName.Length == 0) displayName = UiLanguage.T("Фон", "Background");
            Directory.CreateDirectory(DirectoryPath);
            string fileName = Guid.NewGuid().ToString("N") + "_" + displayName + extension;
            string destination = Path.Combine(DirectoryPath, fileName);
            if (!keepResolution && (sourceWidth > MaxWallpaperWidth || sourceHeight > MaxWallpaperHeight))
                ImportResizedImage(source, destination, extension, sourceWidth, sourceHeight);
            else
                CopyImageFile(source, destination, true);
            return "custom:" + fileName;
        }

        internal static void Delete(string preset)
        {
            string path = FilePath(preset);
            if (path == null) return;
            if (File.Exists(path)) File.Delete(path);
            FluentUi.ForgetCustomBackground(preset);
        }
    }


    // Local rotation references are never exported as portable assets. Missing
    // optional fields keep the legacy static background exactly as it was.
    [DataContract]
    internal sealed class BackgroundRotationSettings
    {
        internal const int DefaultMinutes = 15;
        internal const int MaxMinutes = 1440;
        internal const int MaxFiles = 128;
        [DataMember(Name = "mode", EmitDefaultValue = false)] public string Mode;
        [DataMember(Name = "source", EmitDefaultValue = false)] public string Source;
        [DataMember(Name = "folder", EmitDefaultValue = false)] public string Folder;
        [DataMember(Name = "files", EmitDefaultValue = false)] public List<string> Files;
        [DataMember(Name = "minutes", EmitDefaultValue = false)] public int Minutes;

        internal static bool Active(BackgroundRotationSettings value)
        {
            return value != null && (value.Mode == "startup" || value.Mode == "interval");
        }

        internal static BackgroundRotationSettings Normalize(BackgroundRotationSettings value)
        {
            if (value == null) return null;
            BackgroundRotationSettings result = new BackgroundRotationSettings {
                Mode = Active(value) ? value.Mode : null,
                Source = value.Source == "folder" || value.Source == "library" ? value.Source : null,
                Folder = LocalPath(value.Folder, false),
                Minutes = value.Minutes < 1 || value.Minutes > MaxMinutes ? DefaultMinutes : value.Minutes
            };
            if (value.Files != null)
            {
                HashSet<string> known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string candidate in value.Files)
                {
                    if (known.Count == MaxFiles) break;
                    string path = LocalPath(candidate, true);
                    if (path == null || !known.Add(path)) continue;
                    if (result.Files == null) result.Files = new List<string>();
                    result.Files.Add(path);
                }
            }
            if (Active(result) && (result.Source == "folder" ? result.Folder == null : result.Source == null && result.Files == null))
                result.Mode = null;
            return result;
        }

        // Pure syntax: no file lookup or remote drive request on the UI thread.
        internal static string LocalPath(string path, bool image)
        {
            if (String.IsNullOrWhiteSpace(path) || path.Length < 3 || path.Length > 1024 ||
                !((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z')) ||
                path[1] != ':' || (path[2] != '\\' && path[2] != '/') ||
                path.IndexOf(':', 2) >= 0 || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                return null;
            try
            {
                string full = Path.GetFullPath(path);
                if (image) return ImageExtension(full) ? full : null;
                return full.Length <= 3 ? full : full.TrimEnd('\\', '/');
            }
            catch (ArgumentException) { return null; }
            catch (IOException) { return null; }
            catch (NotSupportedException) { return null; }
        }

        internal static bool ImageExtension(string path)
        {
            string ext = Path.GetExtension(path);
            return String.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool SameSource(BackgroundRotationSettings a, BackgroundRotationSettings b)
        {
            if (a == null || b == null) return a == b;
            if (a.Source != b.Source) return false;
            if (a.Source == "folder") return StringComparer.OrdinalIgnoreCase.Equals(a.Folder, b.Folder);
            if (a.Source == "library") return true;
            int count = a.Files == null ? 0 : a.Files.Count;
            if (count != (b.Files == null ? 0 : b.Files.Count)) return false;
            if (count == 0) return true;
            return new HashSet<string>(a.Files, StringComparer.OrdinalIgnoreCase).SetEquals(b.Files);
        }
    }

    internal sealed class BackgroundRotationImage
    {
        internal readonly ImageBrush Brush;
        internal readonly string Token;
        internal readonly string Name;
        internal BackgroundRotationImage(ImageBrush brush, string token, string name)
        { Brush = brush; Token = token; Name = name; }
    }

    internal static class BackgroundRotationImages
    {
        private const int MaxDirectoryEntries = 16384;
        private const int MaxCandidates = 4096;
        internal const int MaxWidth = 3840;
        internal const int MaxHeight = 2160;
        // Both live and preview use one bounded worker; the decoder/file APIs
        // cannot be forcibly interrupted while inside a native call.
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private static readonly object StateLock = new object();
        private static long _latestStateWrite, _nextStateWrite;

        internal static async Task<BackgroundRotationImage> NextAsync(BackgroundRotationSettings settings,
            string previous, string stateFile, int seed, CancellationToken token,
            int maxWidth = MaxWidth, int maxHeight = MaxHeight)
        {
            maxWidth = Math.Min(MaxWidth, Math.Max(1, maxWidth));
            maxHeight = Math.Min(MaxHeight, Math.Max(1, maxHeight));
            await Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                return await Task.Run(delegate {
                    if (previous == null && stateFile != null) previous = ReadLast(stateFile);
                    return Select(Candidates(settings, token), previous, new Random(seed), token, maxWidth, maxHeight);
                }, token).ConfigureAwait(false);
            }
            finally { Gate.Release(); }
        }

        private static bool IsOrdinaryLocalPath(string path, bool directory)
        {
            // A mapped share, junction, link, or cloud placeholder must not
            // initiate network access or enumerate another subtree.
            DriveType type = new DriveInfo(Path.GetPathRoot(path)).DriveType;
            if (type != DriveType.Fixed && type != DriveType.Removable &&
                type != DriveType.Ram) return false;
            DirectoryInfo parent = directory ? new DirectoryInfo(path) : new FileInfo(path).Directory;
            while (parent != null)
            {
                FileAttributes attributes = parent.Attributes;
                if ((attributes & FileAttributes.ReparsePoint) != 0 ||
                    (attributes & FileAttributes.Directory) == 0) return false;
                parent = parent.Parent;
            }
            return directory || (File.GetAttributes(path) &
                (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0;
        }

        private static List<string> Candidates(BackgroundRotationSettings settings, CancellationToken token)
        {
            List<string> candidates = new List<string>();
            if (settings == null) return candidates;
            if (settings.Source == "library")
            {
                try
                {
                    string root = CustomBackgroundStore.DirectoryPath;
                    if (!IsOrdinaryLocalPath(root, true)) return candidates;
                    var distinct = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    int visited = 0;
                    foreach (string path in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.TopDirectoryOnly))
                    {
                        token.ThrowIfCancellationRequested();
                        if (++visited > MaxDirectoryEntries || candidates.Count == MaxCandidates) break;
                        if (CustomBackgroundStore.IsValidFileName(Path.GetFileName(path)) &&
                            distinct.Add(path)) candidates.Add(path);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (System.Security.SecurityException) { }
                return candidates;
            }
            if (settings.Source != "folder")
            {
                if (settings.Files != null) candidates.AddRange(settings.Files);
                return candidates;
            }
            if (settings.Folder == null) return candidates;
            try
            {
                token.ThrowIfCancellationRequested();
                if (!IsOrdinaryLocalPath(settings.Folder, true)) return candidates;
                int visited = 0;
                foreach (string entry in Directory.EnumerateFileSystemEntries(settings.Folder, "*", SearchOption.TopDirectoryOnly))
                {
                    token.ThrowIfCancellationRequested();
                    if (++visited > MaxDirectoryEntries || candidates.Count >= MaxCandidates) break;
                    string path = BackgroundRotationSettings.LocalPath(entry, true);
                    if (path != null) candidates.Add(path);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            return candidates;
        }

        // Fisher–Yates with injectable Random. Hold back the previously shown
        // path until all alternatives have been tried, including corrupt ones.
        private static BackgroundRotationImage Select(List<string> candidates, string previous,
            Random random, CancellationToken cancellation, int maxWidth, int maxHeight)
        {
            string fallback = null;
            for (int index = candidates.Count - 1; index >= 0; index--)
            {
                cancellation.ThrowIfCancellationRequested();
                int pick = random.Next(index + 1);
                string path = candidates[pick];
                candidates[pick] = candidates[index];
                string id = TokenFor(path);
                if (id == previous) { fallback = path; continue; }
                BackgroundRotationImage result = TryLoad(path, id, cancellation, maxWidth, maxHeight);
                if (result != null) return result;
            }
            return fallback == null ? null : TryLoad(fallback, previous, cancellation, maxWidth, maxHeight);
        }

        private static BackgroundRotationImage TryLoad(string path, string id,
            CancellationToken token, int maxWidth, int maxHeight)
        {
            try
            {
                if (!IsOrdinaryLocalPath(path, false)) return null;
                token.ThrowIfCancellationRequested();
                BitmapImage image = new BitmapImage();
                using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete))
                {
                    if (stream.Length < 1 || stream.Length > CustomBackgroundStore.MaxFileBytes) return null;
                    BitmapDecoder decoder = BitmapDecoder.Create(stream,
                        BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                    string ext = Path.GetExtension(path);
                    if (decoder.Frames.Count != 1 ||
                        (String.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase)
                            ? !(decoder is PngBitmapDecoder) : !(decoder is JpegBitmapDecoder))) return null;
                    BitmapFrame frame = decoder.Frames[0];
                    int width = frame.PixelWidth, height = frame.PixelHeight;
                    if (width <= 0 || height <= 0 || width > 8192 || height > 8192 ||
                        (long)width * height > 36000000) return null;
                    token.ThrowIfCancellationRequested();
                    stream.Position = 0;
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = stream;
                    if (width > maxWidth || height > maxHeight)
                    {
                        if ((long)maxWidth * height <= (long)maxHeight * width)
                            image.DecodePixelWidth = maxWidth;
                        else image.DecodePixelHeight = maxHeight;
                    }
                    image.EndInit();
                    if (image.PixelWidth < 1 || image.PixelHeight < 1 ||
                        image.PixelWidth > maxWidth || image.PixelHeight > maxHeight) return null;
                    image.CopyPixels(new Int32Rect(image.PixelWidth - 1, image.PixelHeight - 1, 1, 1), new byte[16], 16, 0);
                    image.Freeze();
                }
                token.ThrowIfCancellationRequested();
                ImageBrush brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill,
                    AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center };
                brush.Freeze();
                string name = Path.GetFileName(path);
                if (StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(path), CustomBackgroundStore.DirectoryPath) &&
                    CustomBackgroundStore.IsValidFileName(name)) name = CustomBackgroundStore.DisplayName("custom:" + name);
                return new BackgroundRotationImage(brush, id, name);
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (System.Security.SecurityException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (FileFormatException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (COMException) { return null; }
        }

        internal static string TokenFor(string path)
        {
            using (SHA256 hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(path.ToUpperInvariant()))).Replace("-", "");
        }

        private static string ReadLast(string stateFile)
        {
            try
            {
                using (FileStream stream = File.OpenRead(stateFile))
                {
                    if (stream.Length != 64) return null;
                    using (StreamReader reader = new StreamReader(stream, Encoding.ASCII))
                        return reader.ReadToEnd();
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (System.Security.SecurityException) { return null; }
        }

        internal static Task RememberAsync(string stateFile, string token)
        {
            long sequence = Interlocked.Increment(ref _nextStateWrite);
            return Task.Run(delegate {
                lock (StateLock)
                {
                    if (sequence <= _latestStateWrite) return;
                    _latestStateWrite = sequence;
                    string pending = null;
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(stateFile));
                        pending = stateFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        File.WriteAllText(pending, token, Encoding.ASCII);
                        if (File.Exists(stateFile)) File.Replace(pending, stateFile, null);
                        else File.Move(pending, stateFile);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    catch (System.Security.SecurityException) { }
                    finally
                    {
                        try { if (pending != null && File.Exists(pending)) File.Delete(pending); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                        catch (System.Security.SecurityException) { }
                    }
                }
            });
        }
    }


    public sealed partial class MainWindow
    {
        private MenuItem _nextBackgroundMenuItem;
        private DispatcherTimer _backgroundTimer;
        private CancellationTokenSource _backgroundRequest;
        private BackgroundRotationImage _backgroundImage;
        private string _backgroundLastToken;
        private Random _backgroundRandom;
        private DateTime? _backgroundDue;
        private TimeSpan? _backgroundSettingsRemaining;
        private bool _backgroundReady, _backgroundClosed, _backgroundSettings, _backgroundSuspended;
        private bool _backgroundInterrupted, _backgroundAwaitingImage;
        private const string BackgroundStateName = "background-rotation-last.txt";

        private void BuildBackgroundRotationMenu(ItemsControl menu)
        {
            _nextBackgroundMenuItem = MenuAction(UiLanguage.T("Следующий фон", "Next background"),
                delegate { RequestBackground(true); });
            _nextBackgroundMenuItem.Tag = "NextMainBackground";
            menu.Items.Add(_nextBackgroundMenuItem);
            UpdateBackgroundMenu();
        }

        private void UpdateBackgroundMenu()
        {
            if (_nextBackgroundMenuItem == null) return;
            bool active = BackgroundRotationSettings.Active(_config.BackgroundRotation);
            _nextBackgroundMenuItem.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            _nextBackgroundMenuItem.IsEnabled = active && _backgroundRequest == null && !_backgroundSettings &&
                !_backgroundSuspended && !_backgroundClosed;
        }

        private void StartBackgroundRotation()
        {
            if (_backgroundReady || _backgroundClosed) return;
            _backgroundReady = true;
            if (BackgroundRotationSettings.Active(_config.BackgroundRotation))
                RequestBackground(false);
        }

        private void ApplyRestingBackground()
        {
            if (_mainBackgroundHost == null) return;
            if (_backgroundImage != null && BackgroundRotationSettings.Active(_config.BackgroundRotation))
                SetMainWallpaper(_backgroundImage.Brush);
            else ApplyMainBackground(_config.MainBackgroundPreset);
        }

        private void CancelBackgroundRequest()
        {
            CancellationTokenSource request = _backgroundRequest;
            _backgroundRequest = null;
            _backgroundAwaitingImage = false;
            if (request != null) request.Cancel();
            if (_backgroundTimer != null) _backgroundTimer.Stop();
        }

        private void StopBackgroundRotation()
        {
            _backgroundClosed = true;
            CancelBackgroundRequest();
            if (_backgroundTimer != null) _backgroundTimer.Tick -= BackgroundTimerTick;
            _backgroundTimer = null;
            _backgroundImage = null;
            UpdateBackgroundMenu();
        }

        private void PauseBackgroundForSettings()
        {
            _backgroundSettings = true;
            _backgroundSettingsRemaining = _backgroundDue.HasValue
                ? _backgroundDue.Value - DateTime.UtcNow : (TimeSpan?)null;
            _backgroundInterrupted |= _backgroundAwaitingImage;
            CancelBackgroundRequest();
            UpdateBackgroundMenu();
        }

        private void RestoreBackgroundAfterSettings(BackgroundRotationSettings previous, bool saved)
        {
            _backgroundSettings = false;
            BackgroundRotationSettings current = _config.BackgroundRotation;
            bool active = BackgroundRotationSettings.Active(current);
            bool changed = saved && active && (!BackgroundRotationSettings.Active(previous) ||
                !BackgroundRotationSettings.SameSource(current, previous));
            if (!active || changed)
            {
                _backgroundImage = null;
                _backgroundDue = null;
                _backgroundInterrupted = active;
            }
            else if (saved && current.Mode == "interval" &&
                (previous.Mode != current.Mode || previous.Minutes != current.Minutes))
                _backgroundDue = DateTime.UtcNow.AddMinutes(current.Minutes);
            else if (_backgroundSettingsRemaining.HasValue)
                _backgroundDue = DateTime.UtcNow + (_backgroundSettingsRemaining.Value < TimeSpan.Zero
                    ? TimeSpan.Zero : _backgroundSettingsRemaining.Value);
            _backgroundSettingsRemaining = null;
            if (current == null || current.Mode != "interval") _backgroundDue = null;
            if (saved) ApplyRestingBackground();
            if (_backgroundReady && !_backgroundSuspended && _backgroundInterrupted && active)
                RequestBackground(false);
            else ArmBackgroundTimer();
            UpdateBackgroundMenu();
        }

        private void BackgroundTimerTick(object sender, EventArgs e)
        {
            if (_backgroundTimer != null) _backgroundTimer.Stop();
            if (_backgroundDue.HasValue && DateTime.UtcNow >= _backgroundDue.Value)
                RequestBackground(false);
            else ArmBackgroundTimer();
        }

        private void ArmBackgroundTimer()
        {
            if (_backgroundTimer != null) _backgroundTimer.Stop();
            if (!_backgroundReady || _backgroundClosed || _backgroundSettings || _backgroundSuspended ||
                !_backgroundDue.HasValue || _backgroundRequest != null ||
                !BackgroundRotationSettings.Active(_config.BackgroundRotation) ||
                _config.BackgroundRotation.Mode != "interval") return;
            if (_backgroundTimer == null)
            {
                _backgroundTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
                _backgroundTimer.Tick += BackgroundTimerTick;
            }
            TimeSpan remaining = _backgroundDue.Value - DateTime.UtcNow;
            _backgroundTimer.Interval = remaining < TimeSpan.FromMilliseconds(50)
                ? TimeSpan.FromMilliseconds(50) : remaining;
            _backgroundTimer.Start();
        }

        private void BackgroundPowerEvent(int action)
        {
            if (action == 4) // PBT_APMSUSPEND
            {
                _backgroundSuspended = true;
                _backgroundInterrupted |= _backgroundAwaitingImage;
                CancelBackgroundRequest();
                UpdateBackgroundMenu();
            }
            else if (action == 18 || (action == 7 && _backgroundSuspended))
            {
                // PBT_APMRESUMEAUTOMATIC runs even without an attached desktop;
                // an additional interactive resume must not repeat the change.
                _backgroundSuspended = false;
                if (!_backgroundSettings && (_backgroundInterrupted ||
                    (_backgroundDue.HasValue && _backgroundDue.Value <= DateTime.UtcNow)))
                    RequestBackground(false);
                else ArmBackgroundTimer();
                UpdateBackgroundMenu();
            }
        }

        private Size BackgroundPixelBudget()
        {
            // Regular launcher windows should not retain a 4K bitmap. Allow
            // moderate enlargement without redecoding on every resize/DPI event.
            PresentationSource source = PresentationSource.FromVisual(_mainBackgroundHost);
            Matrix device = source == null || source.CompositionTarget == null
                ? Matrix.Identity : source.CompositionTarget.TransformToDevice;
            return new Size(
                Math.Min(BackgroundRotationImages.MaxWidth, Math.Max(1280, Math.Ceiling(_mainBackgroundHost.ActualWidth * device.M11))),
                Math.Min(BackgroundRotationImages.MaxHeight, Math.Max(800, Math.Ceiling(_mainBackgroundHost.ActualHeight * device.M22))));
        }

        private async void RequestBackground(bool manual)
        {
            BackgroundRotationSettings settings = _config.BackgroundRotation;
            if (!_backgroundReady || _backgroundClosed || _backgroundSettings || _backgroundSuspended ||
                _backgroundRequest != null || !BackgroundRotationSettings.Active(settings)) return;
            _backgroundInterrupted = false;
            if (_backgroundTimer != null) _backgroundTimer.Stop();
            _backgroundDue = null;
            CancellationTokenSource request = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            _backgroundRequest = request;
            _backgroundAwaitingImage = true;
            UpdateBackgroundMenu();
            string stateFile = Path.Combine(ConfigStore.LocalDataDirectory, BackgroundStateName);
            try
            {
                if (_backgroundRandom == null) _backgroundRandom = new Random();
                Size budget = BackgroundPixelBudget();
                BackgroundRotationImage next = await BackgroundRotationImages.NextAsync(settings,
                    _backgroundLastToken, stateFile, _backgroundRandom.Next(), request.Token,
                    (int)budget.Width, (int)budget.Height);
                if (_backgroundRequest != request || request.IsCancellationRequested || _backgroundClosed) return;
                _backgroundAwaitingImage = false;
                _backgroundImage = next;
                ApplyRestingBackground();
                if (next != null)
                {
                    _backgroundLastToken = next.Token;
                    if (_canSave) await BackgroundRotationImages.RememberAsync(stateFile, next.Token);
                }
                else if (manual)
                    ShowStatusMessage(UiLanguage.T("Нет доступных изображений. Показан статический фон.",
                        "No usable images. Showing the static background."), true);
            }
            catch (OperationCanceledException)
            {
                if (_backgroundRequest == request && manual)
                    ShowStatusMessage(UiLanguage.T("Не удалось загрузить фон вовремя.", "Background loading timed out."), true);
            }
            finally
            {
                if (_backgroundRequest == request)
                {
                    _backgroundRequest = null;
                    _backgroundAwaitingImage = false;
                    if (settings.Mode == "interval")
                        _backgroundDue = DateTime.UtcNow.AddMinutes(settings.Minutes);
                    ArmBackgroundTimer();
                    UpdateBackgroundMenu();
                }
                request.Dispose();
            }
        }

        private sealed class BackgroundRotationEditor
        {
            internal readonly StackPanel View = new StackPanel();
            private readonly MainWindow _owner;
            private readonly Window _dialog;
            private readonly ComboBox _mode, _source;
            private readonly TextBox _minutes;
            private readonly TextBlock _folderLabel, _hint, _status;
            private readonly ListBox _files;
            private readonly Border _preview;
            private readonly Button _chooseFolder, _remove, _previewButton;
            private CancellationTokenSource _request;
            private string _folder, _previewToken;
            private bool _disposed;
            private FrameworkElement _invalidControl;
            internal bool HasDraftChanges { get; private set; }
            internal Action ModeChanged;
            internal bool Automatic { get { return Choice(_mode) != null; } }

            internal BackgroundRotationEditor(MainWindow owner, Window dialog, Panel staticFields,
                BackgroundRotationSettings settings)
            {
                _owner = owner; _dialog = dialog;
                settings = settings ?? new BackgroundRotationSettings { Minutes = BackgroundRotationSettings.DefaultMinutes };
                _mode = Select("MainBackgroundMode",
                    Pair(null, UiLanguage.T("Статический", "Static")),
                    Pair("startup", UiLanguage.T("Случайный при запуске", "Random on startup")),
                    Pair("interval", UiLanguage.T("Менять по интервалу", "Rotate at an interval")));
                _mode.SelectedIndex = settings.Mode == "startup" ? 1 : settings.Mode == "interval" ? 2 : 0;
                View.Children.Add(Label(UiLanguage.T("Режим фона", "Background mode"), _mode));
                View.Children.Add(_mode);
                View.Children.Add(staticFields);
                StackPanel rotating = new StackPanel();
                View.Children.Add(rotating);
                _source = Select("MainBackgroundSource",
                    Pair("library", UiLanguage.T("Коллекция фонов AppShelf", "AppShelf wallpaper collection")),
                    Pair("folder", UiLanguage.T("Локальная папка", "Local folder")),
                    Pair(null, UiLanguage.T("Отдельный список изображений", "Separate image list")));
                _source.SelectedIndex = settings.Source == "folder" ? 1 :
                    settings.Source == "library" || settings.Files == null ? 0 : 2;
                rotating.Children.Add(Label(UiLanguage.T("Источник изображений", "Image source"), _source));
                rotating.Children.Add(_source);
                StackPanel interval = new StackPanel { Margin = new Thickness(0, 0, 0, 9) };
                _minutes = new TextBox { Tag = "MainBackgroundMinutes", Text = settings.Minutes.ToString(),
                    MaxLength = 4, MinHeight = 30, Width = 98, HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 3, 0, 0) };
                interval.Children.Add(Label(UiLanguage.T("Интервал, минуты (1–1440)", "Interval in minutes (1–1440)"), _minutes));
                interval.Children.Add(_minutes);
                rotating.Children.Add(interval);
                StackPanel folderFields = new StackPanel();
                _folder = settings.Folder;
                _chooseFolder = ButtonFor("ChooseMainBackgroundFolder", UiLanguage.T("Выбрать папку…", "Choose folder…"));
                _chooseFolder.Click += delegate { ChooseFolder(); };
                folderFields.Children.Add(_chooseFolder);
                _folderLabel = Text("", 12, MutedBrush);
                _folderLabel.TextWrapping = TextWrapping.Wrap;
                _folderLabel.Margin = new Thickness(0, 2, 0, 6);
                folderFields.Children.Add(_folderLabel);
                rotating.Children.Add(folderFields);
                StackPanel fileFields = new StackPanel();
                _files = new ListBox { Tag = "MainBackgroundFiles", Height = 84, SelectionMode = SelectionMode.Extended,
                    Margin = new Thickness(0, 2, 0, 6) };
                System.Windows.Automation.AutomationProperties.SetName(_files, UiLanguage.T("Изображения для смены фона", "Images for background rotation"));
                FluentUi.StyleBottomPanelInputs(_source, _files);
                if (settings.Files != null) AddFiles(settings.Files, false);
                fileFields.Children.Add(_files);
                WrapPanel actions = new WrapPanel();
                Button add = ButtonFor("AddMainBackgroundFiles", UiLanguage.T("Добавить изображения…", "Add images…"));
                add.Click += delegate { PickFiles(); };
                actions.Children.Add(add);
                _remove = ButtonFor("RemoveMainBackgroundFiles", UiLanguage.T("Убрать из списка", "Remove from list"));
                _remove.Click += delegate {
                    List<object> picked = new List<object>();
                    foreach (object entry in _files.SelectedItems) picked.Add(entry);
                    foreach (object entry in picked) _files.Items.Remove(entry);
                    ResetPreview();
                };
                _remove.IsEnabled = false;
                _files.SelectionChanged += delegate { _remove.IsEnabled = _files.SelectedItems.Count > 0; };
                actions.Children.Add(_remove);
                fileFields.Children.Add(actions);
                rotating.Children.Add(fileFields);
                _hint = Text("", 12, MutedBrush);
                _hint.TextWrapping = TextWrapping.Wrap;
                _hint.Margin = new Thickness(0, 3, 0, 6);
                rotating.Children.Add(_hint);
                _previewButton = ButtonFor("PreviewMainBackground", UiLanguage.T("Предпросмотр", "Preview"));
                _previewButton.Click += delegate { Preview(); };
                rotating.Children.Add(_previewButton);
                _status = Text("", 12, MutedBrush);
                _status.TextWrapping = TextWrapping.Wrap;
                rotating.Children.Add(_status);
                _preview = new Border { Tag = "MainBackgroundRotationPreview", Height = 115,
                    Margin = new Thickness(0, 6, 0, 0), CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1), BorderBrush = StrokeBrush, Visibility = Visibility.Collapsed };
                rotating.Children.Add(_preview);
                Action refresh = delegate {
                    staticFields.Visibility = Automatic ? Visibility.Collapsed : Visibility.Visible;
                    rotating.Visibility = Automatic ? Visibility.Visible : Visibility.Collapsed;
                    interval.Visibility = Choice(_mode) == "interval" ? Visibility.Visible : Visibility.Collapsed;
                    bool folder = Choice(_source) == "folder";
                    folderFields.Visibility = folder ? Visibility.Visible : Visibility.Collapsed;
                    bool library = Choice(_source) == "library";
                    fileFields.Visibility = folder || library ? Visibility.Collapsed : Visibility.Visible;
                    _folderLabel.Text = _folder ?? UiLanguage.T("Папка не выбрана", "No folder selected");
                    _hint.Text = folder ? UiLanguage.T("JPG и PNG из этой папки, без вложенных папок.",
                        "JPG and PNG from this folder only; subfolders are not included.") :
                        library ? UiLanguage.T("Используются уже добавленные фоны. Повторно добавлять их не нужно.",
                            "Uses your existing wallpapers; nothing needs to be added again.") :
                        UiLanguage.T("JPG и PNG. Убираются только из списка: исходные файлы не меняются.",
                            "JPG and PNG. Removing an entry does not change the original file.");
                };
                _mode.SelectionChanged += delegate { ResetPreview(); refresh(); if (ModeChanged != null) ModeChanged(); };
                _source.SelectionChanged += delegate { ResetPreview(); refresh(); };
                _minutes.TextChanged += delegate { HasDraftChanges = true; if (_request == null) _status.Text = ""; };
                dialog.Closed += delegate { Close(); };
                refresh();
            }

            private static KeyValuePair<string, string> Pair(string key, string title)
            { return new KeyValuePair<string, string>(key, title); }
            private static ComboBox Select(string tag, params KeyValuePair<string, string>[] choices)
            {
                ComboBox combo = new ComboBox { Tag = tag, MinHeight = 33, Margin = new Thickness(0, 4, 0, 9) };
                foreach (var item in choices)
                    combo.Items.Add(new ComboBoxItem { Tag = item.Key, Content = item.Value });
                FluentUi.StyleComboBox(combo);
                return combo;
            }
            private static string Choice(ComboBox combo)
            { ComboBoxItem item = combo.SelectedItem as ComboBoxItem; return item == null ? null : item.Tag as string; }
            private static TextBlock Label(string label, Control target)
            {
                System.Windows.Automation.AutomationProperties.SetName(target, label);
                return Text(label, 12, MutedBrush);
            }
            private static Button ButtonFor(string tag, string title)
            {
                Button button = ActionButton(title, false);
                button.Tag = tag;
                button.HorizontalAlignment = HorizontalAlignment.Left;
                button.Margin = new Thickness(0, 0, 8, 6);
                return button;
            }

            private void ChooseFolder()
            {
                using (System.Windows.Forms.FolderBrowserDialog picker = new System.Windows.Forms.FolderBrowserDialog())
                {
                    picker.Description = UiLanguage.T("Выбери локальную папку с фонами AppShelf.", "Choose a local folder with AppShelf backgrounds.");
                    picker.ShowNewFolderButton = false;
                    // Don't contact the previously saved path before the user chooses it.
                    if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                    string folder = BackgroundRotationSettings.LocalPath(picker.SelectedPath, false);
                    if (folder == null)
                    {
                        _status.Text = UiLanguage.T("Выбери папку на локальном диске.", "Choose a folder on a local drive.");
                        return;
                    }
                    SetFolder(folder);
                }
            }

            private void SetFolder(string folder)
            {
                _folder = folder; _folderLabel.Text = folder;
                ResetPreview();
            }

            private void PickFiles()
            {
                Microsoft.Win32.OpenFileDialog picker = new Microsoft.Win32.OpenFileDialog {
                    Title = UiLanguage.T("Добавить изображения в список AppShelf", "Add images to the AppShelf list"),
                    Filter = UiLanguage.T("Изображения (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png",
                        "Images (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png"),
                    Multiselect = true, CheckFileExists = true, RestoreDirectory = true
                };
                if (picker.ShowDialog(_dialog) == true) AddFiles(picker.FileNames, true);
            }

            private void AddFiles(IEnumerable<string> selected, bool editing)
            {
                HashSet<string> existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (ListBoxItem item in _files.Items) existing.Add((string)item.Tag);
                bool capped = false;
                foreach (string entry in selected)
                {
                    string path = BackgroundRotationSettings.LocalPath(entry, true);
                    if (path == null || existing.Contains(path)) continue;
                    if (existing.Count >= BackgroundRotationSettings.MaxFiles) { capped = true; break; }
                    existing.Add(path);
                    _files.Items.Add(new ListBoxItem { Tag = path, ToolTip = path,
                        Content = new TextBlock { Text = Path.GetFileName(path), TextTrimming = TextTrimming.CharacterEllipsis } });
                }
                if (!editing) return;
                ResetPreview();
                if (capped)
                    _status.Text = UiLanguage.T("В списке может быть до 128 изображений.", "The list can hold up to 128 images.");
            }

            internal bool TryGet(out BackgroundRotationSettings result, bool preview)
            {
                int minutes;
                bool number = Int32.TryParse(_minutes.Text, out minutes) &&
                    minutes >= 1 && minutes <= BackgroundRotationSettings.MaxMinutes;
                string source = Choice(_source);
                string mode = Choice(_mode);
                result = null;
                if (mode == "interval" && !number && !preview)
                {
                    _status.Text = UiLanguage.T("Введи целое число от 1 до 1440.", "Enter a whole number from 1 to 1440.");
                    _invalidControl = _minutes;
                    FocusInvalid();
                    return false;
                }
                if (mode != null && (source == "folder" ? String.IsNullOrEmpty(_folder) : source == null && _files.Items.Count == 0))
                {
                    _status.Text = source == "folder"
                        ? UiLanguage.T("Сначала выбери локальную папку.", "Choose a local folder first.")
                        : UiLanguage.T("Сначала добавь хотя бы одно изображение.", "Add at least one image first.");
                    FrameworkElement target = source == "folder" ? (FrameworkElement)_chooseFolder : _files;
                    _invalidControl = target;
                    FocusInvalid();
                    return false;
                }
                List<string> files = new List<string>();
                foreach (ListBoxItem item in _files.Items) files.Add((string)item.Tag);
                minutes = number ? minutes : BackgroundRotationSettings.DefaultMinutes;
                if (mode != null || source == "folder" || _folder != null || files.Count > 0 ||
                    minutes != BackgroundRotationSettings.DefaultMinutes)
                    result = new BackgroundRotationSettings { Mode = mode, Source = source, Folder = _folder,
                        Files = files.Count == 0 ? null : files, Minutes = minutes };
                return true;
            }

            internal void FocusInvalid()
            {
                if (_invalidControl == null) return;
                _invalidControl.BringIntoView(); _invalidControl.Focus();
            }

            private async void Preview()
            {
                if (!Automatic || _disposed) return;
                HasDraftChanges = true;
                BackgroundRotationSettings draft;
                if (!TryGet(out draft, true)) return;
                CancellationTokenSource request = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                _request = request;
                _previewButton.IsEnabled = false;
                _status.Text = UiLanguage.T("Загружаю изображение…", "Loading image…");
                try
                {
                    Size budget = _owner.BackgroundPixelBudget();
                    BackgroundRotationImage next = await BackgroundRotationImages.NextAsync(draft,
                        _previewToken ?? _owner._backgroundLastToken, null, Environment.TickCount, request.Token,
                        (int)budget.Width, (int)budget.Height);
                    if (_disposed || _request != request || request.IsCancellationRequested) return;
                    if (next == null)
                    {
                        _status.Text = UiLanguage.T("Нет доступных изображений. Статический фон не изменён.",
                            "No usable images. The static background is unchanged.");
                        return;
                    }
                    _previewToken = next.Token;
                    _preview.Background = next.Brush;
                    _preview.Visibility = Visibility.Visible;
                    _status.Text = next.Name;
                    _owner.SetMainWallpaper(next.Brush);
                }
                catch (OperationCanceledException)
                {
                    if (!_disposed && _request == request)
                        _status.Text = UiLanguage.T("Не удалось загрузить фон вовремя.", "Background loading timed out.");
                }
                finally
                {
                    if (_request == request) { _request = null; _previewButton.IsEnabled = true; }
                    request.Dispose();
                }
            }

            private void ResetPreview()
            {
                HasDraftChanges = true;
                CancellationTokenSource request = _request;
                _request = null;
                if (request != null) request.Cancel();
                _previewToken = null;
                _preview.Background = null;
                _preview.Visibility = Visibility.Collapsed;
                _status.Text = "";
                _previewButton.IsEnabled = true;
                if (_dialog.IsVisible) _owner.ApplyRestingBackground();
            }

            internal void Close()
            {
                if (_disposed) return;
                _disposed = true;
                CancellationTokenSource request = _request;
                _request = null;
                if (request != null) request.Cancel();
                _preview.Background = null;
            }
        }
    }

    // Only secondary resizable windows use this store. The main window already
    // persists its own size and position in apps.json; no window positions are kept here.
    internal static class WindowSizeStore
    {
        [DataContract]
        private sealed class SavedSize
        {
            [DataMember(Name = "key")] public string Key;
            [DataMember(Name = "width")] public double Width;
            [DataMember(Name = "height")] public double Height;
        }

        private static readonly string FileName =
            Path.Combine(ConfigStore.DirectoryPath, "window-sizes.json");
        private static readonly Dictionary<string, SavedSize> Sizes =
            new Dictionary<string, SavedSize>(StringComparer.Ordinal);
        private static bool _loaded;
        private static bool _maySave = true;

        private static bool ValidSize(double width, double height)
        {
            return !Double.IsNaN(width) && !Double.IsInfinity(width) &&
                !Double.IsNaN(height) && !Double.IsInfinity(height) &&
                width >= 200 && width <= 10000 && height >= 150 && height <= 10000;
        }

        private static void Load()
        {
            if (_loaded) return;
            _loaded = true;
            if (!File.Exists(FileName)) return;
            try
            {
                FileInfo file = new FileInfo(FileName);
                if (file.Length > 65536) throw new InvalidDataException(UiLanguage.T("Файл размеров окон слишком большой.", "Window size file is too large."));
                using (FileStream input = File.OpenRead(FileName))
                {
                    DataContractJsonSerializer serializer =
                        new DataContractJsonSerializer(typeof(List<SavedSize>));
                    List<SavedSize> restored = (List<SavedSize>)serializer.ReadObject(input);
                    if (restored == null || restored.Count > 100)
                        throw new InvalidDataException(UiLanguage.T("Повреждён список размеров окон.", "Window size list is corrupt."));
                    foreach (SavedSize size in restored)
                        if (size != null && !String.IsNullOrWhiteSpace(size.Key) &&
                            size.Key.Length <= 150 && ValidSize(size.Width, size.Height))
                            Sizes[size.Key] = size;
                }
            }
            catch (Exception error)
            {
                // Never overwrite damaged user settings automatically.
                _maySave = false;
                ConfigStore.Log(error);
            }
        }

        private static void Save()
        {
            if (!_maySave) return;
            string temporary = FileName + ".tmp";
            try
            {
                Directory.CreateDirectory(ConfigStore.DirectoryPath);
                List<SavedSize> entries = new List<SavedSize>(Sizes.Values);
                using (FileStream output = new FileStream(temporary, FileMode.Create,
                    FileAccess.Write, FileShare.None))
                {
                    new DataContractJsonSerializer(typeof(List<SavedSize>))
                        .WriteObject(output, entries);
                    output.Flush(true);
                }
                if (File.Exists(FileName))
                    File.Replace(temporary, FileName, FileName + ".bak", true);
                else
                    File.Move(temporary, FileName);
            }
            catch (Exception error) { ConfigStore.Log(error); }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (Exception error) { ConfigStore.Log(error); }
            }
        }

        // Keep the existing saved dialog-size identities independent of the displayed language.
        internal static string CanonicalTitle(string title, double initialWidth)
        {
            if (title.StartsWith("AppShelf — Поля — ", StringComparison.Ordinal) ||
                title.StartsWith("AppShelf — Fields — ", StringComparison.Ordinal))
                return "AppShelf — Поля подборки";
            if (title == "AppShelf — Updates")
                return initialWidth == 650 ? "AppShelf — Обновления" : "AppShelf — обновления";
            switch (title)
            {
                case "AppShelf — Add website": return "AppShelf — Добавить сайт";
                case "AppShelf — Website address": return "AppShelf — Адрес сайта";
                case "AppShelf — About": return "AppShelf — О программе";
                case "AppShelf — Timers": return "AppShelf — Таймеры";
                case "AppShelf — Timer": return "AppShelf — таймер";
                case "AppShelf — Pomodoro": return "AppShelf — Помодоро";
                case "AppShelf — Background gallery": return "AppShelf — галерея фонов";
                case "AppShelf — settings": return "AppShelf — настройки";
                case "AppShelf — Custom interval": return "AppShelf — Свой интервал";
                case "AppShelf — Quick intervals": return "AppShelf — Быстрые интервалы";
                case "AppShelf — Reminders": return "AppShelf — Напоминания";
                case "AppShelf — Confirmation": return "AppShelf — Подтверждение";
                case "AppShelf — Clear history": return "AppShelf — Очистить историю";
                case "AppShelf — New collection": return "AppShelf — Новая подборка";
                case "AppShelf — Collection settings": return "AppShelf — Настройки подборки";
                case "AppShelf — Collection field": return "AppShelf — Поле подборки";
                case "AppShelf — Import collections": return "AppShelf — Импорт подборок";
                case "AppShelf — New entry": return "AppShelf — Новая запись";
                case "AppShelf — Edit entry": return "AppShelf — Изменить запись";
                case "AppShelf — Cover from link": return "AppShelf — Обложка по ссылке";
                case "AppShelf — Import from page text": return "AppShelf — Импорт из текста страницы";
                case "AppShelf — Backups": return "AppShelf — резервные копии";
                case "AppShelf — Extract programs": return "AppShelf — Извлечение программ";
                case "AppShelf — Plugin update": return "AppShelf — Обновление плагина";
                case "AppShelf — Plugin commands": return "AppShelf — Команды плагина";
                case "AppShelf — Add indicator": return "AppShelf — Добавить индикатор";
                case "AppShelf — Add widget": return "AppShelf — Добавить виджет";
                default: return title;
            }
        }

        internal static void Attach(Window window)
        {
            if (window == null || window is MainWindow ||
                (window.ResizeMode != ResizeMode.CanResize &&
                 window.ResizeMode != ResizeMode.CanResizeWithGrip) ||
                window.SizeToContent != SizeToContent.Manual)
                return;
            // Two different reminder dialogs share the title "Напоминания".
            // Their initial (designer) dimensions distinguish their saved sizes.
            // The collection-fields editor title contains a user collection name,
            // which must not create a different setting for every collection.
            if (!ValidSize(window.Width, window.Height)) return;
            string key;
            if (window.GetType() == typeof(Window))
            {
                string title = CanonicalTitle(window.Title ?? "", window.Width);
                // Keep the original shared key even when the first-open ring layout is wider.
                key = title == "AppShelf — Таймеры" ? title + "#620x560" :
                    title + "#" + Math.Round(window.Width) + "x" + Math.Round(window.Height);
            }
            else key = window.GetType().FullName;
            if (String.IsNullOrWhiteSpace(key) || key.Length > 150 ||
                !key.StartsWith("AppShelf", StringComparison.Ordinal))
                return;

            Load();
            SavedSize previous;
            if (Sizes.TryGetValue(key, out previous))
            {
                double maximumWidth = Math.Max(window.MinWidth,
                    SystemParameters.WorkArea.Width - 24);
                double maximumHeight = Math.Max(window.MinHeight,
                    SystemParameters.WorkArea.Height - 24);
                window.Width = Math.Max(window.MinWidth,
                    Math.Min(previous.Width, Math.Min(window.MaxWidth, maximumWidth)));
                window.Height = Math.Max(window.MinHeight,
                    Math.Min(previous.Height, Math.Min(window.MaxHeight, maximumHeight)));
            }
            double startingWidth = window.Width;
            double startingHeight = window.Height;
            Rect closingBounds = Rect.Empty;
            window.Closing += delegate
            {
                // RestoreBounds is cleared once WPF destroys the native window.
                // Capture it now, but save only after an uncancelled close.
                closingBounds = window.WindowState == WindowState.Normal
                    ? new Rect(0, 0, window.ActualWidth, window.ActualHeight)
                    : window.RestoreBounds;
            };
            window.Closed += delegate
            {
                if (!_maySave) return;
                Rect bounds = closingBounds;
                if (!ValidSize(bounds.Width, bounds.Height)) return;
                if (Math.Abs(bounds.Width - startingWidth) < 1 &&
                    Math.Abs(bounds.Height - startingHeight) < 1)
                    return;
                SavedSize old;
                if (Sizes.TryGetValue(key, out old) &&
                    Math.Abs(old.Width - bounds.Width) < 1 &&
                    Math.Abs(old.Height - bounds.Height) < 1)
                    return;
                Sizes[key] = new SavedSize
                {
                    Key = key, Width = Math.Round(bounds.Width), Height = Math.Round(bounds.Height)
                };
                Save();
            };
        }
    }


    // Shared modal replacement for ordinary in-app WPF message boxes.
    // Startup and WPF-render-failure paths deliberately keep native MessageBox.Show.
    internal static class AppDialog
    {
        internal static MessageBoxResult Show(Window owner, string message, string title,
            MessageBoxButton buttons, MessageBoxImage image)
        {
            double width = Math.Min(540, Math.Max(320, SystemParameters.WorkArea.Width - 40));
            Window dialog = new Window
            {
                Title = String.IsNullOrWhiteSpace(title) ? "AppShelf" : title,
                Width = width,
                MinWidth = Math.Min(350, width),
                SizeToContent = SizeToContent.Height,
                MaxHeight = Math.Max(260, SystemParameters.WorkArea.Height - 60),
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                WindowStartupLocation = owner != null && owner.IsVisible
                    ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen
            };
            if (owner != null && owner.IsVisible) dialog.Owner = owner;
            FluentUi.PrepareWindow(dialog);

            DockPanel layout = new DockPanel { Margin = new Thickness(22, 20, 22, 20) };
            dialog.Content = layout;

            StackPanel actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 19, 0, 0)
            };
            DockPanel.SetDock(actions, Dock.Bottom);
            layout.Children.Add(actions);

            Border card = new Border
            {
                Background = FluentUi.Surface,
                BorderBrush = FluentUi.BorderColor,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(16)
            };
            layout.Children.Add(card);

            ScrollViewer scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = Math.Max(135, Math.Min(350, SystemParameters.WorkArea.Height * 0.46))
            };
            FluentUi.StyleSettingsScroll(scroll);
            card.Child = scroll;

            Grid content = new Grid();
            bool withIcon = image != MessageBoxImage.None;
            if (withIcon)
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            if (withIcon)
            {
                bool isError = image == MessageBoxImage.Error;
                bool isWarning = image == MessageBoxImage.Warning;
                Brush tone = isError ? FluentUi.Brush("#FF9298")
                    : isWarning ? FluentUi.Amber : FluentUi.Accent;
                string symbol = isError ? "×" : isWarning ? "!" :
                    image == MessageBoxImage.Question ? "?" : "i";
                Border mark = new Border
                {
                    Width = 34, Height = 34,
                    Background = FluentUi.SurfaceRaised,
                    BorderBrush = tone,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(17),
                    VerticalAlignment = VerticalAlignment.Top,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Child = new TextBlock
                    {
                        Text = symbol, FontSize = 21, FontWeight = FontWeights.SemiBold,
                        Foreground = tone,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                content.Children.Add(mark);
            }

            TextBlock text = new TextBlock
            {
                Text = message ?? "",
                FontSize = 14,
                TextWrapping = TextWrapping.Wrap,
                Foreground = FluentUi.Foreground,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = withIcon ? new Thickness(5, 1, 0, 1) : new Thickness(0)
            };
            Grid.SetColumn(text, withIcon ? 1 : 0);
            content.Children.Add(text);
            scroll.Content = content;

            string[] captions;
            MessageBoxResult[] values;
            switch (buttons)
            {
                case MessageBoxButton.OK:
                    captions = new[] { UiLanguage.T("ОК", "OK") };
                    values = new[] { MessageBoxResult.OK };
                    break;
                case MessageBoxButton.OKCancel:
                    captions = new[] { UiLanguage.T("ОК", "OK"), UiLanguage.T("Отмена", "Cancel") };
                    values = new[] { MessageBoxResult.OK, MessageBoxResult.Cancel };
                    break;
                case MessageBoxButton.YesNo:
                    captions = new[] { UiLanguage.T("Да", "Yes"), UiLanguage.T("Нет", "No") };
                    values = new[] { MessageBoxResult.Yes, MessageBoxResult.No };
                    break;
                case MessageBoxButton.YesNoCancel:
                    captions = new[] { UiLanguage.T("Да", "Yes"), UiLanguage.T("Нет", "No"), UiLanguage.T("Отмена", "Cancel") };
                    values = new[] { MessageBoxResult.Yes, MessageBoxResult.No,
                        MessageBoxResult.Cancel };
                    break;
                default:
                    throw new ArgumentOutOfRangeException("buttons");
            }

            // X and Esc never count as affirmative confirmation.
            MessageBoxResult selected = buttons == MessageBoxButton.OK
                ? MessageBoxResult.OK : buttons == MessageBoxButton.YesNo
                    ? MessageBoxResult.No : MessageBoxResult.Cancel;
            for (int i = 0; i < captions.Length; i++)
            {
                MessageBoxResult answer = values[i];
                bool primary = i == 0;
                Button button = new Button
                {
                    Content = captions[i],
                    MinWidth = 90, MinHeight = 36,
                    Padding = new Thickness(16, 7, 16, 7),
                    Margin = new Thickness(i == 0 ? 0 : 9, 0, 0, 0),
                    Background = primary ? FluentUi.Brush("#29486A") : FluentUi.SurfaceRaised,
                    Foreground = FluentUi.Foreground,
                    BorderBrush = primary ? FluentUi.Accent : FluentUi.BorderColor,
                    BorderThickness = new Thickness(1),
                    FontWeight = FontWeights.SemiBold,
                    Cursor = Cursors.Hand,
                    IsDefault = primary,
                    IsCancel = answer == MessageBoxResult.Cancel ||
                        (buttons == MessageBoxButton.YesNo && answer == MessageBoxResult.No)
                };
                button.Click += delegate { selected = answer; dialog.Close(); };
                actions.Children.Add(button);
            }

            dialog.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key != Key.Escape) return;
                selected = buttons == MessageBoxButton.OK ? MessageBoxResult.OK :
                    buttons == MessageBoxButton.YesNo ? MessageBoxResult.No : MessageBoxResult.Cancel;
                e.Handled = true;
                dialog.Close();
            };
            dialog.ShowDialog();
            return selected;
        }
    }

    internal static class FluentUi
    {
        public static readonly Brush Background = Brush("#0E1420");
        public static readonly Brush Surface = Brush("#192334");
        public static readonly Brush SurfaceRaised = Brush("#222E43");
        public static readonly Brush SurfaceHover = Brush("#30415C");
        public static readonly Brush BorderColor = Brush("#34445B");
        public static readonly Brush Foreground = Brush("#F4F7FD");
        public static readonly Brush Secondary = Brush("#AABAD0");
        public static readonly Brush Accent = Brush("#88B8FF");
        public static readonly Brush Green = Brush("#59D9B4");
        public static readonly Brush Amber = Brush("#FFC77B");
        // Soft translucent state overlays never replace a control's own background.
        public static readonly Brush HoverLayer = Brush("#18FFFFFF");
        public static readonly Brush PressedLayer = Brush("#26000000");

        public static Brush Brush(string hex)
        {
            SolidColorBrush brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        private static readonly Dictionary<string, Style> FocusVisualStyles = new Dictionary<string, Style>();

        public static Style FocusVisualStyleFor(Brush brush, double cornerRadius, Brush contrast = null)
        {
            if (contrast == null) contrast = Background;
            SolidColorBrush solid = brush as SolidColorBrush;
            SolidColorBrush solidContrast = contrast as SolidColorBrush;
            string key = (solid == null ? brush.ToString() : solid.Color.ToString()) + ":" +
                (solidContrast == null ? contrast.ToString() : solidContrast.Color.ToString()) + ":" +
                cornerRadius.ToString(System.Globalization.CultureInfo.InvariantCulture);
            lock (FocusVisualStyles)
            {
                Style cached;
                if (FocusVisualStyles.TryGetValue(key, out cached)) return cached;
                FrameworkElementFactory root = new FrameworkElementFactory(typeof(Grid));
                FrameworkElementFactory outer = new FrameworkElementFactory(typeof(Border));
                outer.SetValue(Border.CornerRadiusProperty, new CornerRadius(cornerRadius));
                outer.SetValue(Border.BorderBrushProperty, brush);
                outer.SetValue(Border.BorderThicknessProperty, new Thickness(2));
                outer.SetValue(FrameworkElement.MarginProperty, new Thickness(1));
                outer.SetValue(UIElement.IsHitTestVisibleProperty, false);
                root.AppendChild(outer);
                FrameworkElementFactory inner = new FrameworkElementFactory(typeof(Border));
                inner.SetValue(Border.CornerRadiusProperty, new CornerRadius(Math.Max(0, cornerRadius - 1)));
                inner.SetValue(Border.BorderBrushProperty, contrast);
                inner.SetValue(Border.BorderThicknessProperty, new Thickness(1));
                inner.SetValue(FrameworkElement.MarginProperty, new Thickness(3));
                inner.SetValue(UIElement.IsHitTestVisibleProperty, false);
                root.AppendChild(inner);
                ControlTemplate template = new ControlTemplate(typeof(Control)) { VisualTree = root };
                Style style = new Style(typeof(Control));
                style.Setters.Add(new Setter(Control.TemplateProperty, template));
                style.Seal();
                FocusVisualStyles.Add(key, style);
                return style;
            }
        }

        private static readonly Dictionary<string, Style> HoverSurfaceStyles = new Dictionary<string, Style>();

        public static Style HoverSurfaceStyle(Brush hover)
        {
            SolidColorBrush solid = hover as SolidColorBrush;
            string key = solid == null ? hover.ToString() : solid.Color.ToString();
            lock (HoverSurfaceStyles)
            {
                Style cached;
                if (HoverSurfaceStyles.TryGetValue(key, out cached)) return cached;
                Style style = new Style(typeof(Border));
                style.Setters.Add(new Setter(Border.BackgroundProperty, Brushes.Transparent));
                Trigger over = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                over.Setters.Add(new Setter(Border.BackgroundProperty, hover));
                style.Triggers.Add(over);
                style.Seal();
                HoverSurfaceStyles.Add(key, style);
                return style;
            }
        }

        public static void ApplyMenuTheme(ContextMenu menu, Brush background, Brush foreground,
            Brush border, Brush muted, Brush accent, Brush highlight)
        {
            if (menu == null) return;
            menu.Resources["UiMenuBackground"] = background;
            menu.Resources["UiMenuForeground"] = foreground;
            menu.Resources["UiMenuBorder"] = border;
            menu.Resources["UiMenuMuted"] = muted;
            menu.Resources["UiMenuAccent"] = accent;
            menu.Resources["UiMenuHighlight"] = highlight;
        }

        // Background presets affect only the main app-list area, not the shared control palette.
        // Vector drawings scale with the window; no raster files, network calls or animations.
        public static string NormalizeMainBackground(string preset)
        {
            // Retired classic/midnight values safely fall back, including old backups.
            if (preset == "blue-arcs" || preset == "graphite" ||
                CustomBackgroundStore.IsCustomPreset(preset)) return preset;
            return "blue-arcs";
        }

        public static Brush MainWindowBackground(string preset)
        {
            preset = NormalizeMainBackground(preset);
            if (preset == "blue-arcs") return BlueArcBackground(850, 440);
            if (CustomBackgroundStore.IsCustomPreset(preset)) return UserBackground(preset, 0, 0);

            // The only remaining non-arc built-in is graphite.
            string baseStart = "#131921";
            string baseEnd = "#1E2A39";
            string glowColor = "#18375977";

            Geometry rectangle = new RectangleGeometry(new Rect(0, 0, 1000, 700));
            LinearGradientBrush baseGradient = new LinearGradientBrush();
            baseGradient.StartPoint = new Point(0, 0);
            baseGradient.EndPoint = new Point(1, 1);
            baseGradient.GradientStops.Add(new GradientStop(
                (Color)ColorConverter.ConvertFromString(baseStart), 0));
            baseGradient.GradientStops.Add(new GradientStop(
                (Color)ColorConverter.ConvertFromString(baseEnd), 1));

            DrawingGroup artwork = new DrawingGroup();
            artwork.Children.Add(new GeometryDrawing(baseGradient, null, rectangle));
            RadialGradientBrush glow = new RadialGradientBrush();
            glow.Center = new Point(0.9, 0.8);
            glow.GradientOrigin = glow.Center;
            glow.RadiusX = 0.75;
            glow.RadiusY = 0.82;
            glow.GradientStops.Add(new GradientStop(
                (Color)ColorConverter.ConvertFromString(glowColor), 0));
            glow.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
            artwork.Children.Add(new GeometryDrawing(glow, null, rectangle));

            if (preset == "graphite")
            {
                artwork.Children.Add(new GeometryDrawing(
                    Brush("#203147"), null, Geometry.Parse(
                    "M 0,0 L 285,0 C 231,55 144,93 0,130 Z")));
                artwork.Children.Add(new GeometryDrawing(
                    Brush("#1D344C"), null, Geometry.Parse(
                    "M 1000,520 C 939,560 898,624 866,700 L 1000,700 Z")));
            }

            DrawingBrush background = new DrawingBrush(artwork);
            background.Viewbox = new Rect(0, 0, 1000, 700);
            background.ViewboxUnits = BrushMappingMode.Absolute;
            background.Viewport = new Rect(0, 0, 1, 1);
            background.ViewportUnits = BrushMappingMode.RelativeToBoundingBox;
            background.Stretch = Stretch.Fill;
            background.TileMode = TileMode.None;
            background.Freeze();
            return background;
        }

        // Keep only one decoded custom image cached. Cycling through large 4K
        // wallpapers in Settings must not retain every preview in memory.
        private static string _cachedCustomPreset;
        private static WeakReference _cachedCustomBrush;
        private static int _cachedScreenWidth, _cachedScreenHeight;

        internal static void ForgetCustomBackground(string preset)
        {
            if (_cachedCustomPreset != preset) return;
            _cachedCustomPreset = null;
            _cachedCustomBrush = null;
        }

        private static Brush UserBackground(string preset, int screenWidth, int screenHeight)
        {
            if (_cachedCustomPreset == preset && _cachedCustomBrush != null &&
                _cachedScreenWidth == screenWidth && _cachedScreenHeight == screenHeight)
            {
                Brush cached = _cachedCustomBrush.Target as Brush;
                if (cached != null) return cached;
            }
            string path = CustomBackgroundStore.FilePath(preset);
            if (path == null || !File.Exists(path)) return MainWindowBackground("graphite");
            try
            {
                using (FileStream stream = File.OpenRead(path))
                {
                    BitmapDecoder decoder = BitmapDecoder.Create(stream,
                        BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                    int width = decoder.Frames[0].PixelWidth, height = decoder.Frames[0].PixelHeight;
                    stream.Position = 0;
                    BitmapImage bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.StreamSource = stream;
                    // UniformToFill crops the longer edge. Size by the larger scale
                    // factor to cover the whole monitor without enlarging a small source.
                    if (screenWidth > 0 && screenHeight > 0 && screenWidth < width && screenHeight < height)
                    {
                        if ((long)screenWidth * height >= (long)screenHeight * width)
                            bitmap.DecodePixelWidth = screenWidth;
                        else bitmap.DecodePixelHeight = screenHeight;
                    }
                    bitmap.EndInit();
                    bitmap.Freeze();
                    ImageBrush brush = new ImageBrush(bitmap);
                    brush.Stretch = Stretch.UniformToFill;
                    brush.AlignmentX = AlignmentX.Center;
                    brush.AlignmentY = AlignmentY.Center;
                    brush.Freeze();
                    _cachedCustomPreset = preset;
                    _cachedScreenWidth = screenWidth;
                    _cachedScreenHeight = screenHeight;
                    _cachedCustomBrush = new WeakReference(brush);
                    return brush;
                }
            }
            catch (Exception ex)
            {
                ConfigStore.Log(ex);
                return MainWindowBackground("graphite");
            }
        }

        // Use unscaled, corner-anchored artwork: previously the same SVG-like paths
        // were stretched to the aspect ratio of the window, turning curves into wedges.
        public static Brush MainWindowBackground(string preset, double width, double height)
        {
            if (CustomBackgroundStore.IsCustomPreset(preset))
                return UserBackground(preset, (int)Math.Ceiling(width), (int)Math.Ceiling(height));
            if (NormalizeMainBackground(preset) != "blue-arcs")
                return MainWindowBackground(preset);
            return BlueArcBackground(width, height);
        }

        private static Brush BlueArcBackground(double width, double height)
        {
            if (Double.IsNaN(width) || Double.IsInfinity(width) || width < 1)
                width = 850;
            if (Double.IsNaN(height) || Double.IsInfinity(height) || height < 1)
                height = 440;

            Rect bounds = new Rect(0, 0, width, height);
            Geometry rectangle = new RectangleGeometry(bounds);
            LinearGradientBrush baseGradient = new LinearGradientBrush();
            baseGradient.StartPoint = new Point(0, 0);
            baseGradient.EndPoint = new Point(1, 1);
            baseGradient.GradientStops.Add(new GradientStop(
                (Color)ColorConverter.ConvertFromString("#0C1934"), 0));
            baseGradient.GradientStops.Add(new GradientStop(
                (Color)ColorConverter.ConvertFromString("#13274B"), 1));

            DrawingGroup artwork = new DrawingGroup();
            artwork.Children.Add(new GeometryDrawing(baseGradient, null, rectangle));

            RadialGradientBrush ambient = new RadialGradientBrush();
            ambient.Center = new Point(0.75, 0.78);
            ambient.GradientOrigin = ambient.Center;
            ambient.RadiusX = 0.88;
            ambient.RadiusY = 0.9;
            ambient.GradientStops.Add(new GradientStop(
                (Color)ColorConverter.ConvertFromString("#183B68A0"), 0));
            ambient.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
            artwork.Children.Add(new GeometryDrawing(ambient, null, rectangle));

            Geometry topCorner = Geometry.Parse(
                "M 0,0 L 320,0 C 291,55 231,101 170,125 C 103,159 48,176 0,191 Z").Clone();
            double topScale = Math.Min(width * 0.31 / 320, height * 0.39 / 191);
            topCorner.Transform = new ScaleTransform(topScale, topScale);
            // Keep a clean silhouette; soften the colour inside, not the curved edge.
            RadialGradientBrush topPaint = new RadialGradientBrush();
            topPaint.Center = new Point(0, 0);
            topPaint.GradientOrigin = topPaint.Center;
            topPaint.RadiusX = 1.1;
            topPaint.RadiusY = 1.1;
            topPaint.GradientStops.Add(new GradientStop(
                (Color)ColorConverter.ConvertFromString("#142B55"), 0));
            topPaint.GradientStops.Add(new GradientStop(
                (Color)ColorConverter.ConvertFromString("#234A8D"), 0.65));
            topPaint.GradientStops.Add(new GradientStop(
                (Color)ColorConverter.ConvertFromString("#2A5AA6"), 1));
            artwork.Children.Add(new GeometryDrawing(topPaint, null, topCorner));

            Geometry lowerCorner = Geometry.Parse(
                "M 440,0 C 397,49 344,91 292,127 C 229,168 192,216 177,270 L 440,270 Z").Clone();
            double lowerScale = Math.Min(width * 0.38 / 440, height * 0.53 / 270);
            TransformGroup anchor = new TransformGroup();
            anchor.Children.Add(new ScaleTransform(lowerScale, lowerScale));
            anchor.Children.Add(new TranslateTransform(
                width - 440 * lowerScale, height - 270 * lowerScale));
            lowerCorner.Transform = anchor;
            RadialGradientBrush lowerPaint = new RadialGradientBrush();
            lowerPaint.Center = new Point(1, 1);
            lowerPaint.GradientOrigin = lowerPaint.Center;
            lowerPaint.RadiusX = 1;
            lowerPaint.RadiusY = 1;
            lowerPaint.GradientStops.Add(new GradientStop(
                (Color)ColorConverter.ConvertFromString("#122340"), 0));
            lowerPaint.GradientStops.Add(new GradientStop(
                (Color)ColorConverter.ConvertFromString("#172F58"), 0.45));
            lowerPaint.GradientStops.Add(new GradientStop(
                (Color)ColorConverter.ConvertFromString("#2859A6"), 1));
            artwork.Children.Add(new GeometryDrawing(lowerPaint, null, lowerCorner));

            DrawingBrush result = new DrawingBrush(artwork);
            result.Viewbox = bounds;
            result.ViewboxUnits = BrushMappingMode.Absolute;
            result.Viewport = new Rect(0, 0, 1, 1);
            result.ViewportUnits = BrushMappingMode.RelativeToBoundingBox;
            result.Stretch = Stretch.Fill;
            result.TileMode = TileMode.None;
            result.Freeze();
            return result;
        }

        // Dark, slightly translucent group cards let the selected backdrop show through,
        // while preserving contrast for group headings and app tiles.
        public const int DefaultTileScalePercent = 100;

        public static int NormalizeTileScale(int? percent)
        {
            return !percent.HasValue || percent.Value < 75 || percent.Value > 125
                ? DefaultTileScalePercent : percent.Value;
        }

        public const int DefaultGroupOpacity = 88;

        public static int NormalizeGroupOpacity(int? opacity)
        {
            if (!opacity.HasValue || opacity.Value < 50 || opacity.Value > 100)
                return DefaultGroupOpacity;
            return opacity.Value;
        }

        private static Color GroupColor(string hex, int opacity)
        {
            Color color = (Color)ColorConverter.ConvertFromString(hex);
            // At 88% retain the exact 2.12.0 alpha; at 100% the group is opaque.
            int alpha = opacity <= DefaultGroupOpacity
                ? (int)Math.Round(color.A * opacity / (double)DefaultGroupOpacity)
                : (int)Math.Round(color.A + (255 - color.A) *
                    (opacity - DefaultGroupOpacity) / (double)(100 - DefaultGroupOpacity));
            return Color.FromArgb((byte)Math.Max(0, Math.Min(255, alpha)),
                color.R, color.G, color.B);
        }

        public static Brush MainGroupBackground(string preset)
        {
            return MainGroupBackground(preset, DefaultGroupOpacity);
        }

        public static Brush MainGroupBackground(string preset, int opacity)
        {
            preset = NormalizeMainBackground(preset);
            opacity = NormalizeGroupOpacity(opacity);
            string from = "#E11B2C49";
            string to = "#D3182943";
            if (preset == "graphite")
            {
                from = "#E223303E";
                to = "#D91C2938";
            }
            LinearGradientBrush gradient = new LinearGradientBrush();
            gradient.StartPoint = new Point(0, 0);
            gradient.EndPoint = new Point(1, 1);
            gradient.GradientStops.Add(new GradientStop(GroupColor(from, opacity), 0));
            gradient.GradientStops.Add(new GradientStop(GroupColor(to, opacity), 1));
            gradient.Freeze();
            return gradient;
        }

        public static Brush MainGroupBorder(string preset)
        {
            preset = NormalizeMainBackground(preset);
            return Brush(preset == "graphite" ? "#63798B9E" : "#56738FAF");
        }

        private static ImageSource _brandImage;

        // PNG is embedded in both the .NET Framework and .NET 8 build paths.
        // OnLoad makes the frozen image independent of its disposed resource stream.
        public static ImageSource BrandImageSource()
        {
            if (_brandImage != null) return _brandImage;
            using (Stream stream = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("AppShelf.Brand.png"))
            {
                if (stream == null) return null;
                BitmapImage image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                _brandImage = image;
                return image;
            }
        }

        public static Brush HeaderGradient()
        {
            LinearGradientBrush gradient = new LinearGradientBrush();
            gradient.StartPoint = new Point(0, 0);
            gradient.EndPoint = new Point(1, 1);
            gradient.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#1C2940"), 0));
            gradient.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#151D2C"), 1));
            gradient.Freeze();
            return gradient;
        }

        public static void Install(Application app)
        {
            app.Resources[typeof(Button)] = ButtonStyle();
            app.Resources[typeof(TextBox)] = TextBoxStyle();
            app.Resources[typeof(CheckBox)] = CheckBoxStyle();
            app.Resources[typeof(Expander)] = ExpanderStyle();
            app.Resources[typeof(ToolTip)] = ToolTipStyle();
            app.Resources["UiMenuBackground"] = Surface;
            app.Resources["UiMenuForeground"] = Foreground;
            app.Resources["UiMenuBorder"] = BorderColor;
            app.Resources["UiMenuMuted"] = Secondary;
            app.Resources["UiMenuAccent"] = Accent;
            app.Resources["UiMenuHighlight"] = HoverLayer;
            app.Resources.MergedDictionaries.Add(ContextMenuResources());
            app.Resources.MergedDictionaries.Add(SelectionResources());
            app.Resources[typeof(ScrollBar)] = (Style)SettingsScrollResources()[typeof(ScrollBar)];
            if (!_toolTipClassHooked)
            {
                _toolTipClassHooked = true;
                EventManager.RegisterClassHandler(typeof(ToolTip), ToolTip.OpenedEvent,
                    new RoutedEventHandler(OnToolTipOpened));
            }
        }

        private static bool _toolTipClassHooked;

        private static Style ToolTipStyle()
        {
            Style style = (Style)XamlReader.Parse(@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ToolTip'>
 <Setter Property='OverridesDefaultStyle' Value='True'/>
 <Setter Property='Background' Value='#222E43'/>
 <Setter Property='Foreground' Value='#F4F7FD'/>
 <Setter Property='BorderBrush' Value='#34445B'/>
 <Setter Property='BorderThickness' Value='1'/>
 <Setter Property='Padding' Value='8,4'/>
 <Setter Property='FontFamily' Value='Segoe UI'/>
 <Setter Property='FontSize' Value='12'/>
 <Setter Property='HasDropShadow' Value='False'/>
 <Setter Property='Template'><Setter.Value>
  <ControlTemplate TargetType='ToolTip'>
   <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
    BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='6'
    Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
    <ContentPresenter Content='{TemplateBinding Content}' ContentTemplate='{TemplateBinding ContentTemplate}'/>
   </Border>
  </ControlTemplate>
 </Setter.Value></Setter>
</Style>");
            return style;
        }

        private static void OnToolTipOpened(object sender, RoutedEventArgs e)
        {
            ToolTip tip = sender as ToolTip;
            FrameworkElement target = tip == null ? null : tip.PlacementTarget as FrameworkElement;
            if (tip == null || target == null || Object.Equals(tip.Tag, "StatusToolTip")) return;
            MouseEventHandler leave = null;
            KeyboardFocusChangedEventHandler lost = null;
            RoutedEventHandler unloaded = null;
            RoutedEventHandler closed = null;
            Action cleanup = delegate
            {
                target.MouseLeave -= leave;
                target.LostKeyboardFocus -= lost;
                target.Unloaded -= unloaded;
                tip.Closed -= closed;
            };
            leave = delegate { tip.IsOpen = false; };
            lost = delegate { tip.IsOpen = false; };
            unloaded = delegate { tip.IsOpen = false; cleanup(); };
            closed = delegate { cleanup(); };
            target.MouseLeave += leave;
            target.LostKeyboardFocus += lost;
            target.Unloaded += unloaded;
            tip.Closed += closed;
        }

        private static ResourceDictionary ContextMenuResources()
        {
            // Keep native MenuItem input, commands, check states and popup navigation.
            // Only WPF controls are styled; NotifyIcon uses a separate WinForms menu.
            ResourceDictionary resources = (ResourceDictionary)XamlReader.Parse(@"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
 <Style TargetType='ContextMenu'>
  <Setter Property='OverridesDefaultStyle' Value='True'/>
  <Setter Property='Background' Value='{DynamicResource UiMenuBackground}'/>
  <Setter Property='Foreground' Value='{DynamicResource UiMenuForeground}'/>
  <Setter Property='BorderBrush' Value='{DynamicResource UiMenuBorder}'/>
  <Setter Property='BorderThickness' Value='1'/>
  <Setter Property='FontFamily' Value='Segoe UI'/>
  <Setter Property='FontSize' Value='12.5'/>
  <Setter Property='Padding' Value='5'/>
  <Setter Property='HasDropShadow' Value='False'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ContextMenu'>
   <Border x:Name='MenuSurface' Background='{TemplateBinding Background}'
    BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'
    CornerRadius='9' Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
    <ScrollViewer CanContentScroll='True' VerticalScrollBarVisibility='Auto'
     HorizontalScrollBarVisibility='Disabled' Focusable='False'>
     <ItemsPresenter KeyboardNavigation.DirectionalNavigation='Cycle'
      KeyboardNavigation.TabNavigation='Cycle' Grid.IsSharedSizeScope='True'/>
    </ScrollViewer>
   </Border>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType='MenuItem'>
  <Setter Property='OverridesDefaultStyle' Value='True'/>
  <Setter Property='Foreground' Value='{DynamicResource UiMenuForeground}'/>
  <Setter Property='Background' Value='Transparent'/>
  <Setter Property='FontFamily' Value='Segoe UI'/>
  <Setter Property='FontSize' Value='12.5'/>
  <Setter Property='Padding' Value='9,7'/>
  <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='MenuItem'>
   <Grid SnapsToDevicePixels='True'>
    <Border x:Name='ItemSurface' Background='{TemplateBinding Background}'
     CornerRadius='5' Padding='{TemplateBinding Padding}'>
     <Grid>
      <Grid.ColumnDefinitions>
       <ColumnDefinition Width='22'/>
       <ColumnDefinition Width='*' SharedSizeGroup='MenuHeader'/>
       <ColumnDefinition Width='Auto' SharedSizeGroup='MenuGesture'/>
       <ColumnDefinition Width='25'/>
      </Grid.ColumnDefinitions>
      <ContentPresenter x:Name='Icon' ContentSource='Icon'
       Width='17' Height='17' HorizontalAlignment='Left' VerticalAlignment='Center'/>
      <Path x:Name='Check' Grid.Column='3' Data='M 2,8 L 6,12 L 14,3' Stroke='{DynamicResource UiMenuAccent}' StrokeThickness='1.8'
       StrokeStartLineCap='Round' StrokeEndLineCap='Round'
       Width='16' Height='16' VerticalAlignment='Center' HorizontalAlignment='Left' Visibility='Collapsed'/>
      <ContentPresenter Grid.Column='1' ContentSource='Header' RecognizesAccessKey='True'
       Margin='3,0,12,0' VerticalAlignment='Center'/>
      <TextBlock x:Name='Gesture' Grid.Column='2' Text='{TemplateBinding InputGestureText}' Foreground='{DynamicResource UiMenuMuted}'
       Margin='8,0,4,0' VerticalAlignment='Center'/>
      <Path x:Name='Arrow' Grid.Column='3' Data='M 1,1 L 5,5 L 1,9'
       Stroke='{DynamicResource UiMenuMuted}' StrokeThickness='1.5' HorizontalAlignment='Right'
       VerticalAlignment='Center' Visibility='Collapsed'/>
     </Grid>
    </Border>
    <Popup x:Name='PART_Popup' IsOpen='{Binding IsSubmenuOpen, RelativeSource={RelativeSource TemplatedParent}}'
     Placement='Right' HorizontalOffset='-1' VerticalOffset='-5'
     AllowsTransparency='True' Focusable='False' PopupAnimation='Fade'>
     <Border x:Name='SubmenuSurface' Background='{DynamicResource UiMenuBackground}' BorderBrush='{DynamicResource UiMenuBorder}'
      BorderThickness='1' CornerRadius='9' Padding='5'
      MaxHeight='{Binding Source={x:Static SystemParameters.WorkArea}, Path=Height}'>
      <ScrollViewer CanContentScroll='True' VerticalScrollBarVisibility='Auto'
       HorizontalScrollBarVisibility='Disabled' Focusable='False'>
       <ItemsPresenter KeyboardNavigation.DirectionalNavigation='Cycle'
        KeyboardNavigation.TabNavigation='Cycle' Grid.IsSharedSizeScope='True'/>
      </ScrollViewer>
     </Border>
    </Popup>
   </Grid>
   <ControlTemplate.Triggers>
    <Trigger Property='HasItems' Value='True'>
     <Setter TargetName='Arrow' Property='Visibility' Value='Visible'/>
    </Trigger>
    <Trigger Property='IsChecked' Value='True'>
     <Setter TargetName='Check' Property='Visibility' Value='Visible'/>
    </Trigger>
    <Trigger Property='IsHighlighted' Value='True'>
     <Setter TargetName='ItemSurface' Property='Background' Value='{DynamicResource UiMenuHighlight}'/>
    </Trigger>
    <Trigger Property='IsSubmenuOpen' Value='True'>
     <Setter TargetName='ItemSurface' Property='Background' Value='{DynamicResource UiMenuHighlight}'/>
    </Trigger>
    <Trigger Property='IsEnabled' Value='False'>
     <Setter Property='Foreground' Value='{DynamicResource UiMenuMuted}'/>
     <Setter TargetName='ItemSurface' Property='Opacity' Value='0.55'/>
    </Trigger>
   </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style x:Key='{x:Static MenuItem.SeparatorStyleKey}' TargetType='Separator'>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Separator'>
   <Border Height='1' Background='{DynamicResource UiMenuBorder}' Margin='9,5'/>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType='Separator' BasedOn='{StaticResource {x:Static MenuItem.SeparatorStyleKey}}'/>
</ResourceDictionary>");
            ResourceDictionary scrollResources = SettingsScrollResources();
            ((Style)resources[typeof(ContextMenu)]).Resources.MergedDictionaries.Add(scrollResources);
            ((Style)resources[typeof(MenuItem)]).Resources.MergedDictionaries.Add(scrollResources);
            return resources;
        }

        public static void PrepareWindow(Window window, bool darkCaption = true, bool rememberSize = true)
        {
            window.Background = Background;
            window.Foreground = Foreground;
            window.FontFamily = new FontFamily("Segoe UI");
            if (darkCaption) window.SourceInitialized += delegate { EnableDarkCaption(window); };
            if (rememberSize) WindowSizeStore.Attach(window);
        }

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private static void EnableDarkCaption(Window window)
        {
            try
            {
                IntPtr handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                int enabled = 1;
                if (DwmSetWindowAttribute(handle, 20, ref enabled, 4) != 0)
                    DwmSetWindowAttribute(handle, 19, ref enabled, 4);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            catch (Exception ex) { ConfigStore.Log(ex); }
        }

        internal static ControlTemplate ButtonTemplate(bool stretchContent = false, double cornerRadius = 9,
            bool borderless = false, bool stretchVertically = false)
        {
            ControlTemplate template = new ControlTemplate(typeof(Button));
            FrameworkElementFactory root = new FrameworkElementFactory(typeof(Grid));
            root.Name = "Root";
            root.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
            FrameworkElementFactory chrome = new FrameworkElementFactory(typeof(Border));
            chrome.Name = "Chrome";
            chrome.SetValue(Border.CornerRadiusProperty, new CornerRadius(cornerRadius));
            chrome.SetValue(Border.BorderThicknessProperty, new Thickness(borderless ? 0 : 1));
            chrome.SetValue(UIElement.IsHitTestVisibleProperty, false);
            chrome.SetBinding(Border.BackgroundProperty,
                new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
            chrome.SetBinding(Border.BorderBrushProperty,
                new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
            root.AppendChild(chrome);
            FrameworkElementFactory state = new FrameworkElementFactory(typeof(Border));
            state.Name = "StateLayer";
            state.SetValue(Border.CornerRadiusProperty, new CornerRadius(cornerRadius));
            state.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            state.SetValue(UIElement.IsHitTestVisibleProperty, false);
            root.AppendChild(state);
            FrameworkElementFactory content = new FrameworkElementFactory(typeof(Border));
            content.Name = "ContentHost";
            content.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            content.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
            content.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            content.SetBinding(Border.PaddingProperty,
                new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
            FrameworkElementFactory presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty,
                stretchContent ? HorizontalAlignment.Stretch : HorizontalAlignment.Center);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty,
                stretchVertically ? VerticalAlignment.Stretch : VerticalAlignment.Center);
            presenter.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
            content.AppendChild(presenter);
            root.AppendChild(content);
            template.VisualTree = root;

            MultiTrigger hover = new MultiTrigger();
            hover.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
            hover.Conditions.Add(new Condition(UIElement.IsEnabledProperty, true));
            hover.Setters.Add(new Setter(Border.BackgroundProperty, HoverLayer, "StateLayer"));
            template.Triggers.Add(hover);
            MultiTrigger pressed = new MultiTrigger();
            pressed.Conditions.Add(new Condition(ButtonBase.IsPressedProperty, true));
            pressed.Conditions.Add(new Condition(UIElement.IsEnabledProperty, true));
            pressed.Setters.Add(new Setter(Border.BackgroundProperty, PressedLayer, "StateLayer"));
            template.Triggers.Add(pressed);
            Trigger disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45, "Root"));
            template.Triggers.Add(disabled);
            return template;
        }

        private static Style ButtonStyle()
        {
            Style style = new Style(typeof(Button));
            style.Setters.Add(new Setter(Control.BackgroundProperty, SurfaceRaised));
            style.Setters.Add(new Setter(Control.ForegroundProperty, Foreground));
            style.Setters.Add(new Setter(Control.BorderBrushProperty, BorderColor));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(13, 8, 13, 8)));
            style.Setters.Add(new Setter(Control.FontSizeProperty, 12.5));
            style.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
            style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 34.0));
            style.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
            style.Setters.Add(new Setter(Control.FocusVisualStyleProperty, FocusVisualStyleFor(Accent, 8)));
            style.Setters.Add(new Setter(ToolTipService.ShowsToolTipOnKeyboardFocusProperty, true));
            style.Setters.Add(new Setter(Control.TemplateProperty, ButtonTemplate()));
            return style;
        }

        internal static Style GroupCollapseButtonStyle()
        {
            Style style = (Style)XamlReader.Parse(@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>
 <Setter Property='Width' Value='28'/><Setter Property='Height' Value='28'/>
 <Setter Property='MinHeight' Value='0'/><Setter Property='Padding' Value='0'/>
 <Setter Property='Cursor' Value='Hand'/><Setter Property='Background' Value='Transparent'/>
 <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>
  <Border x:Name='Hit' Background='{TemplateBinding Background}' CornerRadius='6'>
   <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
  </Border>
  <ControlTemplate.Triggers>
   <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Hit' Property='Background' Value='#263D75BF'/></Trigger>
   <Trigger Property='IsPressed' Value='True'><Setter TargetName='Hit' Property='Background' Value='#403D75BF'/></Trigger>
   <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
  </ControlTemplate.Triggers>
 </ControlTemplate></Setter.Value></Setter>
</Style>");
            style.Setters.Add(new Setter(Control.FocusVisualStyleProperty, FocusVisualStyleFor(Accent, 6)));
            return style;
        }

        // Full-width row for advanced settings and the independent cloud sections.
        internal static readonly Lazy<ControlTemplate> SettingsDisclosureTemplate =
            new Lazy<ControlTemplate>(() => (ControlTemplate)XamlReader.Parse(@"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Expander'>
 <StackPanel>
  <ToggleButton x:Name='HeaderSite' Cursor='Hand' MinHeight='34' HorizontalAlignment='Stretch'
    AutomationProperties.Name='{Binding Header, RelativeSource={RelativeSource TemplatedParent}}'
    Content='{TemplateBinding Header}'
    IsChecked='{Binding IsExpanded, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>
   <ToggleButton.Template><ControlTemplate TargetType='ToggleButton'>
    <Border x:Name='Hit' Background='Transparent' CornerRadius='6' BorderThickness='1' Padding='9,5'>
     <DockPanel VerticalAlignment='Center'>
      <Path x:Name='Chevron' Width='10' Height='10' Margin='0,0,10,0' VerticalAlignment='Center'
        Stretch='Uniform' Data='M2,1 L7,5 L2,9' Stroke='#AABAD0' StrokeThickness='1.6'
        StrokeLineJoin='Round' StrokeStartLineCap='Round' StrokeEndLineCap='Round'/>
      <TextBlock Text='{Binding Content, RelativeSource={RelativeSource TemplatedParent}}'
        TextWrapping='Wrap' FontSize='13' FontWeight='SemiBold' Foreground='#F4F7FD'/>
     </DockPanel>
    </Border>
    <ControlTemplate.Triggers>
     <Trigger Property='IsChecked' Value='True'><Setter TargetName='Chevron' Property='Data' Value='M1,2 L5,7 L9,2'/></Trigger>
     <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Hit' Property='Background' Value='#18FFFFFF'/></Trigger>
     <Trigger Property='IsPressed' Value='True'><Setter TargetName='Hit' Property='Background' Value='#26FFFFFF'/></Trigger>
     <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Hit' Property='BorderBrush' Value='#88B8FF'/></Trigger>
    </ControlTemplate.Triggers>
   </ControlTemplate></ToggleButton.Template>
  </ToggleButton>
  <ContentPresenter x:Name='ExpandSite' ContentSource='Content' Visibility='Collapsed'/>
 </StackPanel>
 <ControlTemplate.Triggers>
  <Trigger Property='IsExpanded' Value='True'><Setter TargetName='ExpandSite' Property='Visibility' Value='Visible'/></Trigger>
 </ControlTemplate.Triggers>
</ControlTemplate>"));

        private static readonly Lazy<ControlTemplate> MainGroupExpanderTemplateValue =
            new Lazy<ControlTemplate>(BuildMainGroupExpanderTemplate);

        internal static ControlTemplate MainGroupExpanderTemplate() { return MainGroupExpanderTemplateValue.Value; }

        private static ControlTemplate BuildMainGroupExpanderTemplate()
        {
            return (ControlTemplate)XamlReader.Parse(@"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Expander'>
 <DockPanel LastChildFill='True'>
  <DockPanel DockPanel.Dock='Top' LastChildFill='True'>
   <ToggleButton x:Name='Collapse' DockPanel.Dock='Left' Width='28' Height='28' Cursor='Hand'
     AutomationProperties.AutomationId='main-app-group-collapse'
     Foreground='{TemplateBinding Foreground}' VerticalAlignment='Center'
     IsChecked='{Binding IsExpanded, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>
    <ToggleButton.Template><ControlTemplate TargetType='ToggleButton'>
     <Border x:Name='Hit' CornerRadius='6' Background='Transparent'>
      <Path x:Name='Chevron' Width='12' Height='7' Stretch='Uniform' HorizontalAlignment='Center' VerticalAlignment='Center'
        Data='M1,1 L6,6 L11,1' Stroke='{TemplateBinding Foreground}' StrokeThickness='1.8'
        StrokeLineJoin='Round' StrokeStartLineCap='Round' StrokeEndLineCap='Round'/>
     </Border>
     <ControlTemplate.Triggers>
      <Trigger Property='IsChecked' Value='True'><Setter TargetName='Chevron' Property='Data' Value='M1,6 L6,1 L11,6'/></Trigger>
      <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Hit' Property='Background' Value='#263D75BF'/></Trigger>
      <Trigger Property='IsPressed' Value='True'><Setter TargetName='Hit' Property='Background' Value='#403D75BF'/></Trigger>
      <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Hit' Property='BorderBrush' Value='#7965A3E6'/><Setter TargetName='Hit' Property='BorderThickness' Value='1'/></Trigger>
     </ControlTemplate.Triggers>
    </ControlTemplate></ToggleButton.Template>
   </ToggleButton>
   <ContentPresenter ContentSource='Header' VerticalAlignment='Stretch'/>
  </DockPanel>
  <ContentPresenter x:Name='ContentSite' ContentSource='Content' Visibility='Collapsed'/>
 </DockPanel>
 <ControlTemplate.Triggers>
  <Trigger Property='IsExpanded' Value='True'><Setter TargetName='ContentSite' Property='Visibility' Value='Visible'/></Trigger>
 </ControlTemplate.Triggers>
</ControlTemplate>");
        }

        // A header owns free space and decorations, never an interactive child.
        internal static bool IsFreeGroupHeaderSource(FrameworkElement header, object source)
        {
            DependencyObject node = source as DependencyObject;
            while (node != null)
            {
                if (Object.ReferenceEquals(node, header)) return true;
                if (node is ButtonBase || node is TextBoxBase || node is Selector || node is MenuItem ||
                    node is System.Windows.Documents.Hyperlink || (node is FrameworkElement && ((FrameworkElement)node).Focusable))
                    return false;
                DependencyObject parent = node is Visual || node is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(node) : null;
                var content = node as ContentElement;
                if (parent == null && content != null)
                    parent = ContentOperations.GetParent(content) ?? (content is FrameworkContentElement ? ((FrameworkContentElement)content).Parent : null);
                node = parent ?? LogicalTreeHelper.GetParent(node);
            }
            return false;
        }

        public static Style BottomCategoryButtonStyle()
        {
            Style style = new Style(typeof(Button), ButtonStyle());
            style.Setters.Add(new Setter(Control.TemplateProperty, ButtonTemplate(true)));
            return style;
        }

        private static ControlTemplate mainFooterButtonTemplate, mainFooterStretchButtonTemplate;
        private static Style mainFooterPlateStyle, mainFooterTextHalo, mainFooterIconHalo;

        internal static void ApplyMainFooterReadability(FrameworkElement footerRow, bool subduedBackdrop)
        {
            Type text = typeof(TextBlock), icon = typeof(System.Windows.Shapes.Path);
            ResourceDictionary local = footerRow.Resources;
            if (!subduedBackdrop)
            {
                if (local.Contains(text)) local.Remove(text);
                if (local.Contains(icon)) local.Remove(icon);
                return;
            }
            if (mainFooterTextHalo == null)
            {
                // A small zero-offset halo follows only ink, not any surface or popup.
                var halo = new System.Windows.Media.Effects.DropShadowEffect
                { Color = Colors.Black, BlurRadius = 2.5, ShadowDepth = 0, Opacity = 1 };
                halo.Freeze();
                mainFooterTextHalo = new Style(text);
                mainFooterTextHalo.Setters.Add(new Setter(UIElement.EffectProperty, halo));
                mainFooterIconHalo = new Style(icon);
                mainFooterIconHalo.Setters.Add(new Setter(UIElement.EffectProperty, halo));
            }
            if (!local.Contains(text)) local.Add(text, mainFooterTextHalo);
            if (!local.Contains(icon)) local.Add(icon, mainFooterIconHalo);
        }

        internal static void ApplyMainFooterButton(Button button, bool stretchContent = false)
        {
            if (stretchContent)
            {
                if (mainFooterStretchButtonTemplate == null) mainFooterStretchButtonTemplate = ButtonTemplate(true, 6, true);
                button.Template = mainFooterStretchButtonTemplate;
            }
            else
            {
                if (mainFooterButtonTemplate == null) mainFooterButtonTemplate = ButtonTemplate(false, 6, true);
                button.Template = mainFooterButtonTemplate;
            }
            button.Background = Brushes.Transparent;
            button.BorderThickness = new Thickness(0);
        }

        internal static void ApplyMainFooterPlate(Border plate)
        {
            if (mainFooterPlateStyle == null)
            {
                Style style = new Style(typeof(Border));
                style.Setters.Add(new Setter(Border.BackgroundProperty, Brushes.Transparent));
                Trigger hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                hover.Setters.Add(new Setter(Border.BackgroundProperty, HoverLayer));
                style.Triggers.Add(hover);
                mainFooterPlateStyle = style;
            }
            plate.ClearValue(Border.BackgroundProperty);
            plate.BorderThickness = new Thickness(0);
            plate.Style = mainFooterPlateStyle;
        }

        public static FrameworkElement TileModeGlyph(string mode)
        {
            string outline = mode == "compact"
                ? "M 5,5 H 13 V 13 H 5 Z M 8,8 H 10 V 10 H 8 Z"
                : mode == "normal"
                ? "M 2,2 H 16 V 16 H 2 Z M 6,6 H 12 V 12 H 6 Z"
                : "M 1,1 H 17 V 17 H 1 Z M 5,4 H 13 V 10 H 5 Z M 5,13 H 13";
            return new System.Windows.Shapes.Path
            {
                Width = 17, Height = 17, Data = Geometry.Parse(outline), Stroke = Secondary,
                StrokeThickness = 1.2, StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Focusable = false, IsHitTestVisible = false
            };
        }

        // Vector icons keep the overflow menu readable without icon fonts or external assets.
        public static FrameworkElement MenuGlyph(string kind)
        {
            if (kind != "bell" && kind != "bell-off" && LucideIcons.Contains(kind)) return LucideIcons.MenuPath(kind, 17, Secondary);
            string geometry = kind == "search" ?
                "M 12,7.5 A 4.5,4.5 0 1 1 3,7.5 A 4.5,4.5 0 1 1 12,7.5 M 11,11 L 16,16" :
                kind == "close" ? "M 4,4 L 14,14 M 14,4 L 4,14" :
                kind == "bell-off" ?
                "M 9,2 C 6,2 5,4 5,7 L 5,11 L 3,13 L 15,13 L 13,11 L 13,7 C 13,4 12,2 9,2 Z M 7,15 L 11,15 M 2,2 L 16,16" :
                kind == "bell" ?
                "M 9,2 C 6,2 5,4 5,7 L 5,11 L 3,13 L 15,13 L 13,11 L 13,7 C 13,4 12,2 9,2 Z M 7,15 L 11,15" :
                kind == "workout" ?
                "M 1,7 L 1,11 M 4,4 L 4,14 M 4,9 L 14,9 M 14,4 L 14,14 M 17,7 L 17,11" :
                kind == "folder" ?
                "M 2,5 L 7,5 L 9,7 L 17,7 L 17,16 L 2,16 Z M 12,10 L 12,14 M 10,12 L 14,12" :
                kind == "sliders" ?
                "M 3,4 L 15,4 M 3,9 L 15,9 M 3,14 L 15,14 M 7,2 L 7,6 M 12,7 L 12,11 M 6,12 L 6,16" :
                kind == "tools" ?
                "M 2,16 L 12,6 M 10,3 L 15,8 M 12,2 L 16,6 M 3,12 L 7,16" :
                kind == "puzzle" ?
                "M 2,5 L 6,5 C 5,3 6,1 8,1 C 10,1 11,3 10,5 L 15,5 L 15,9 C 17,8 18,9 18,11 C 18,13 17,14 15,13 L 15,17 L 10,17 C 11,15 10,13 8,13 C 6,13 5,15 6,17 L 2,17 Z" :
                kind == "updates" ?
                "M 15,6 A 7,7 0 0 0 3,6 M 15,2 L 15,6 L 11,6 M 3,12 A 7,7 0 0 0 15,12 M 3,16 L 3,12 L 7,12" :
                kind == "settings" ?
                "M 9,2 L 11,4 L 14,4 L 14,7 L 16,9 L 14,11 L 14,14 L 11,14 L 9,16 L 7,14 L 4,14 L 4,11 L 2,9 L 4,7 L 4,4 L 7,4 Z M 12,9 A 3,3 0 1 1 6,9 A 3,3 0 1 1 12,9" :
                "M 9,2 A 7,7 0 1 1 9,16 A 7,7 0 1 1 9,2 M 9,8 L 9,13 M 9,5 L 9,6";
            return new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(geometry), Width = 17, Height = 17,
                Stretch = Stretch.Uniform, Stroke = Secondary, StrokeThickness = 1.55,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
        }

        public static FrameworkElement BottomCategoryIcon(string category)
        {
            // Vector geometry avoids missing glyphs on older Windows font versions.
            string geometry = category == "network"
                ? "M 9,6 L 9,10 M 3,12 L 3,10 L 15,10 L 15,12 M 7,1 L 11,1 L 11,5 L 7,5 Z M 1,13 L 5,13 L 5,17 L 1,17 Z M 13,13 L 17,13 L 17,17 L 13,17 Z"
                : category == "weather"
                ? "M 13,9 A 4,4 0 1 1 5,9 A 4,4 0 1 1 13,9 M 9,0 L 9,3 M 9,15 L 9,18 M 0,9 L 3,9 M 15,9 L 18,9 M 2.5,2.5 L 4.5,4.5 M 13.5,13.5 L 15.5,15.5 M 2.5,15.5 L 4.5,13.5 M 13.5,4.5 L 15.5,2.5"
                : "M 17,9 A 8,8 0 1 1 1,9 A 8,8 0 1 1 17,9 M 9,4 L 9,9 L 13,9";
            return new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(geometry), Width = 18, Height = 18,
                Stretch = Stretch.Uniform, StrokeThickness = 1.3,
                Stroke = category == "network" ? Green : Accent,
                HorizontalAlignment = HorizontalAlignment.Center
            };
        }

        private static ControlTemplate TextBoxTemplate()
        {
            ControlTemplate template = new ControlTemplate(typeof(TextBox));
            FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
            border.Name = "InputChrome";
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            border.SetBinding(Border.BorderThicknessProperty,
                new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
            border.SetBinding(Border.BackgroundProperty,
                new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderBrushProperty,
                new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
            FrameworkElementFactory host = new FrameworkElementFactory(typeof(ScrollViewer));
            host.Name = "PART_ContentHost";
            // TextBoxView already applies TextBox.Padding. A second margin clips the glyphs.
            host.SetBinding(Control.VerticalContentAlignmentProperty,
                new Binding("VerticalContentAlignment") { RelativeSource = RelativeSource.TemplatedParent });
            border.AppendChild(host);
            template.VisualTree = border;
            Trigger focused = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
            focused.Setters.Add(new Setter(Border.BorderBrushProperty, Accent, "InputChrome"));
            template.Triggers.Add(focused);
            return template;
        }

        private static Style TextBoxStyle()
        {
            Style style = new Style(typeof(TextBox));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Surface));
            style.Setters.Add(new Setter(Control.ForegroundProperty, Foreground));
            style.Setters.Add(new Setter(Control.BorderBrushProperty, BorderColor));
            style.Setters.Add(new Setter(TextBoxBase.CaretBrushProperty, Accent));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 7, 10, 7)));
            style.Setters.Add(new Setter(Control.FontSizeProperty, 12.5));
            style.Setters.Add(new Setter(Control.TemplateProperty, TextBoxTemplate()));
            return style;
        }

        private static Style CheckBoxStyle(bool readableDisabled = false)
        {
            Brush surface = Surface, border = BorderColor, foreground = Foreground, secondary = Secondary;
            Brush accent = Accent, hover = HoverLayer, pressed = PressedLayer;
            ControlTemplate template = new ControlTemplate(typeof(CheckBox));
            FrameworkElementFactory line = new FrameworkElementFactory(typeof(StackPanel));
            line.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            line.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            FrameworkElementFactory frame = new FrameworkElementFactory(typeof(Border));
            frame.Name = "CheckFrame";
            frame.SetValue(FrameworkElement.WidthProperty, 18.0);
            frame.SetValue(FrameworkElement.HeightProperty, 18.0);
            frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            frame.SetValue(Border.BackgroundProperty, surface);
            frame.SetValue(Border.BorderBrushProperty, border);
            frame.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            FrameworkElementFactory layers = new FrameworkElementFactory(typeof(Grid));
            FrameworkElementFactory state = new FrameworkElementFactory(typeof(Border));
            state.Name = "CheckState";
            state.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            state.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            state.SetValue(UIElement.IsHitTestVisibleProperty, false);
            layers.AppendChild(state);
            FrameworkElementFactory tick = new FrameworkElementFactory(typeof(TextBlock));
            tick.Name = "CheckTick";
            tick.SetValue(TextBlock.TextProperty, "✓");
            tick.SetValue(TextBlock.FontSizeProperty, 13.0);
            tick.SetValue(TextBlock.FontWeightProperty, FontWeights.Bold);
            tick.SetValue(TextBlock.ForegroundProperty, accent);
            tick.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
            tick.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            tick.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            tick.SetValue(FrameworkElement.VisibilityProperty, Visibility.Collapsed);
            layers.AppendChild(tick);
            frame.AppendChild(layers);
            line.AppendChild(frame);
            FrameworkElementFactory label = new FrameworkElementFactory(typeof(ContentPresenter));
            label.SetValue(FrameworkElement.MarginProperty, new Thickness(9, 0, 0, 0));
            label.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            label.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
            label.SetBinding(ContentPresenter.ContentProperty,
                new Binding("Content") { RelativeSource = RelativeSource.TemplatedParent });
            line.AppendChild(label);
            template.VisualTree = line;
            Trigger checkedTrigger = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
            checkedTrigger.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "CheckTick"));
            checkedTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, accent, "CheckFrame"));
            template.Triggers.Add(checkedTrigger);
            MultiTrigger hoverTrigger = new MultiTrigger();
            hoverTrigger.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
            hoverTrigger.Conditions.Add(new Condition(UIElement.IsEnabledProperty, true));
            hoverTrigger.Conditions.Add(new Condition(ToggleButton.IsCheckedProperty, false));
            hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, hover, "CheckState"));
            template.Triggers.Add(hoverTrigger);
            MultiTrigger pressedTrigger = new MultiTrigger();
            pressedTrigger.Conditions.Add(new Condition(ButtonBase.IsPressedProperty, true));
            pressedTrigger.Conditions.Add(new Condition(UIElement.IsEnabledProperty, true));
            pressedTrigger.Conditions.Add(new Condition(ToggleButton.IsCheckedProperty, false));
            pressedTrigger.Setters.Add(new Setter(Border.BackgroundProperty, pressed, "CheckState"));
            template.Triggers.Add(pressedTrigger);
            Trigger disabledTrigger = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabledTrigger.Setters.Add(readableDisabled
                ? new Setter(Control.ForegroundProperty, secondary)
                : new Setter(UIElement.OpacityProperty, 0.5));
            template.Triggers.Add(disabledTrigger);
            Style style = new Style(typeof(CheckBox));
            style.Setters.Add(new Setter(Control.ForegroundProperty, foreground));
            style.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
            style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
            style.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
            style.Setters.Add(new Setter(Control.FocusVisualStyleProperty, FocusVisualStyleFor(accent, 5, foreground)));
            style.Setters.Add(new Setter(ToolTipService.ShowsToolTipOnKeyboardFocusProperty, true));
            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            return style;
        }

        // These resources are opt-in: do not replace controls in other windows.
        // Dedicated slider used only by the appearance settings. The colored part of
        // the native WPF Track reflects the value; keyboard/mouse/drag work normally.
        public static void StyleGroupOpacitySlider(Slider slider)
        {
            ResourceDictionary resources = (ResourceDictionary)XamlReader.Parse(@"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
 xmlns:p='clr-namespace:System.Windows.Controls.Primitives;assembly=PresentationFramework'>
 <Style x:Key='OpacitySlider' TargetType='Slider'>
  <Setter Property='Focusable' Value='True'/>
  <Setter Property='Template'><Setter.Value>
   <ControlTemplate TargetType='Slider'>
    <Grid Height='22' Background='Transparent'>
     <p:Track x:Name='PART_Track' IsDirectionReversed='False'
       VerticalAlignment='Center' Height='22'
       Minimum='{TemplateBinding Minimum}' Maximum='{TemplateBinding Maximum}'
       Value='{TemplateBinding Value}'>
      <p:Track.DecreaseRepeatButton>
       <RepeatButton Command='Slider.DecreaseLarge' Focusable='False'>
        <RepeatButton.Template><ControlTemplate TargetType='RepeatButton'>
         <Border Background='#67B8FF' Height='4' CornerRadius='2' VerticalAlignment='Center'/>
        </ControlTemplate></RepeatButton.Template>
       </RepeatButton>
      </p:Track.DecreaseRepeatButton>
      <p:Track.Thumb>
       <Thumb Width='16' Height='16'>
        <Thumb.Template><ControlTemplate TargetType='Thumb'>
         <Ellipse x:Name='Dot' Fill='#FAFCFF' Stroke='#6BB7FF' StrokeThickness='2'/>
         <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'>
           <Setter TargetName='Dot' Property='Stroke' Value='#B5D9FF'/>
          </Trigger>
          <Trigger Property='IsDragging' Value='True'>
           <Setter TargetName='Dot' Property='Fill' Value='#D8EBFF'/>
          </Trigger>
         </ControlTemplate.Triggers>
        </ControlTemplate></Thumb.Template>
       </Thumb>
      </p:Track.Thumb>
      <p:Track.IncreaseRepeatButton>
       <RepeatButton Command='Slider.IncreaseLarge' Focusable='False'>
        <RepeatButton.Template><ControlTemplate TargetType='RepeatButton'>
         <Border Background='#34465F' Height='4' CornerRadius='2' VerticalAlignment='Center'/>
        </ControlTemplate></RepeatButton.Template>
       </RepeatButton>
      </p:Track.IncreaseRepeatButton>
     </p:Track>
    </Grid>
    <ControlTemplate.Triggers>
     <Trigger Property='IsEnabled' Value='False'>
      <Setter Property='Opacity' Value='0.5'/>
     </Trigger>
    </ControlTemplate.Triggers>
   </ControlTemplate>
  </Setter.Value></Setter>
 </Style>
</ResourceDictionary>");
            Style sliderStyle = (Style)resources["OpacitySlider"];
            sliderStyle.Setters.Add(new Setter(Control.FocusVisualStyleProperty,
                FocusVisualStyleFor(Brush("#6BB7FF"), 6, Brush("#B5D9FF"))));
            slider.Style = sliderStyle;
        }

        public static void StyleSettingsScroll(ScrollViewer viewer)
        {
            viewer.Resources.MergedDictionaries.Add(SettingsScrollResources());
        }

        public static void StyleDiagnosticReportScroll(TextBox report)
        {
            // The diagnostic report needs both vertical and horizontal scrolling.
            report.Resources.MergedDictionaries.Add(SettingsScrollResources());
            // The native ScrollViewer uses this system brush for the two-bar corner.
            report.Resources[SystemColors.ControlBrushKey] = Brush("#151D2C");
        }

        private static ResourceDictionary SettingsScrollResources()
        {
            // Scoped to settings/menu resources. Built-in ScrollViewer keeps wheel, keys,
            // touchpad gestures and keyboard focus handling.
            ResourceDictionary resources = (ResourceDictionary)XamlReader.Parse(@"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
 xmlns:sys='clr-namespace:System;assembly=mscorlib'
 xmlns:p='clr-namespace:System.Windows.Controls.Primitives;assembly=PresentationFramework'>
 <!-- The system ScrollViewer template sets its own dynamic Width on the bar. -->
 <sys:Double x:Key='{x:Static SystemParameters.VerticalScrollBarWidthKey}'>12</sys:Double>
 <sys:Double x:Key='{x:Static SystemParameters.HorizontalScrollBarHeightKey}'>12</sys:Double>
 <Style TargetType='ScrollBar'>
  <Setter Property='Width' Value='12'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>
   <Border Background='#151D2C' CornerRadius='6'>
    <p:Track x:Name='PART_Track' IsDirectionReversed='True'
      Minimum='{TemplateBinding Minimum}' Maximum='{TemplateBinding Maximum}'
      Value='{TemplateBinding Value}' ViewportSize='{TemplateBinding ViewportSize}'>
     <p:Track.DecreaseRepeatButton>
      <RepeatButton Command='ScrollBar.PageUpCommand' Focusable='False' Opacity='0'/>
     </p:Track.DecreaseRepeatButton>
     <p:Track.Thumb><Thumb>
      <Thumb.Template><ControlTemplate TargetType='Thumb'>
       <Border x:Name='Grip' Background='#607590' CornerRadius='5' Margin='2,2'/>
       <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'>
         <Setter TargetName='Grip' Property='Background' Value='#88B8FF'/>
        </Trigger>
        <Trigger Property='IsDragging' Value='True'>
         <Setter TargetName='Grip' Property='Background' Value='#B7D3FF'/>
        </Trigger>
       </ControlTemplate.Triggers>
      </ControlTemplate></Thumb.Template>
     </Thumb></p:Track.Thumb>
     <p:Track.IncreaseRepeatButton>
      <RepeatButton Command='ScrollBar.PageDownCommand' Focusable='False' Opacity='0'/>
     </p:Track.IncreaseRepeatButton>
    </p:Track>
   </Border>
  </ControlTemplate></Setter.Value></Setter>
  <Style.Triggers>
   <Trigger Property='Orientation' Value='Horizontal'>
    <Setter Property='Width' Value='Auto'/>
    <Setter Property='Height' Value='12'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>
     <Border Background='#151D2C' CornerRadius='6'>
      <p:Track x:Name='PART_Track' Orientation='Horizontal'
       Minimum='{TemplateBinding Minimum}' Maximum='{TemplateBinding Maximum}'
       Value='{TemplateBinding Value}' ViewportSize='{TemplateBinding ViewportSize}'>
       <p:Track.DecreaseRepeatButton>
        <RepeatButton Command='ScrollBar.PageLeftCommand' Focusable='False' Opacity='0'/>
       </p:Track.DecreaseRepeatButton>
       <p:Track.Thumb><Thumb>
        <Thumb.Template><ControlTemplate TargetType='Thumb'>
         <Border x:Name='Grip' Background='#607590' CornerRadius='5' Margin='2,2'/>
         <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'>
           <Setter TargetName='Grip' Property='Background' Value='#88B8FF'/>
          </Trigger>
          <Trigger Property='IsDragging' Value='True'>
           <Setter TargetName='Grip' Property='Background' Value='#B7D3FF'/>
          </Trigger>
         </ControlTemplate.Triggers>
        </ControlTemplate></Thumb.Template>
       </Thumb></p:Track.Thumb>
       <p:Track.IncreaseRepeatButton>
        <RepeatButton Command='ScrollBar.PageRightCommand' Focusable='False' Opacity='0'/>
       </p:Track.IncreaseRepeatButton>
      </p:Track>
     </Border>
    </ControlTemplate></Setter.Value></Setter>
   </Trigger>
  </Style.Triggers>
 </Style>
</ResourceDictionary>");
            return resources;
        }

        private static ResourceDictionary SelectionResources()
        {
            ResourceDictionary resources = (ResourceDictionary)XamlReader.Parse(@"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
 xmlns:p='clr-namespace:System.Windows.Controls.Primitives;assembly=PresentationFramework'>
 <Style TargetType='ComboBoxItem'>
  <Setter Property='Foreground' Value='#F4F7FD'/><Setter Property='Background' Value='#192334'/>
  <Setter Property='Padding' Value='10,7'/><Setter Property='VerticalContentAlignment' Value='Center'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBoxItem'>
   <Border x:Name='Chrome' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'>
    <ContentPresenter VerticalAlignment='Center'/>
   </Border><ControlTemplate.Triggers>
    <Trigger Property='IsSelected' Value='True'><Setter TargetName='Chrome' Property='Background' Value='#30415C'/></Trigger>
    <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='Chrome' Property='Background' Value='#30415C'/></Trigger>
    <Trigger Property='IsEnabled' Value='False'><Setter TargetName='Chrome' Property='Opacity' Value='0.55'/></Trigger>
   </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType='ComboBox'>
  <Setter Property='Foreground' Value='#F4F7FD'/><Setter Property='BorderBrush' Value='#34445B'/><Setter Property='VerticalContentAlignment' Value='Center'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBox'>
   <Grid>
    <ToggleButton Focusable='False' IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>
     <ToggleButton.Template><ControlTemplate TargetType='ToggleButton'>
      <Border x:Name='Chrome' Background='#192334' BorderBrush='{Binding BorderBrush, RelativeSource={RelativeSource AncestorType=ComboBox}}' BorderThickness='1' CornerRadius='8'>
       <TextBlock Text='&#x25BE;' Foreground='#AABAD0' HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,10,0'/>
      </Border><ControlTemplate.Triggers>
       <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Chrome' Property='BorderBrush' Value='#88B8FF'/></Trigger>
      </ControlTemplate.Triggers>
     </ControlTemplate></ToggleButton.Template>
    </ToggleButton>
    <ContentPresenter Content='{TemplateBinding SelectionBoxItem}' ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'
     Margin='10,4,30,4' VerticalAlignment='Center' IsHitTestVisible='False'/>
    <Popup x:Name='PART_Popup' IsOpen='{TemplateBinding IsDropDownOpen}' Placement='Bottom' AllowsTransparency='True' Focusable='False'>
     <Border Background='#192334' BorderBrush='#34445B' BorderThickness='1' CornerRadius='6'
      MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}'>
      <ScrollViewer MaxHeight='{TemplateBinding MaxDropDownHeight}' CanContentScroll='True'
       HorizontalScrollBarVisibility='Disabled' VerticalScrollBarVisibility='Auto'><ItemsPresenter/></ScrollViewer>
     </Border>
    </Popup>
   </Grid><ControlTemplate.Triggers>
    <Trigger Property='IsKeyboardFocusWithin' Value='True'><Setter Property='BorderBrush' Value='#88B8FF'/></Trigger>
    <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.55'/></Trigger>
   </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType='ListBoxItem'>
  <Setter Property='Foreground' Value='#F4F7FD'/><Setter Property='Background' Value='#192334'/>
  <Setter Property='Padding' Value='7,4'/><Setter Property='HorizontalContentAlignment' Value='Stretch'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'>
   <Border x:Name='Chrome' Background='{TemplateBinding Background}' BorderBrush='Transparent' BorderThickness='1' CornerRadius='4' Padding='{TemplateBinding Padding}'>
    <ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center'/>
   </Border><ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Chrome' Property='Background' Value='#222E43'/></Trigger>
    <Trigger Property='IsSelected' Value='True'><Setter TargetName='Chrome' Property='Background' Value='#30415C'/></Trigger>
    <Trigger Property='IsKeyboardFocusWithin' Value='True'><Setter TargetName='Chrome' Property='BorderBrush' Value='#88B8FF'/></Trigger>
    <Trigger Property='IsEnabled' Value='False'><Setter Property='Foreground' Value='#AABAD0'/></Trigger>
   </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType='ListBox'>
  <Setter Property='Background' Value='#192334'/><Setter Property='Foreground' Value='#F4F7FD'/>
  <Setter Property='BorderBrush' Value='#34445B'/><Setter Property='BorderThickness' Value='1'/>
  <Setter Property='ScrollViewer.HorizontalScrollBarVisibility' Value='Disabled'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBox'>
   <Border x:Name='ListChrome' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='6' Padding='3'>
    <ScrollViewer Focusable='False' CanContentScroll='True' HorizontalScrollBarVisibility='Disabled' VerticalScrollBarVisibility='Auto'><ItemsPresenter/></ScrollViewer>
   </Border>
   <ControlTemplate.Triggers>
    <Trigger Property='IsKeyboardFocusWithin' Value='True'><Setter TargetName='ListChrome' Property='BorderBrush' Value='#88B8FF'/></Trigger>
    <Trigger Property='IsEnabled' Value='False'><Setter TargetName='ListChrome' Property='Opacity' Value='0.55'/></Trigger>
   </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
</ResourceDictionary>");
            return resources;
        }

        public static void StyleComboBox(ComboBox field)
        {
            ResourceDictionary resources = SelectionResources();
            field.Resources.MergedDictionaries.Add(resources);
            field.Style = (Style)resources[typeof(ComboBox)];
        }

        public static void StyleBottomPanelInputs(ComboBox mode, ListBox favorites)
        {
            ResourceDictionary resources = SelectionResources();
            mode.Resources.MergedDictionaries.Add(resources);
            mode.Style = (Style)resources[typeof(ComboBox)];
            favorites.Resources.MergedDictionaries.Add(resources);
            favorites.Style = (Style)resources[typeof(ListBox)];
            // Keep the existing check mark, but replace its opacity-based disabled state.
            favorites.Resources[typeof(CheckBox)] = CheckBoxStyle(true);
        }

        private static ResourceDictionary _reminderInputs;
        private static string _reminderInputsLocale;
        private static bool _reminderInputsDark;

        public static void StyleReminderInputs(Window window, bool dark = true)
        {
            if (_reminderInputs == null || _reminderInputsLocale != UiLanguage.Current || _reminderInputsDark != dark)
            {
                _reminderInputsLocale = UiLanguage.Current;
                _reminderInputsDark = dark;
                // Scoped to reminder windows: keep the standard controls and their PART contracts.
                string markup = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
 xmlns:p='clr-namespace:System.Windows.Controls.Primitives;assembly=PresentationFramework'>
 <Style x:Key='CalendarHeader' TargetType='Button'>
  <Setter Property='Background' Value='#192334'/><Setter Property='Foreground' Value='#F4F7FD'/>
  <Setter Property='BorderBrush' Value='#34445B'/><Setter Property='Padding' Value='5,3'/>
  <Setter Property='MinHeight' Value='28'/><Setter Property='VerticalContentAlignment' Value='Center'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>
   <Border x:Name='Chrome' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='4' Padding='{TemplateBinding Padding}'>
    <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
   </Border><ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Chrome' Property='Background' Value='#30415C'/></Trigger>
    <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Chrome' Property='BorderBrush' Value='#88B8FF'/></Trigger>
    <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.4'/></Trigger>
   </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style x:Key='CalendarDay' TargetType='p:CalendarDayButton'>
  <Setter Property='Background' Value='#192334'/><Setter Property='Foreground' Value='#F4F7FD'/>
  <Setter Property='MinWidth' Value='32'/><Setter Property='MinHeight' Value='28'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='p:CalendarDayButton'>
   <Border x:Name='Chrome' Background='{TemplateBinding Background}' BorderBrush='Transparent' BorderThickness='1' CornerRadius='4'>
    <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
   </Border><ControlTemplate.Triggers>
    <Trigger Property='IsInactive' Value='True'><Setter Property='Foreground' Value='#AABAD0'/></Trigger>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Chrome' Property='Background' Value='#30415C'/></Trigger>
    <Trigger Property='IsToday' Value='True'><Setter TargetName='Chrome' Property='BorderBrush' Value='#88B8FF'/></Trigger>
    <Trigger Property='IsSelected' Value='True'><Setter TargetName='Chrome' Property='Background' Value='#88B8FF'/><Setter Property='Foreground' Value='#0E1420'/></Trigger>
    <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Chrome' Property='BorderBrush' Value='#F4F7FD'/></Trigger>
    <Trigger Property='IsBlackedOut' Value='True'><Setter Property='Opacity' Value='0.3'/></Trigger>
    <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.3'/></Trigger>
   </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style x:Key='CalendarMonth' TargetType='p:CalendarButton'>
  <Setter Property='Background' Value='#192334'/><Setter Property='Foreground' Value='#F4F7FD'/>
  <Setter Property='MinWidth' Value='56'/><Setter Property='MinHeight' Value='38'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='p:CalendarButton'>
   <Border x:Name='Chrome' Background='{TemplateBinding Background}' BorderBrush='Transparent' BorderThickness='1' CornerRadius='4'>
    <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
   </Border><ControlTemplate.Triggers>
    <Trigger Property='IsInactive' Value='True'><Setter Property='Foreground' Value='#AABAD0'/></Trigger>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Chrome' Property='Background' Value='#30415C'/></Trigger>
    <Trigger Property='HasSelectedDays' Value='True'><Setter TargetName='Chrome' Property='BorderBrush' Value='#88B8FF'/></Trigger>
    <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Chrome' Property='BorderBrush' Value='#F4F7FD'/></Trigger>
   </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style x:Key='CalendarItem' TargetType='p:CalendarItem'>
  <Setter Property='Foreground' Value='#F4F7FD'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='p:CalendarItem'>
   <ControlTemplate.Resources>
    <DataTemplate x:Key='{x:Static p:CalendarItem.DayTitleTemplateResourceKey}'><TextBlock Text='{Binding}' Foreground='#AABAD0' HorizontalAlignment='Center' VerticalAlignment='Center'/></DataTemplate>
   </ControlTemplate.Resources>
   <Grid x:Name='PART_Root'>
    <Grid.RowDefinitions><RowDefinition Height='Auto'/><RowDefinition Height='*'/></Grid.RowDefinitions>
    <DockPanel Margin='0,0,0,5'>
     <Button x:Name='PART_PreviousButton' DockPanel.Dock='Left' Content='&#x2039;' Width='32' Style='{StaticResource CalendarHeader}'/>
     <Button x:Name='PART_NextButton' DockPanel.Dock='Right' Content='&#x203A;' Width='32' Style='{StaticResource CalendarHeader}'/>
     <Button x:Name='PART_HeaderButton' Style='{StaticResource CalendarHeader}'/>
    </DockPanel>
    <Grid x:Name='PART_MonthView' Grid.Row='1'>
     <Grid.ColumnDefinitions><ColumnDefinition/><ColumnDefinition/><ColumnDefinition/><ColumnDefinition/><ColumnDefinition/><ColumnDefinition/><ColumnDefinition/></Grid.ColumnDefinitions>
     <Grid.RowDefinitions><RowDefinition/><RowDefinition/><RowDefinition/><RowDefinition/><RowDefinition/><RowDefinition/><RowDefinition/></Grid.RowDefinitions>
    </Grid>
    <Grid x:Name='PART_YearView' Grid.Row='1' Visibility='Collapsed'>
     <Grid.ColumnDefinitions><ColumnDefinition/><ColumnDefinition/><ColumnDefinition/><ColumnDefinition/></Grid.ColumnDefinitions>
     <Grid.RowDefinitions><RowDefinition/><RowDefinition/><RowDefinition/></Grid.RowDefinitions>
    </Grid>
   </Grid><ControlTemplate.Triggers>
    <DataTrigger Binding='{Binding DisplayMode, RelativeSource={RelativeSource AncestorType={x:Type Calendar}}}' Value='Year'><Setter TargetName='PART_MonthView' Property='Visibility' Value='Collapsed'/><Setter TargetName='PART_YearView' Property='Visibility' Value='Visible'/></DataTrigger>
    <DataTrigger Binding='{Binding DisplayMode, RelativeSource={RelativeSource AncestorType={x:Type Calendar}}}' Value='Decade'><Setter TargetName='PART_MonthView' Property='Visibility' Value='Collapsed'/><Setter TargetName='PART_YearView' Property='Visibility' Value='Visible'/></DataTrigger>
   </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style x:Key='ReminderCalendar' TargetType='Calendar'>
  <Setter Property='Background' Value='#192334'/><Setter Property='Foreground' Value='#F4F7FD'/>
  <Setter Property='BorderBrush' Value='#34445B'/><Setter Property='CalendarDayButtonStyle' Value='{StaticResource CalendarDay}'/>
  <Setter Property='CalendarButtonStyle' Value='{StaticResource CalendarMonth}'/><Setter Property='CalendarItemStyle' Value='{StaticResource CalendarItem}'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Calendar'>
   <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='8' Padding='8'>
    <p:CalendarItem x:Name='PART_CalendarItem' Style='{TemplateBinding CalendarItemStyle}' Width='258' Height='230'/>
   </Border></ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType='DatePicker'>
  <Setter Property='Background' Value='#192334'/><Setter Property='Foreground' Value='#F4F7FD'/><Setter Property='BorderBrush' Value='#34445B'/>
  <Setter Property='VerticalContentAlignment' Value='Center'/><Setter Property='CalendarStyle' Value='{StaticResource ReminderCalendar}'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='DatePicker'>
   <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='8'>
    <DockPanel>
     <Button x:Name='PART_Button' Content='&#x25A6;' Background='Transparent' BorderBrush='Transparent' Foreground='{TemplateBinding Foreground}' AutomationProperties.Name='__APPSHELF_OPEN_CALENDAR__' ToolTip='__APPSHELF_OPEN_CALENDAR__ (Alt+↓)' DockPanel.Dock='Right' Width='30' Margin='0,2,2,2' MinHeight='0' Padding='0' Focusable='False'/>
     <Popup x:Name='PART_Popup' Placement='Bottom' PlacementTarget='{Binding RelativeSource={RelativeSource TemplatedParent}}' StaysOpen='False' AllowsTransparency='True'/>
     <TextBlock Name='Weekday' Text='{Binding Tag,RelativeSource={RelativeSource TemplatedParent}}'
                Margin='9,0,0,0' VerticalAlignment='Center' Foreground='{TemplateBinding Foreground}'/>
     <p:DatePickerTextBox x:Name='PART_TextBox' Background='Transparent' Foreground='{TemplateBinding Foreground}' BorderThickness='0' Padding='8,4' VerticalContentAlignment='Center'/>
    </DockPanel>
   </Border>
   <ControlTemplate.Triggers>
    <Trigger Property='Tag' Value='{x:Null}'><Setter TargetName='Weekday' Property='Visibility' Value='Collapsed'/></Trigger>
    <Trigger Property='IsKeyboardFocusWithin' Value='True'><Setter Property='BorderBrush' Value='#88B8FF'/></Trigger>
   </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType='ComboBoxItem'>
  <Setter Property='Foreground' Value='#F4F7FD'/><Setter Property='Background' Value='#192334'/><Setter Property='Padding' Value='10,6'/><Setter Property='MinHeight' Value='30'/>
  <Setter Property='VerticalContentAlignment' Value='Center'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBoxItem'>
   <Border x:Name='Chrome' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'><ContentPresenter VerticalAlignment='Center'/></Border>
   <ControlTemplate.Triggers>
    <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='Chrome' Property='Background' Value='#30415C'/></Trigger>
    <Trigger Property='IsSelected' Value='True'><Setter TargetName='Chrome' Property='Background' Value='#30415C'/></Trigger>
   </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType='ComboBox'>
  <Setter Property='Background' Value='#192334'/><Setter Property='Foreground' Value='#F4F7FD'/><Setter Property='BorderBrush' Value='#34445B'/>
  <Setter Property='VerticalContentAlignment' Value='Center'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBox'>
   <Grid>
    <ToggleButton Focusable='False' IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>
     <ToggleButton.Template><ControlTemplate TargetType='ToggleButton'>
      <Border x:Name='Chrome' Background='#192334' BorderBrush='#34445B' BorderThickness='1' CornerRadius='8'><TextBlock Text='&#x25BE;' Foreground='#AABAD0' HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,10,0'/></Border>
      <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Chrome' Property='BorderBrush' Value='#88B8FF'/></Trigger></ControlTemplate.Triggers>
     </ControlTemplate></ToggleButton.Template>
    </ToggleButton>
    <ContentPresenter Content='{TemplateBinding SelectionBoxItem}' ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}' Margin='10,4,30,4' VerticalAlignment='Center' IsHitTestVisible='False'/>
    <Popup x:Name='PART_Popup' IsOpen='{TemplateBinding IsDropDownOpen}' Placement='Bottom' AllowsTransparency='True' Focusable='False'>
     <Border Background='#192334' BorderBrush='#34445B' BorderThickness='1' CornerRadius='6' MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}'>
      <ScrollViewer MaxHeight='{TemplateBinding MaxDropDownHeight}' CanContentScroll='True' VerticalScrollBarVisibility='Auto'><ItemsPresenter/></ScrollViewer>
     </Border>
    </Popup>
   </Grid></ControlTemplate></Setter.Value></Setter>
 </Style>
</ResourceDictionary>".Replace("__APPSHELF_OPEN_CALENDAR__", UiLanguage.T("Открыть календарь", "Open calendar"));
                if (!dark)
                {
                    // The popup windows do not inherit the owner's colours.
                    var colors = new MainWindow.CloudPalette(false);
                    markup = markup.Replace("#192334", colors.Surface.ToString()).Replace("#34445B", colors.Line.ToString())
                        .Replace("#F4F7FD", colors.Text.ToString()).Replace("#AABAD0", colors.Secondary.ToString())
                        .Replace("#30415C", colors.Hover.ToString()).Replace("#88B8FF", colors.Accent.ToString())
                        .Replace("#0E1420", colors.AccentText.ToString());
                }
                _reminderInputs = (ResourceDictionary)XamlReader.Parse(markup);
            }
            window.Resources.MergedDictionaries.Add(_reminderInputs);
            Style dateText = new Style(typeof(DatePickerTextBox), TextBoxStyle());
            dateText.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
            window.Resources[typeof(DatePickerTextBox)] = dateText;
        }

        private static Style ExpanderStyle()
        {
            Style style = new Style(typeof(Expander));
            style.Setters.Add(new Setter(Control.ForegroundProperty, Foreground));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            return style;
        }

        public static Border Chip(TextBlock text, Brush dotColor, bool interactive)
        {
            StackPanel stack = new StackPanel { Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center };
            Border dot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3),
                Background = dotColor, Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(dot);
            text.Margin = new Thickness(0);
            text.FontSize = 11.5;
            stack.Children.Add(text);
            Border chip = new Border { Child = stack,
                Background = SurfaceRaised, BorderBrush = BorderColor,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9),
                Padding = new Thickness(11, 8, 11, 8), Margin = new Thickness(0, 0, 8, 8),
                Cursor = interactive ? Cursors.Hand : Cursors.Arrow };
            return chip;
        }
    }

    // Official Lucide vector geometry (lucide-static 1.93.0, commit 4efd7845f98665cbc764c055fa90f3ac526ffc90).
    // Monochrome stroke-only contours use the original 24x24 grid, stroke-width 2 and round caps/joins.
    // See docs/THIRD-PARTY-NOTICES.md for the Lucide ISC and derived Feather MIT notices.
    internal static class LucideIcons
    {
        internal const double GridSize = 24;
        internal const double StrokeWidth = 2;
        private static readonly Dictionary<string, Geometry> Shapes = CreateShapes();

        private static Dictionary<string, Geometry> CreateShapes()
        {
            var shapes = new Dictionary<string, Geometry>(StringComparer.Ordinal);
            Add(shapes, "bell",
                "M10.268 21a2 2 0 0 0 3.464 0 M3.262 15.326A1 1 0 0 0 4 17h16a1 1 0 0 0 .74-1.673C19.41 13.956 18 12.499 18 8A6 6 0 0 0 6 8c0 4.499-1.411 5.956-2.738 7.326");
            Add(shapes, "timer",
                "M10 2 H14 M12 14 L15 11 M4 14 A8 8 0 1 0 20 14 A8 8 0 1 0 4 14 Z");
            Add(shapes, "music",
                "M21 16V3a1 1 0 0 0-1.28-.96l-10 2.917a1 1 0 0 0-.72.96V19 M15 16 A3 3 0 1 0 21 16 A3 3 0 1 0 15 16 Z M3 19 A3 3 0 1 0 9 19 A3 3 0 1 0 3 19 Z");
            Add(shapes, "folder-plus",
                "M12 10v6 M9 13h6 M20 20a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-7.9a2 2 0 0 1-1.69-.9L9.6 3.9A2 2 0 0 0 7.93 3H4a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2Z");
            Add(shapes, "dumbbell",
                "M17.596 12.768a2 2 0 1 0 2.829-2.829l-1.768-1.767a2 2 0 0 0 2.828-2.829l-2.828-2.828a2 2 0 0 0-2.829 2.828l-1.767-1.768a2 2 0 1 0-2.829 2.829z " +
                "M2.5 21.5l1.4-1.4 M20.1 3.9l1.4-1.4 " +
                "M5.343 21.485a2 2 0 1 0 2.829-2.828l1.767 1.768a2 2 0 1 0 2.829-2.829l-6.364-6.364a2 2 0 1 0-2.829 2.829l1.768 1.767a2 2 0 0 0-2.828 2.829z M9.6 14.4l4.8-4.8");
            Add(shapes, "grip-vertical",
                "M8 12 A1 1 0 1 0 10 12 A1 1 0 1 0 8 12 Z M8 5 A1 1 0 1 0 10 5 A1 1 0 1 0 8 5 Z M8 19 A1 1 0 1 0 10 19 A1 1 0 1 0 8 19 Z " +
                "M14 12 A1 1 0 1 0 16 12 A1 1 0 1 0 14 12 Z M14 5 A1 1 0 1 0 16 5 A1 1 0 1 0 14 5 Z M14 19 A1 1 0 1 0 16 19 A1 1 0 1 0 14 19 Z");
            Add(shapes, "pin",
                "M12 17v5 M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H8a2 2 0 0 0 0 4 1 1 0 0 1 1 1z");
            Add(shapes, "pin-off",
                "M12 17v5 M15 9.34V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H7.89 M2 2L22 22 M9 9v1.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h11");
            Add(shapes, "ellipsis",
                "M11 12 A1 1 0 1 0 13 12 A1 1 0 1 0 11 12 Z M18 12 A1 1 0 1 0 20 12 A1 1 0 1 0 18 12 Z M4 12 A1 1 0 1 0 6 12 A1 1 0 1 0 4 12 Z");
            Add(shapes, "maximize-2",
                "M15 3h6v6 M21 3l-7 7 M3 21l7-7 M9 21H3v-6");
            Add(shapes, "minus", "M5 12h14");
            Add(shapes, "skip-back",
                "M17.971 4.285A2 2 0 0 1 21 6v12a2 2 0 0 1-3.029 1.715l-9.997-5.998a2 2 0 0 1-.003-3.432z M3 20V4");
            Add(shapes, "play",
                "M5 5a2 2 0 0 1 3.008-1.728l11.997 6.998a2 2 0 0 1 .003 3.458l-12 7A2 2 0 0 1 5 19z");
            Add(shapes, "pause",
                "M15 3h3a1 1 0 0 1 1 1v16a1 1 0 0 1-1 1h-3a1 1 0 0 1-1-1V4a1 1 0 0 1 1-1z M6 3h3a1 1 0 0 1 1 1v16a1 1 0 0 1-1 1H6a1 1 0 0 1-1-1V4a1 1 0 0 1 1-1z");
            Add(shapes, "skip-forward",
                "M21 4v16 M6.029 4.285A2 2 0 0 0 3 6v12a2 2 0 0 0 3.029 1.715l9.997-5.998a2 2 0 0 0 .003-3.432z");
            Add(shapes, "cloud",
                "M17.5 19H9a7 7 0 1 1 6.71-9h1.79a4.5 4.5 0 1 1 0 9");
            Add(shapes, "arrow-up-right", "M7 7h10v10 M7 17L17 7");
            Add(shapes, "align-left",
                "M 21 5 H 3" + " " +
                "M 15 12 H 3" + " " +
                "M 17 19 H 3");
            Add(shapes, "app-window",
                "M 4 4 H 20 A 2 2 0 0 1 22 6 V 18 A 2 2 0 0 1 20 20 H 4 A 2 2 0 0 1 2 18 V 6 A 2 2 0 0 1 4 4 Z" + " " +
                "M 14 4 v 4" + " " +
                "M 18 4 v 4" + " " +
                "M 2 8 h 20");
            Add(shapes, "archive",
                "M 3 3 H 21 A 1 1 0 0 1 22 4 V 7 A 1 1 0 0 1 21 8 H 3 A 1 1 0 0 1 2 7 V 4 A 1 1 0 0 1 3 3 Z" + " " +
                "M 4 8 v 11 a 2 2 0 0 0 2 2 h 12 a 2 2 0 0 0 2 -2 V 8" + " " +
                "M 10 12 h 4");
            Add(shapes, "arrow-down",
                "M 12 5 v 14" + " " +
                "m 19 12 -7 7 -7 -7");
            Add(shapes, "arrow-left",
                "m 12 19 -7 -7 7 -7" + " " +
                "M 19 12 H 5");
            Add(shapes, "arrow-right",
                "M 5 12 h 14" + " " +
                "m 12 5 7 7 -7 7");
            Add(shapes, "arrow-up",
                "m 5 12 7 -7 7 7" + " " +
                "M 12 19 V 5");
            Add(shapes, "bell-off",
                "M 10.268 21 a 2 2 0 0 0 3.464 0" + " " +
                "M 17 17 H 4 a 1 1 0 0 1 -.74 -1.673 C 4.59 13.956 6 12.499 6 8 a 6 6 0 0 1 .258 -1.742" + " " +
                "m 2 2 20 20" + " " +
                "M 8.668 3.01 A 6 6 0 0 1 18 8 c 0 2.687 .77 4.653 1.707 6.05");
            Add(shapes, "book-open",
                "M 12 5 v 16" + " " +
                "M 20.001 19 A 2 2 0 0 0 22 17 V 5 a 2 2 0 0 0 -1.999 -2 L 16 3.002 A 5 5 0 0 0 12 5 a 5 5 0 0 0 -4 -2 H 4 a 2 2 0 0 0 -2 2 v 12 a 2 2 0 0 0 1.999 2 H 8 a 5 5 0 0 1 4 2 5 5 0 0 1 4 -2 z");
            Add(shapes, "calendar-days",
                "M 8 2 v 3" + " " +
                "M 16 2 v 3" + " " +
                "M 5 3 H 19 A 2 2 0 0 1 21 5 V 19 A 2 2 0 0 1 19 21 H 5 A 2 2 0 0 1 3 19 V 5 A 2 2 0 0 1 5 3 Z" + " " +
                "M 3 9 h 18" + " " +
                "M 8 13 h .01" + " " +
                "M 12 13 h .01" + " " +
                "M 16 13 h .01" + " " +
                "M 8 17 h .01" + " " +
                "M 12 17 h .01" + " " +
                "M 16 17 h .01");
            Add(shapes, "check",
                "M 20 6 9 17 l -5 -5");
            Add(shapes, "circle-help",
                "M 2 12 A 10 10 0 1 0 22 12 A 10 10 0 1 0 2 12 Z" + " " +
                "M 9 9.5 a 3 2.5 0 0 1 6 0 c 0 2 -2 2 -3 3.5" + " " +
                "M 12 17 h .01");
            Add(shapes, "circle-question-mark",
                "M 2 12 A 10 10 0 1 0 22 12 A 10 10 0 1 0 2 12 Z" + " " +
                "M 9 9.5 a 3 2.5 0 0 1 6 0 c 0 2 -2 2 -3 3.5" + " " +
                "M 12 17 h .01");            Add(shapes, "clipboard-paste",
                "M 12 14 h 8" + " " +
                "M 16 4 h 2 a 2 2 0 0 1 2 2 v 2.37" + " " +
                "m 17 17 3 -3 -3 -3" + " " +
                "M 8 4 H 6 a 2 2 0 0 0 -2 2 v 14 a 2 2 0 0 0 2 2 h 12 a 2 2 0 0 0 2 -2 v -.37" + " " +
                "M 9 2 H 15 A 1 1 0 0 1 16 3 V 5 A 1 1 0 0 1 15 6 H 9 A 1 1 0 0 1 8 5 V 3 A 1 1 0 0 1 9 2 Z");
            Add(shapes, "clipboard",
                "M 9 2 H 15 A 1 1 0 0 1 16 3 V 5 A 1 1 0 0 1 15 6 H 9 A 1 1 0 0 1 8 5 V 3 A 1 1 0 0 1 9 2 Z" + " " +
                "M 16 4 h 2 a 2 2 0 0 1 2 2 v 14 a 2 2 0 0 1 -2 2 H 6 a 2 2 0 0 1 -2 -2 V 6 a 2 2 0 0 1 2 -2 h 2");
            Add(shapes, "clock-arrow-up",
                "M 12 6 v 6 l 2.229 1.114" + " " +
                "M 18 15 v 6" + " " +
                "m 21 18 -3 -3 -3 3" + " " +
                "M 21.92 13.265 a 10 10 0 1 0 -8.073 8.565");
            Add(shapes, "clock",
                "M 2 12 A 10 10 0 1 0 22 12 A 10 10 0 1 0 2 12 Z" + " " +
                "M 12 6 v 6 l 4 2");
            Add(shapes, "cloud-sun",
                "M 12 2 v 2" + " " +
                "m 4.93 4.93 1.41 1.41" + " " +
                "M 20 12 h 2" + " " +
                "m 19.07 4.93 -1.41 1.41" + " " +
                "M 15.947 12.65 a 4 4 0 0 0 -5.925 -4.128" + " " +
                "M 13 22 H 7 a 5 5 0 1 1 4.9 -6 H 13 a 3 3 0 0 1 0 6");
            Add(shapes, "disc-3",
                "M 2 12 A 10 10 0 1 0 22 12 A 10 10 0 1 0 2 12 Z" + " " +
                "M 6 12 c 0 -1.7 .7 -3.2 1.8 -4.2" + " " +
                "M 10 12 A 2 2 0 1 0 14 12 A 2 2 0 1 0 10 12 Z" + " " +
                "M 18 12 c 0 1.7 -.7 3.2 -1.8 4.2");
            Add(shapes, "ellipsis-vertical",
                "M 11 12 A 1 1 0 1 0 13 12 A 1 1 0 1 0 11 12 Z" + " " +
                "M 11 5 A 1 1 0 1 0 13 5 A 1 1 0 1 0 11 5 Z" + " " +
                "M 11 19 A 1 1 0 1 0 13 19 A 1 1 0 1 0 11 19 Z");
            Add(shapes, "eye-off",
                "M 10.733 5.076 a 10.744 10.744 0 0 1 11.205 6.575 1 1 0 0 1 0 .696 10.8 10.8 0 0 1 -1.444 2.49" + " " +
                "M 14.084 14.158 a 3 3 0 0 1 -4.242 -4.242" + " " +
                "M 17.479 17.499 a 10.75 10.75 0 0 1 -15.417 -5.151 1 1 0 0 1 0 -.696 10.75 10.75 0 0 1 4.446 -5.143" + " " +
                "m 2 2 20 20");
            Add(shapes, "file-down",
                "M 6 22 a 2 2 0 0 1 -2 -2 V 4 a 2 2 0 0 1 2 -2 h 8 a 2.4 2.4 0 0 1 1.704 .706 l 3.588 3.588 A 2.4 2.4 0 0 1 20 8 v 12 a 2 2 0 0 1 -2 2 z" + " " +
                "M 14 2 v 5 a 1 1 0 0 0 1 1 h 5" + " " +
                "M 12 18 v -6" + " " +
                "m 9 15 3 3 3 -3");
            Add(shapes, "file-up",
                "M 6 22 a 2 2 0 0 1 -2 -2 V 4 a 2 2 0 0 1 2 -2 h 8 a 2.4 2.4 0 0 1 1.704 .706 l 3.588 3.588 A 2.4 2.4 0 0 1 20 8 v 12 a 2 2 0 0 1 -2 2 z" + " " +
                "M 14 2 v 5 a 1 1 0 0 0 1 1 h 5" + " " +
                "M 12 12 v 6" + " " +
                "m 15 15 -3 -3 -3 3");
            Add(shapes, "film",
                "M 5 3 H 19 A 2 2 0 0 1 21 5 V 19 A 2 2 0 0 1 19 21 H 5 A 2 2 0 0 1 3 19 V 5 A 2 2 0 0 1 5 3 Z" + " " +
                "M 7 3 v 18" + " " +
                "M 3 7.5 h 4" + " " +
                "M 3 12 h 18" + " " +
                "M 3 16.5 h 4" + " " +
                "M 17 3 v 18" + " " +
                "M 17 7.5 h 4" + " " +
                "M 17 16.5 h 4");
            Add(shapes, "folder-input",
                "M 2 13 h 8" + " " +
                "M 2 9 V 5 a 2 2 0 0 1 2 -2 h 3.9 a 2 2 0 0 1 1.69 .9 l .81 1.2 a 2 2 0 0 0 1.67 .9 H 20 a 2 2 0 0 1 2 2 v 10 a 2 2 0 0 1 -2 2 H 4 a 2 2 0 0 1 -2 -2 v -1" + " " +
                "m 7 16 3 -3 -3 -3");
            Add(shapes, "folder-open",
                "m 6 14 1.5 -2.9 A 2 2 0 0 1 9.24 10 H 20 a 2 2 0 0 1 1.94 2.5 l -1.54 6 a 2 2 0 0 1 -1.95 1.5 H 4 a 2 2 0 0 1 -2 -2 V 5 a 2 2 0 0 1 2 -2 h 3.9 a 2 2 0 0 1 1.69 .9 l .81 1.2 a 2 2 0 0 0 1.67 .9 H 18 a 2 2 0 0 1 2 2 v 2");
            Add(shapes, "folder",
                "M 20 20 a 2 2 0 0 0 2 -2 V 8 a 2 2 0 0 0 -2 -2 h -7.9 a 2 2 0 0 1 -1.69 -.9 L 9.6 3.9 A 2 2 0 0 0 7.93 3 H 4 a 2 2 0 0 0 -2 2 v 13 a 2 2 0 0 0 2 2 Z");
            Add(shapes, "gamepad-2",
                "M 6 11 L 10 11" + " " +
                "M 8 9 L 8 13" + " " +
                "M 15 12 L 15.01 12" + " " +
                "M 18 10 L 18.01 10" + " " +
                "M 17.32 5 H 6.68 a 4 4 0 0 0 -3.978 3.59 l -.017 .152 C 2.604 9.416 2 14.456 2 16 a 3 3 0 0 0 3 3 c 1 0 1.5 -.5 2 -1 l 1.414 -1.414 A 2 2 0 0 1 9.828 16 h 4.344 a 2 2 0 0 1 1.414 .586 L 17 18 c .5 .5 1 1 2 1 a 3 3 0 0 0 3 -3 c 0 -1.545 -.604 -6.584 -.685 -7.258 q -.01 -.075 -.017 -.151 A 4 4 0 0 0 17.32 5");
            Add(shapes, "gift",
                "M 12 7 v 14" + " " +
                "M 20 11 v 8 a 2 2 0 0 1 -2 2 H 6 a 2 2 0 0 1 -2 -2 v -8" + " " +
                "M 7.5 7 a 1 1 0 0 1 0 -5 A 4.8 8 0 0 1 12 7 a 4.8 8 0 0 1 4.5 -5 1 1 0 0 1 0 5" + " " +
                "M 4 7 H 20 A 1 1 0 0 1 21 8 V 10 A 1 1 0 0 1 20 11 H 4 A 1 1 0 0 1 3 10 V 8 A 1 1 0 0 1 4 7 Z");
            Add(shapes, "github",
                "M 9 19 c -5 1.5 -5 -2.5 -7 -3 m 14 6 v -3.87 a 3.37 3.37 0 0 0 -.94 -2.61 c 3.14 -.35 6.44 -1.54 6.44 -7 A 5.44 5.44 0 0 0 20 4.77 5.07 5.07 0 0 0 19.91 1 S 18.73 .65 16 2.48 a 13.38 13.38 0 0 0 -7 0 C 6.27 .65 5.09 1 5.09 1 A 5.07 5.07 0 0 0 5 4.77 a 5.44 5.44 0 0 0 -1.5 3.78 c 0 5.42 3.3 6.61 6.44 7 A 3.37 3.37 0 0 0 9 18.13 V 22");
            Add(shapes, "globe",
                "M 2 12 A 10 10 0 1 0 22 12 A 10 10 0 1 0 2 12 Z" + " " +
                "M 12 2 a 14.5 14.5 0 0 0 0 20 14.5 14.5 0 0 0 0 -20" + " " +
                "M 2 12 h 20");
            Add(shapes, "grid-2x2",
                "M 12 3 v 18" + " " +
                "M 3 12 h 18" + " " +
                "M 5 3 H 19 A 2 2 0 0 1 21 5 V 19 A 2 2 0 0 1 19 21 H 5 A 2 2 0 0 1 3 19 V 5 A 2 2 0 0 1 5 3 Z");
            Add(shapes, "guitar",
                "m 11.9 12.1 4.514 -4.514" + " " +
                "M 20.1 2.3 a 1 1 0 0 0 -1.4 0 l -1.114 1.114 A 2 2 0 0 0 17 4.828 v 1.344 a 2 2 0 0 1 -.586 1.414 A 2 2 0 0 1 17.828 7 h 1.344 a 2 2 0 0 0 1.414 -.586 L 21.7 5.3 a 1 1 0 0 0 0 -1.4 z" + " " +
                "m 6 16 2 2" + " " +
                "M 8.23 9.85 A 3 3 0 0 1 11 8 a 5 5 0 0 1 5 5 3 3 0 0 1 -1.85 2.77 l -.92 .38 A 2 2 0 0 0 12 18 a 4 4 0 0 1 -4 4 6 6 0 0 1 -6 -6 4 4 0 0 1 4 -4 2 2 0 0 0 1.85 -1.23 z");
            Add(shapes, "history",
                "M 3 12 a 9 9 0 1 0 9 -9 9.75 9.75 0 0 0 -6.74 2.74 L 3 8" + " " +
                "M 3 3 v 5 h 5" + " " +
                "M 12 7 v 5 l 4 2");
            Add(shapes, "image-plus",
                "M 16 5 h 6" + " " +
                "M 19 2 v 6" + " " +
                "M 21 11.5 V 19 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 V 5 a 2 2 0 0 1 2 -2 h 7.5" + " " +
                "m 21 15 -3.086 -3.086 a 2 2 0 0 0 -2.828 0 L 6 21" + " " +
                "M 7 9 A 2 2 0 1 0 11 9 A 2 2 0 1 0 7 9 Z");
            Add(shapes, "image",
                "M 5 3 H 19 A 2 2 0 0 1 21 5 V 19 A 2 2 0 0 1 19 21 H 5 A 2 2 0 0 1 3 19 V 5 A 2 2 0 0 1 5 3 Z" + " " +
                "M 7 9 A 2 2 0 1 0 11 9 A 2 2 0 1 0 7 9 Z" + " " +
                "m 21 15 -3.086 -3.086 a 2 2 0 0 0 -2.828 0 L 6 21");
            Add(shapes, "info",
                "M 2 12 A 10 10 0 1 0 22 12 A 10 10 0 1 0 2 12 Z" + " " +
                "M 12 16 v -4" + " " +
                "M 12 8 h .01");
            Add(shapes, "layout-dashboard",
                "M 4 3 H 9 A 1 1 0 0 1 10 4 V 11 A 1 1 0 0 1 9 12 H 4 A 1 1 0 0 1 3 11 V 4 A 1 1 0 0 1 4 3 Z" + " " +
                "M 15 3 H 20 A 1 1 0 0 1 21 4 V 7 A 1 1 0 0 1 20 8 H 15 A 1 1 0 0 1 14 7 V 4 A 1 1 0 0 1 15 3 Z" + " " +
                "M 15 12 H 20 A 1 1 0 0 1 21 13 V 20 A 1 1 0 0 1 20 21 H 15 A 1 1 0 0 1 14 20 V 13 A 1 1 0 0 1 15 12 Z" + " " +
                "M 4 16 H 9 A 1 1 0 0 1 10 17 V 20 A 1 1 0 0 1 9 21 H 4 A 1 1 0 0 1 3 20 V 17 A 1 1 0 0 1 4 16 Z");
            Add(shapes, "layout-grid",
                "M 4 3 H 9 A 1 1 0 0 1 10 4 V 9 A 1 1 0 0 1 9 10 H 4 A 1 1 0 0 1 3 9 V 4 A 1 1 0 0 1 4 3 Z" + " " +
                "M 15 3 H 20 A 1 1 0 0 1 21 4 V 9 A 1 1 0 0 1 20 10 H 15 A 1 1 0 0 1 14 9 V 4 A 1 1 0 0 1 15 3 Z" + " " +
                "M 15 14 H 20 A 1 1 0 0 1 21 15 V 20 A 1 1 0 0 1 20 21 H 15 A 1 1 0 0 1 14 20 V 15 A 1 1 0 0 1 15 14 Z" + " " +
                "M 4 14 H 9 A 1 1 0 0 1 10 15 V 20 A 1 1 0 0 1 9 21 H 4 A 1 1 0 0 1 3 20 V 15 A 1 1 0 0 1 4 14 Z");
            Add(shapes, "library",
                "m 16 6 4 14" + " " +
                "M 12 6 v 14" + " " +
                "M 8 8 v 12" + " " +
                "M 4 4 v 16");
            Add(shapes, "lightbulb",
                "M 15 14 c .2 -1 .7 -1.7 1.5 -2.5 1 -.9 1.5 -2.2 1.5 -3.5 A 6 6 0 0 0 6 8 c 0 1 .2 2.2 1.5 3.5 .7 .7 1.3 1.5 1.5 2.5" + " " +
                "M 9 18 h 6" + " " +
                "M 10 22 h 4");
            Add(shapes, "link",
                "m 11 6 1.5 -1.5 a 5 5 0 0 1 8.415 3.51 A 5 5 0 0 1 19.5 11.5 L 18 13" + " " +
                "m 13 18 -1.5 1.5 a 5 5 0 0 1 -8.415 -3.51 A 5 5 0 0 1 4.5 12.5 L 6 11" + " " +
                "m 9 15 6 -6");
            Add(shapes, "list-checks",
                "M 13 5 h 8" + " " +
                "M 13 12 h 8" + " " +
                "M 13 19 h 8" + " " +
                "m 3 17 2 2 4 -4" + " " +
                "m 3 7 2 2 4 -4");
            Add(shapes, "list-filter",
                "M 2 5 h 20" + " " +
                "M 6 12 h 12" + " " +
                "M 9 19 h 6");
            Add(shapes, "list",
                "M 3 5 h .01" + " " +
                "M 3 12 h .01" + " " +
                "M 3 19 h .01" + " " +
                "M 8 5 h 13" + " " +
                "M 8 12 h 13" + " " +
                "M 8 19 h 13");
            Add(shapes, "map-pin",
                "M 20 10 c 0 4.993 -5.539 10.193 -7.399 11.799 a 1 1 0 0 1 -1.202 0 C 9.539 20.193 4 14.993 4 10 a 8 8 0 0 1 16 0" + " " +
                "M 9 10 A 3 3 0 1 0 15 10 A 3 3 0 1 0 9 10 Z");
            Add(shapes, "maximize",
                "M 8 3 H 5 a 2 2 0 0 0 -2 2 v 3" + " " +
                "M 21 8 V 5 a 2 2 0 0 0 -2 -2 h -3" + " " +
                "M 3 16 v 3 a 2 2 0 0 0 2 2 h 3" + " " +
                "M 16 21 h 3 a 2 2 0 0 0 2 -2 v -3");
            Add(shapes, "monitor-check",
                "m 9 10 2 2 4 -4" + " " +
                "M 4 3 H 20 A 2 2 0 0 1 22 5 V 15 A 2 2 0 0 1 20 17 H 4 A 2 2 0 0 1 2 15 V 5 A 2 2 0 0 1 4 3 Z" + " " +
                "M 12 17 v 4" + " " +
                "M 8 21 h 8");
            Add(shapes, "music-2",
                "M 4 18 A 4 4 0 1 0 12 18 A 4 4 0 1 0 4 18 Z" + " " +
                "M 12 18 V 2 l 7 4");
            Add(shapes, "panel-bottom",
                "M 5 3 H 19 A 2 2 0 0 1 21 5 V 19 A 2 2 0 0 1 19 21 H 5 A 2 2 0 0 1 3 19 V 5 A 2 2 0 0 1 5 3 Z" + " " +
                "M 3 15 h 18");
            Add(shapes, "panel-top",
                "M 5 3 H 19 A 2 2 0 0 1 21 5 V 19 A 2 2 0 0 1 19 21 H 5 A 2 2 0 0 1 3 19 V 5 A 2 2 0 0 1 5 3 Z" + " " +
                "M 3 9 h 18");
            Add(shapes, "pencil",
                "M 21.174 6.812 a 1 1 0 0 0 -3.986 -3.987 L 3.842 16.174 a 2 2 0 0 0 -.5 .83 l -1.321 4.352 a .5 .5 0 0 0 .623 .622 l 4.353 -1.32 a 2 2 0 0 0 .83 -.497 z" + " " +
                "m 15 5 4 4");
            Add(shapes, "plus",
                "M 5 12 h 14" + " " +
                "M 12 5 v 14");
            Add(shapes, "puzzle",
                "M 15.39 4.39 a 1 1 0 0 0 1.68 -.474 2.5 2.5 0 1 1 3.014 3.015 1 1 0 0 0 -.474 1.68 l 1.683 1.682 a 2.414 2.414 0 0 1 0 3.414 L 19.61 15.39 a 1 1 0 0 1 -1.68 -.474 2.5 2.5 0 1 0 -3.014 3.015 1 1 0 0 1 .474 1.68 l -1.683 1.682 a 2.414 2.414 0 0 1 -3.414 0 L 8.61 19.61 a 1 1 0 0 0 -1.68 .474 2.5 2.5 0 1 1 -3.014 -3.015 1 1 0 0 0 .474 -1.68 l -1.683 -1.682 a 2.414 2.414 0 0 1 0 -3.414 L 4.39 8.61 a 1 1 0 0 1 1.68 .474 2.5 2.5 0 1 0 3.014 -3.015 1 1 0 0 1 -.474 -1.68 l 1.683 -1.682 a 2.414 2.414 0 0 1 3.414 0 z");
            Add(shapes, "refresh-cw",
                "M 3 12 a 9 9 0 0 1 9 -9 9.75 9.75 0 0 1 6.74 2.74 L 21 8" + " " +
                "M 21 3 v 5 h -5" + " " +
                "M 21 12 a 9 9 0 0 1 -9 9 9.75 9.75 0 0 1 -6.74 -2.74 L 3 16" + " " +
                "M 8 16 H 3 v 5");
            Add(shapes, "rotate-ccw",
                "M 3 12 a 9 9 0 1 0 9 -9 9.75 9.75 0 0 0 -6.74 2.74 L 3 8" + " " +
                "M 3 3 v 5 h 5");
            Add(shapes, "rotate-cw",
                "M 21 12 a 9 9 0 1 1 -9 -9 c 2.52 0 4.93 1 6.74 2.74 L 21 8" + " " +
                "M 21 3 v 5 h -5");
            Add(shapes, "scale",
                "M 12 3 v 18" + " " +
                "m 19 8 3 8 a 5 5 0 0 1 -6 0 z V 7" + " " +
                "M 3 7 h 1 a 17 17 0 0 0 8 -2 17 17 0 0 0 8 2 h 1" + " " +
                "m 5 8 3 8 a 5 5 0 0 1 -6 0 z V 7" + " " +
                "M 7 21 h 10");
            Add(shapes, "scaling",
                "M 12 3 H 5 a 2 2 0 0 0 -2 2 v 14 a 2 2 0 0 0 2 2 h 14 a 2 2 0 0 0 2 -2 v -7" + " " +
                "M 14 15 H 9 v -5" + " " +
                "M 16 3 h 5 v 5" + " " +
                "M 21 3 9 15");
            Add(shapes, "search",
                "m 21 21 -4.34 -4.34" + " " +
                "M 3 11 A 8 8 0 1 0 19 11 A 8 8 0 1 0 3 11 Z");
            Add(shapes, "settings",
                "M 9.671 4.136 a 2.34 2.34 0 0 1 4.659 0 2.34 2.34 0 0 0 3.319 1.915 2.34 2.34 0 0 1 2.33 4.033 2.34 2.34 0 0 0 0 3.831 2.34 2.34 0 0 1 -2.33 4.033 2.34 2.34 0 0 0 -3.319 1.915 2.34 2.34 0 0 1 -4.659 0 2.34 2.34 0 0 0 -3.32 -1.915 2.34 2.34 0 0 1 -2.33 -4.033 2.34 2.34 0 0 0 0 -3.831 A 2.34 2.34 0 0 1 6.35 6.051 a 2.34 2.34 0 0 0 3.319 -1.915" + " " +
                "M 9 12 A 3 3 0 1 0 15 12 A 3 3 0 1 0 9 12 Z");
            Add(shapes, "shield-check",
                "M 20 13 c 0 5 -3.5 7.5 -7.66 8.95 a 1 1 0 0 1 -.67 -.01 C 7.5 20.5 4 18 4 13 V 6 a 1 1 0 0 1 1 -1 c 2 0 4.5 -1.2 6.24 -2.72 a 1.17 1.17 0 0 1 1.52 0 C 14.51 3.81 17 5 19 5 a 1 1 0 0 1 1 1 z" + " " +
                "m 9 12 2 2 4 -4");
            Add(shapes, "shield",
                "M 20 13 c 0 5 -3.5 7.5 -7.66 8.95 a 1 1 0 0 1 -.67 -.01 C 7.5 20.5 4 18 4 13 V 6 a 1 1 0 0 1 1 -1 c 2 0 4.5 -1.2 6.24 -2.72 a 1.17 1.17 0 0 1 1.52 0 C 14.51 3.81 17 5 19 5 a 1 1 0 0 1 1 1 z");
            Add(shapes, "shopping-cart",
                "m 2.05 2.05 1.099 -.028 a 1 1 0 0 1 1.008 .815 l 2.69 14.347 A 1 1 0 0 0 7.83 18 H 18" + " " +
                "M 4.563 5 h 16.435 a 1 1 0 0 1 .981 1.204 l -1.026 6.226 A 2 2 0 0 1 18.962 14 H 6.25" + " " +
                "M 16 20 A 2 2 0 1 0 20 20 A 2 2 0 1 0 16 20 Z" + " " +
                "M 6 20 A 2 2 0 1 0 10 20 A 2 2 0 1 0 6 20 Z");
            Add(shapes, "shuffle",
                "m 18 14 4 4 -4 4" + " " +
                "m 18 2 4 4 -4 4" + " " +
                "M 2 18 h 1.973 a 4 4 0 0 0 3.3 -1.7 l 5.454 -8.6 a 4 4 0 0 1 3.3 -1.7 H 22" + " " +
                "M 2 6 h 1.972 a 4 4 0 0 1 3.6 2.2" + " " +
                "M 22 18 h -6.041 a 4 4 0 0 1 -3.3 -1.8 l -.359 -.45");
            Add(shapes, "sliders-horizontal",
                "M 10 5 H 3" + " " +
                "M 12 19 H 3" + " " +
                "M 14 3 v 4" + " " +
                "M 16 17 v 4" + " " +
                "M 21 12 h -9" + " " +
                "M 21 19 h -5" + " " +
                "M 21 5 h -7" + " " +
                "M 8 10 v 4" + " " +
                "M 8 12 H 3");
            Add(shapes, "text-align-start",
                "M 21 5 H 3" + " " +
                "M 15 12 H 3" + " " +
                "M 17 19 H 3");
            Add(shapes, "trash-2",
                "M 3 6 h 18" + " " +
                "M 19 6 v 14 c 0 1 -1 2 -2 2 H 7 c -1 0 -2 -1 -2 -2 V 6" + " " +
                "M 8 6 V 4 c 0 -1 1 -2 2 -2 h 4 c 1 0 2 1 2 2 v 2" + " " +
                "M 10 11 L 10 17" + " " +
                "M 14 11 L 14 17");
            Add(shapes, "trash",
                "M 10 11 v 6" + " " +
                "M 14 11 v 6" + " " +
                "M 19 6 v 14 a 2 2 0 0 1 -2 2 H 7 a 2 2 0 0 1 -2 -2 V 6" + " " +
                "M 3 6 h 18" + " " +
                "M 8 6 V 4 a 2 2 0 0 1 2 -2 h 4 a 2 2 0 0 1 2 2 v 2");
            Add(shapes, "type",
                "M 12 4 v 16" + " " +
                "M 4 7 V 5 a 1 1 0 0 1 1 -1 h 14 a 1 1 0 0 1 1 1 v 2" + " " +
                "M 9 20 h 6");
            Add(shapes, "utensils",
                "M 3 2 v 7 c 0 1.1 .9 2 2 2 h 4 a 2 2 0 0 0 2 -2 V 2" + " " +
                "M 7 2 v 20" + " " +
                "M 21 15 V 2 a 5 5 0 0 0 -5 5 v 6 c 0 1.1 .9 2 2 2 z m 0 0 v 7");
            Add(shapes, "volume-2",
                "M 11 4.702 a .705 .705 0 0 0 -1.203 -.498 L 6.413 7.587 A 1.4 1.4 0 0 1 5.416 8 H 3 a 1 1 0 0 0 -1 1 v 6 a 1 1 0 0 0 1 1 h 2.416 a 1.4 1.4 0 0 1 .997 .413 l 3.383 3.384 A .705 .705 0 0 0 11 19.298 z" + " " +
                "M 16 9 a 5 5 0 0 1 0 6" + " " +
                "M 19.364 18.364 a 9 9 0 0 0 0 -12.728");
            Add(shapes, "volume-x",
                "M 11 4.702 a .7 .7 0 0 0 -1.203 -.498 L 6.413 7.587 A 1.4 1.4 0 0 1 5.416 8 H 3 a 1 1 0 0 0 -1 1 v 6 a 1 1 0 0 0 1 1 h 2.416 a 1.4 1.4 0 0 1 .997 .413 l 3.383 3.384 A .7 .7 0 0 0 11 19.298 z" + " " +
                "m 16.5 14.5 5 -5" + " " +
                "m 16.5 9.5 5 5");
            Add(shapes, "wrench",
                "M 14.7 6.3 a 1 1 0 0 0 0 1.4 l 1.6 1.6 a 1 1 0 0 0 1.4 0 l 3.106 -3.105 c .32 -.322 .863 -.22 .983 .218 a 6 6 0 0 1 -8.259 7.057 l -7.91 7.91 a 1 1 0 0 1 -2.999 -3 l 7.91 -7.91 a 6 6 0 0 1 7.057 -8.259 c .438 .12 .54 .662 .219 .984 z");
            return shapes;
        }

        private static void Add(Dictionary<string, Geometry> shapes, string name, string data)
        {
            Geometry geometry = Geometry.Parse(data);
            geometry.Freeze();
            shapes.Add(name, geometry);
        }

        internal static bool Contains(string name)
        {
            return name != null && Shapes.ContainsKey(name);
        }

        internal static Geometry GeometryFor(string name)
        {
            Geometry geometry;
            if (name == null || !Shapes.TryGetValue(name, out geometry))
                throw new ArgumentException("Unknown Lucide icon: " + name, "name");
            return geometry;
        }

        internal static System.Windows.Shapes.Path MenuPath(string name, double size, Brush stroke)
        {
            var data = new GeometryGroup
            {
                Transform = new ScaleTransform(size / GridSize, size / GridSize)
            };
            data.Children.Add(GeometryFor(Contains(name) ? name : "circle-help"));
            data.Freeze();
            return new System.Windows.Shapes.Path
            {
                Data = data, Width = size, Height = size, Stretch = Stretch.None,
                Stroke = stroke ?? FluentUi.Secondary, StrokeThickness = StrokeWidth * size / GridSize,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false
            };
        }

        internal static FrameworkElement Icon(string name, double size, Brush stroke)
        {
            var canvas = new Canvas
            {
                Width = GridSize, Height = GridSize,
                IsHitTestVisible = false, SnapsToDevicePixels = true
            };
            var path = new System.Windows.Shapes.Path
            {
                Data = GeometryFor(name),
                Stroke = stroke ?? FluentUi.Foreground,
                StrokeThickness = StrokeWidth,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Fill = Brushes.Transparent,
                IsHitTestVisible = false,
                SnapsToDevicePixels = true,
                Tag = "Lucide:" + name
            };
            canvas.Children.Add(path);
            return new Viewbox
            {
                Child = canvas,
                Width = size, Height = size,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true,
                Tag = "LucideIcon:" + name
            };
        }
    }
}
