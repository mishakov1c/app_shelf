// Official updates use static public release metadata. Third-party GitHub plugins
// retain their existing REST API transport and isolated API cooldown.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace AppShelf
{
    internal static class AppUpdate
    {
        // Standalone compatibility tests and installer helpers retain the Russian fallback.
        internal static Func<string, string, string> LocalizeText = delegate(string russian, string english) { return russian; };

        internal const string Owner = "mishakov1c";
        internal const string Repository = "app_shelf";
        private const long MaximumDownloadBytes = 200L * 1024 * 1024;
        private static string StagingRoot
        {
            get { return Path.Combine(ConfigStore.LocalDataDirectory, "Updates"); }
        }

        private static string CacheRoot
        {
            get { return Path.Combine(ConfigStore.LocalDataDirectory, "UpdateCache"); }
        }
        private static readonly object CacheGate = new object();
        private static readonly object FlightGate = new object();
        private static readonly Dictionary<string, Task<object>> Flights = new Dictionary<string, Task<object>>(StringComparer.Ordinal);
        private static readonly HashSet<string> Downloads = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, DateTime> DownloadLimits = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        // A concurrent identical manual request joins the in-flight result, not a stale timed cache.
        internal static T SingleFlight<T>(string key, Func<T> action)
        {
            Task<object> task;
            TaskCompletionSource<object> source = null;
            lock (FlightGate)
            {
                if (!Flights.TryGetValue(key, out task))
                {
                    source = new TaskCompletionSource<object>();
                    task = source.Task; Flights.Add(key, task);
                }
            }
            if (source != null)
            {
                try { source.SetResult(action()); }
                catch (Exception error) { source.SetException(error); }
                finally { lock (FlightGate) Flights.Remove(key); }
            }
            return (T)task.GetAwaiter().GetResult();
        }

        private sealed class DownloadLease : IDisposable
        {
            private readonly string key;
            internal DownloadLease(string value)
            {
                key = value;
                lock (FlightGate)
                {
                    DateTime retry;
                    if (DownloadLimits.TryGetValue(key, out retry) && retry > DateTime.UtcNow)
                        throw new GithubRateLimitException(retry);
                    if (!Downloads.Add(key)) throw new IOException(LocalizeText("Этот файл уже скачивается.", "This file is already downloading."));
                }
            }
            public void Dispose() { lock (FlightGate) Downloads.Remove(key); }
        }

        internal static T DownloadOnce<T>(string key, Func<T> action)
        {
            using (new DownloadLease(key))
            {
                try { return action(); }
                catch (GithubRateLimitException error)
                {
                    // Only this asset is blocked. Do not poison the shared API cooldown.
                    lock (FlightGate) DownloadLimits[key] = error.RetryUtc;
                    throw;
                }
            }
        }

        private static HttpWebResponse AssetResponse(HttpWebRequest request)
        {
            try { return (HttpWebResponse)request.GetResponse(); }
            catch (WebException error)
            {
                using (HttpWebResponse response = error.Response as HttpWebResponse)
                {
                    if (response != null)
                    {
                        DateTime? retry = RateLimitUntil((int)response.StatusCode, null, null, response.Headers["Retry-After"], DateTime.UtcNow);
                        if (retry.HasValue) throw new GithubRateLimitException(retry.Value);
                    }
                    throw;
                }
            }
        }

        [DataContract]
        private sealed class CachedFeed
        {
            [DataMember] public long CheckedUtcTicks;
            [DataMember] public string Json;
        }

        internal sealed class CheckResult
        {
            internal Release[] Releases;
            internal DateTime? CheckedUtc;
            internal DateTime? RetryUtc;
            internal bool FromCache;
            internal string Error;
        }

        internal sealed class GithubRateLimitException : IOException
        {
            internal readonly DateTime RetryUtc;
            internal GithubRateLimitException(DateTime retryUtc)
                : base(LocalizeText("GitHub временно ограничил запросы.", "GitHub has temporarily limited requests.")) { RetryUtc = retryUtc; }
        }

        // DataContractJsonSerializer assigns these fields via reflection.
        // The test harness treats compiler warnings as errors (CS0649).
#pragma warning disable 0649
        [DataContract]
        private sealed class PublicReleaseFeed
        {
            [DataMember(Name = "schema")] public int Schema;
            [DataMember(Name = "repository")] public string Repository;
            [DataMember(Name = "releases")] public List<GithubRelease> Releases;
        }

        [DataContract]
        private sealed class GithubRelease
        {
            [DataMember(Name = "tag_name")] public string Tag;
            [DataMember(Name = "body")] public string Body;
            [DataMember(Name = "draft")] public bool Draft;
            [DataMember(Name = "prerelease")] public bool Prerelease;
            [DataMember(Name = "assets")] public List<GithubAsset> Assets;
        }

        [DataContract]
        private sealed class GithubAsset
        {
            [DataMember(Name = "name")] public string Name;
            [DataMember(Name = "size")] public long Size;
            [DataMember(Name = "digest")] public string Digest;
            [DataMember(Name = "browser_download_url")] public string DownloadUrl;
        }
#pragma warning restore 0649

        internal sealed class Release
        {
            internal Version Version;
            internal string VersionText;
            internal bool IsBeta;
            internal string Notes;
            internal string DownloadUrl;
            internal string Sha256;
            internal long Size;
        }

        internal sealed class PreparedUpdate
        {
            internal string Directory;
            internal string Payload;
            internal string Sha256;
            internal string Version;
        }

        internal static Version ParseVersion(string text)
        {
            string value = (text ?? "").Trim();
            if (value.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                value = value.Substring(1);
            if (!Regex.IsMatch(value, @"\A[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z"))
                throw new InvalidDataException(LocalizeText("Некорректный номер версии релиза.", "Invalid release version."));
            Version version;
            if (!Version.TryParse(value, out version) || version.Major < 0 ||
                version.Minor < 0 || version.Build < 0)
                throw new InvalidDataException(LocalizeText("Некорректный номер версии релиза.", "Invalid release version."));
            return version;
        }

        internal static Version InstalledVersion()
        {
            Version value = typeof(AppUpdate).Assembly.GetName().Version;
            return new Version(value.Major, value.Minor, value.Build);
        }

        // Keep the numeric assembly version separate from the semantic release tag.
        // Stable wins over all beta builds with the same numeric version.
        internal static string NormalizeReleaseVersion(string text)
        {
            string value = (text ?? "").Trim();
            Match match = Regex.Match(value,
                @"\A[vV]?((?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4}))(?:-beta\.([1-9][0-9]{0,8}))?\z");
            if (!match.Success)
                throw new InvalidDataException(LocalizeText("Некорректный номер версии релиза.", "Invalid release version."));
            Version core = ParseVersion(match.Groups[1].Value);
            if (core.Major > 65534 || core.Minor > 65534 || core.Build > 65534)
                throw new InvalidDataException(LocalizeText("Некорректный номер версии релиза.", "Invalid release version."));
            return match.Groups[1].Value + (match.Groups[2].Success
                ? "-beta." + match.Groups[2].Value : "");
        }

        private static Version CoreVersion(string normalized)
        {
            return ParseVersion(normalized.Split('-')[0]);
        }

        internal static int CompareReleaseVersions(string first, string second)
        {
            string a = NormalizeReleaseVersion(first);
            string b = NormalizeReleaseVersion(second);
            int core = CoreVersion(a).CompareTo(CoreVersion(b));
            if (core != 0) return core;
            int ai = a.IndexOf("-beta.", StringComparison.Ordinal);
            int bi = b.IndexOf("-beta.", StringComparison.Ordinal);
            int an = ai < 0 ? Int32.MaxValue : Int32.Parse(a.Substring(ai + 6),
                System.Globalization.CultureInfo.InvariantCulture);
            int bn = bi < 0 ? Int32.MaxValue : Int32.Parse(b.Substring(bi + 6),
                System.Globalization.CultureInfo.InvariantCulture);
            return an.CompareTo(bn);
        }

        internal static string InstalledVersionText()
        {
            Assembly assembly = typeof(AppUpdate).Assembly;
            AssemblyInformationalVersionAttribute info =
                (AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(
                    assembly, typeof(AssemblyInformationalVersionAttribute));
            if (info != null)
            {
                // Old development/test builds may use a different informational suffix.
                // Published beta metadata must match the numeric assembly version.
                string value = info.InformationalVersion;
                if (value != null && value.IndexOf("-beta.", StringComparison.Ordinal) >= 0)
                {
                    string normalized = NormalizeReleaseVersion(value);
                    if (!CoreVersion(normalized).Equals(InstalledVersion()))
                        throw new InvalidDataException(LocalizeText("Метаданные бета-версии не совпадают.", "Pre-release metadata does not match."));
                    return normalized;
                }
            }
            return InstalledVersion().ToString(3);
        }

        internal static DateTime? RateLimitUntil(int status, string remaining,
            string reset, string retryAfter, DateTime now)
        {
            if (status != 403 && status != 429) return null;
            long seconds;
            DateTime retry;
            DateTime? until = null;
            if (Int64.TryParse(retryAfter, out seconds) && seconds >= 0 && seconds <= 604800)
                until = now.AddSeconds(seconds);
            else if (DateTime.TryParse(retryAfter, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal, out retry))
                until = retry.ToUniversalTime();
            if (remaining == "0" && Int64.TryParse(reset, out seconds) &&
                seconds >= 0 && seconds <= 253402300799L)
            {
                retry = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds);
                if (!until.HasValue || retry > until.Value) until = retry;
            }
            if (status == 429 || remaining == "0" || !String.IsNullOrWhiteSpace(retryAfter))
                return until.HasValue && until.Value > now ? until.Value : now.AddMinutes(1);
            return null; // Not every 403 is a rate limit.
        }

        private static T ReadGithub<T>(string address, bool allowRedirect = true, int maxBytes = 8 * 1024 * 1024)
        {
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(address);
            request.Method = "GET";
            request.UserAgent = "AppShelf-update-check";
            request.Accept = address.StartsWith("https://raw.githubusercontent.com/", StringComparison.Ordinal)
                ? "application/json" : "application/vnd.github+json";
            request.AllowAutoRedirect = allowRedirect;
            request.Timeout = 15000;
            request.ReadWriteTimeout = 15000;
            try
            {
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                using (Stream input = response.GetResponseStream())
                using (MemoryStream buffer = new MemoryStream())
                {
                    byte[] block = new byte[8192];
                    int count;
                    while ((count = input.Read(block, 0, block.Length)) != 0)
                    {
                        if (buffer.Length + count > maxBytes)
                            throw new InvalidDataException(LocalizeText("Слишком большой ответ GitHub.", "GitHub response is too large."));
                        buffer.Write(block, 0, count);
                    }
                    buffer.Position = 0;
                    return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(buffer);
                }
            }
            catch (WebException error)
            {
                using (HttpWebResponse response = error.Response as HttpWebResponse)
                {
                    if (response == null) throw;
                    int status = (int)response.StatusCode;
                    DateTime? retry = RateLimitUntil(status,
                        response.Headers["X-RateLimit-Remaining"],
                        response.Headers["X-RateLimit-Reset"],
                        response.Headers["Retry-After"], DateTime.UtcNow);
                    if (retry.HasValue) throw new GithubRateLimitException(retry.Value);
                    if (status == 403)
                        throw new IOException(LocalizeText("GitHub отказал в доступе (403). Проверь сеть, VPN и доступ к GitHub.", "GitHub denied access (403). Check your network, VPN and access to GitHub."), error);
                    throw;
                }
            }
        }

        // The official directory is metadata only. It never supplies executable
        // URLs, hashes or credentials; packages still go through the release validator.
        internal const string CatalogAddress = "https://raw.githubusercontent.com/mishakov1c/app_shelf/main/plugin-catalog.json";
        private const string CatalogSeed = @"{""schema"":1,""plugins"":[{""id"":""appshelf.network"",""repository"":""mishakov1c/app_shelf_network"",""nameRu"":""Сеть"",""nameEn"":""Network"",""descriptionRu"":""Мониторинг доступности интернета, DNS, маршрутов и VPN."",""descriptionEn"":""Internet availability, DNS, routing and VPN diagnostics."",""minCore"":""2.31.0""},{""id"":""mishakov1c.clipboard"",""repository"":""mishakov1c/app_shelf_clipboard"",""nameRu"":""Буфер обмена"",""nameEn"":""Clipboard"",""descriptionRu"":""Локальная история буфера обмена, поиск и быстрый доступ."",""descriptionEn"":""Local clipboard history, search and quick access."",""minCore"":""2.31.0""},{""id"":""appshelf.myday"",""repository"":""mishakov1c/app_shelf_myday"",""nameRu"":""Мой день"",""nameEn"":""My Day"",""descriptionRu"":""Дела и напоминания, календарь и статистика выполнения."",""descriptionEn"":""Daily tasks, reminders, calendar and completion statistics."",""minCore"":""2.31.0""}]}";
        [DataContract]
        internal sealed class CatalogEntry
        {
            [DataMember(Name = "id", IsRequired = true)] public string Id { get; set; }
            [DataMember(Name = "repository", IsRequired = true)] public string Repository { get; set; }
            [DataMember(Name = "nameRu", IsRequired = true)] public string NameRu { get; set; }
            [DataMember(Name = "nameEn", IsRequired = true)] public string NameEn { get; set; }
            [DataMember(Name = "descriptionRu", IsRequired = true)] public string DescriptionRu { get; set; }
            [DataMember(Name = "descriptionEn", IsRequired = true)] public string DescriptionEn { get; set; }
            [DataMember(Name = "minCore", IsRequired = true)] public string MinCore { get; set; }
            internal bool Compatible { get { return InstalledVersion().CompareTo(ParseVersion(MinCore)) >= 0; } }
        }

        [DataContract]
        internal sealed class CatalogDocument
        {
            [DataMember(Name = "schema", IsRequired = true)] public int Schema { get; set; }
            [DataMember(Name = "plugins", IsRequired = true)] public CatalogEntry[] Plugins { get; set; }
        }

        internal sealed class CatalogResult
        {
            internal CatalogEntry[] Entries;
            internal DateTime? CheckedUtc;
            internal bool FromCache, Bundled;
            internal string Error;
        }

        internal static bool IsCatalogRepository(string repository)
        {
            return ValidPluginRepository(repository) &&
                repository.StartsWith(Owner + "/app_shelf_", StringComparison.Ordinal);
        }

        // Early metadata validation only; the package store independently
        // validates the actual staged package identity before installation.
        private static bool ValidCatalogId(string id)
        {
            if (id == null || id.Length > 100 || !Regex.IsMatch(id,
                @"\A[a-z][a-z0-9-]{0,31}(?:\.[a-z][a-z0-9-]{0,31}){1,3}\z", RegexOptions.CultureInvariant))
                return false;
            foreach (string segment in id.Split('.'))
                if (Regex.IsMatch(segment, @"\A(?:con|prn|aux|nul|com[0-9]|lpt[0-9])\z", RegexOptions.CultureInvariant)) return false;
            return true;
        }

        private static bool CatalogText(string value, int limit)
        {
            if (String.IsNullOrWhiteSpace(value) || value.Length > limit) return false;
            foreach (char ch in value) if (Char.IsControl(ch)) return false;
            return true;
        }

        internal static CatalogDocument ValidateCatalog(CatalogDocument document)
        {
            if (document == null || document.Schema != 1 || document.Plugins == null || document.Plugins.Length > 64)
                throw new InvalidDataException(LocalizeText("Некорректный каталог плагинов.", "Invalid plugin catalog."));
            HashSet<string> ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> repos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (CatalogEntry entry in document.Plugins)
            {
                if (entry == null || !IsCatalogRepository(entry.Repository) ||
                    String.IsNullOrEmpty(entry.Id) || !ValidCatalogId(entry.Id) ||
                    !ids.Add(entry.Id) || !repos.Add(entry.Repository) ||
                    !CatalogText(entry.NameRu, 100) || !CatalogText(entry.NameEn, 100) ||
                    !CatalogText(entry.DescriptionRu, 400) || !CatalogText(entry.DescriptionEn, 400) ||
                    entry.MinCore == null || PluginVersion(entry.MinCore) != entry.MinCore)
                    throw new InvalidDataException(LocalizeText("Некорректная или повторяющаяся запись каталога.", "Invalid or duplicate catalog entry."));
            }
            return document;
        }

        internal static CatalogDocument ParseCatalog(string json)
        {
            if (json == null || Encoding.UTF8.GetByteCount(json) > 128 * 1024)
                throw new InvalidDataException("Catalog size limit exceeded.");
            using (MemoryStream input = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return ValidateCatalog((CatalogDocument)new DataContractJsonSerializer(typeof(CatalogDocument)).ReadObject(input));
        }

        internal static CatalogResult ReadCatalogWithCache(string root, Func<CatalogDocument> fetch, DateTime now)
        {
            return SingleFlight("catalog:" + Path.GetFullPath(root), delegate
            {
                string path = Path.Combine(root, "catalog-v1.json");
                try
                {
                    CatalogDocument document = ValidateCatalog(fetch());
                    using (MemoryStream buffer = new MemoryStream())
                    {
                        new DataContractJsonSerializer(typeof(CatalogDocument)).WriteObject(buffer, document);
                        SaveCache(path, new CachedFeed { CheckedUtcTicks = now.Ticks, Json = Encoding.UTF8.GetString(buffer.ToArray()) });
                    }
                    return new CatalogResult { Entries = document.Plugins, CheckedUtc = now };
                }
                catch (Exception error)
                {
                    CachedFeed saved = LoadCache(path);
                    DateTime? checkedUtc = CacheTime(saved);
                    if (checkedUtc.HasValue && checkedUtc.Value <= now)
                        try { return new CatalogResult { Entries = ParseCatalog(saved.Json).Plugins,
                            CheckedUtc = checkedUtc, FromCache = true, Error = error.Message }; }
                        catch (Exception invalidCache) { ConfigStore.Log(invalidCache); }
                    return new CatalogResult { Entries = ParseCatalog(CatalogSeed).Plugins, Bundled = true, Error = error.Message };
                }
            });
        }

        internal static CatalogResult ReadPluginCatalog()
        {
            return ReadCatalogWithCache(CacheRoot, delegate {
                return ReadGithub<CatalogDocument>(CatalogAddress, false, 128 * 1024);
            }, DateTime.UtcNow);
        }

        // Future owner-published catalog entries need no new core build. Keep
        // this transport separate from existing third-party installed updates.
        internal static PluginCheckResult CheckCatalogReleases(CatalogEntry entry)
        {
            if (entry == null || !IsCatalogRepository(entry.Repository)) throw new InvalidDataException("Invalid catalog source.");
            string repository = entry.Repository;
            if (UsesPublicFeed(repository)) return CheckPluginManually(repository, "0.0.0");
            string root = Path.Combine(CacheRoot, "catalog-releases-v1", repository.Replace("/", "__"));
            return CheckPluginManuallyWithCache(repository, "0.0.0", root, delegate(string source) {
                return ValidatePublicFeed(ReadGithub<PublicReleaseFeed>(
                    "https://raw.githubusercontent.com/" + source + "/update-feed/releases.json", false), source, true);
            }, DateTime.UtcNow);
        }

        internal static bool UsesPublicFeed(string repository)
        {
            return repository == Owner + "/" + Repository ||
                repository == Owner + "/app_shelf_clipboard" ||
                repository == Owner + "/app_shelf_network" ||
                repository == Owner + "/app_shelf_myday";
        }

        internal static string PublicFeedAddress(string repository)
        {
            if (!UsesPublicFeed(repository)) throw new InvalidDataException("Unknown official update repository.");
            return "https://raw.githubusercontent.com/" + repository + "/update-feed/releases.json";
        }

        internal static string SourceCacheRoot(string root, string repository)
        {
            return UsesPublicFeed(repository)
                ? Path.Combine(root, "public-v1", repository.Replace("/", "__"))
                : root;
        }

        private static string ValidatePublicFeed(PublicReleaseFeed feed, string repository, bool catalogSource = false)
        {
            if (!(UsesPublicFeed(repository) || (catalogSource && IsCatalogRepository(repository))) || feed == null || feed.Schema != 1 ||
                !String.Equals(feed.Repository, repository, StringComparison.Ordinal) ||
                feed.Releases == null || feed.Releases.Count > 1000)
                throw new InvalidDataException(LocalizeText("Некорректный публичный манифест обновлений.", "Invalid public update manifest."));
            HashSet<string> tags = new HashSet<string>(StringComparer.Ordinal);
            foreach (GithubRelease release in feed.Releases)
                if (release == null || release.Draft || String.IsNullOrWhiteSpace(release.Tag) ||
                    !tags.Add(release.Tag))
                    throw new InvalidDataException(LocalizeText("Некорректные или повторяющиеся релизы в манифесте.", "Invalid or duplicate releases in manifest."));
            // Keep all existing version, channel, asset URL, size and digest validation.
            using (MemoryStream buffer = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(List<GithubRelease>)).WriteObject(buffer, feed.Releases);
                return Encoding.UTF8.GetString(buffer.ToArray());
            }
        }

        internal static string ValidatePublicFeedJson(string json, string repository)
        {
            using (MemoryStream input = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return ValidatePublicFeed((PublicReleaseFeed)new DataContractJsonSerializer(typeof(PublicReleaseFeed)).ReadObject(input), repository);
        }

        private static string ReadPublicFeed(string repository)
        {
            // Exact allowlist and no redirects. No REST fallback for official repositories,
            // including during API cooldown or an unavailable/malformed static manifest.
            return ValidatePublicFeed(ReadGithub<PublicReleaseFeed>(PublicFeedAddress(repository), false), repository);
        }

        private static string ReadReleaseFeed(bool includeBeta)
        {
            // One manifest contains both channels and historical versions for repeat downloads.
            return ReadPublicFeed(Owner + "/" + Repository);
        }

        private static CachedFeed LoadCache(string path)
        {
            try
            {
                FileInfo info = new FileInfo(path);
                if (!info.Exists || info.Length > 32 * 1024 * 1024) return null;
                using (FileStream input = File.OpenRead(path))
                    return (CachedFeed)new DataContractJsonSerializer(typeof(CachedFeed)).ReadObject(input);
            }
            catch (Exception error) { ConfigStore.Log(error); return null; }
        }

        private static void SaveCache(string path, CachedFeed value, bool strict = false)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using (FileStream output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                {
                    new DataContractJsonSerializer(typeof(CachedFeed)).WriteObject(output, value);
                    output.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch (Exception error) { ConfigStore.Log(error); if (strict) throw; }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
        }

        private static DateTime? CacheTime(CachedFeed entry)
        {
            if (entry == null || entry.CheckedUtcTicks <= 0 ||
                entry.CheckedUtcTicks > DateTime.MaxValue.Ticks) return null;
            return new DateTime(entry.CheckedUtcTicks, DateTimeKind.Utc);
        }

        internal static CheckResult CheckWithCache(bool includeBeta, string root,
            Func<bool, string> fetch, DateTime now, bool force = false, string installed = null)
        {
            lock (CacheGate)
            {
                string channel = Path.Combine(root, includeBeta ? "beta.json" : "stable.json");
                string cooldown = Path.Combine(root, "cooldown.json");
                CachedFeed saved = LoadCache(channel);
                DateTime? checkedUtc = CacheTime(saved);
                Release[] cached = null;
                if (checkedUtc.HasValue && checkedUtc.Value <= now)
                {
                    try { cached = SelectCheckedCore(saved.Json, includeBeta, installed); }
                    catch (Exception error) { ConfigStore.Log(error); checkedUtc = null; }
                }
                else checkedUtc = null;
                DateTime? retry = CacheTime(LoadCache(cooldown));
                if (retry.HasValue && retry.Value > now)
                    return new CheckResult { Releases = cached, CheckedUtc = checkedUtc,
                        RetryUtc = retry, FromCache = true };
                if (!force && cached != null && checkedUtc.HasValue &&
                    now - checkedUtc.Value < TimeSpan.FromSeconds(60))
                    return new CheckResult { Releases = cached, CheckedUtc = checkedUtc,
                        FromCache = true };
                try
                {
                    string json = fetch(includeBeta);
                    Release[] fresh = SelectCheckedCore(json, includeBeta, installed);
                    SaveCache(channel, new CachedFeed { CheckedUtcTicks = now.Ticks, Json = json });
                    return new CheckResult { Releases = fresh, CheckedUtc = now };
                }
                catch (GithubRateLimitException error)
                {
                    SaveCache(cooldown, new CachedFeed { CheckedUtcTicks = error.RetryUtc.Ticks });
                    return new CheckResult { Releases = cached, CheckedUtc = checkedUtc,
                        RetryUtc = error.RetryUtc, FromCache = true };
                }
                catch (Exception error)
                {
                    ConfigStore.Log(error);
                    return new CheckResult { Releases = cached, CheckedUtc = checkedUtc,
                        FromCache = cached != null, Error = error.Message };
                }
            }
        }

        internal static CheckResult CheckWithDetails(bool includeBeta)
        {
            return CheckWithCache(includeBeta, SourceCacheRoot(CacheRoot, Owner + "/" + Repository), ReadReleaseFeed, DateTime.UtcNow);
        }

        internal static CheckResult CheckManually(bool includeBeta)
        {
            string installed = InstalledVersionText();
            return SingleFlight("core:" + includeBeta + ":" + installed, delegate
            {
                // The bounded list also contains the installed release for repeat downloads.
                return CheckWithCache(includeBeta, SourceCacheRoot(CacheRoot, Owner + "/" + Repository), delegate(bool beta) { return ReadReleaseFeed(true); },
                    DateTime.UtcNow, true, installed);
            });
        }

        internal static Release[] SelectCheckedCore(string json, bool includeBeta, string installed)
        {
            Release[] latest = SelectAvailableFromJson(json, includeBeta);
            if (installed == null) return latest;
            foreach (Release release in latest) if (release.VersionText == installed) return latest;
            List<GithubRelease> entries;
            using (MemoryStream input = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                entries = (List<GithubRelease>)new DataContractJsonSerializer(typeof(List<GithubRelease>)).ReadObject(input);
            if (entries != null) foreach (GithubRelease entry in entries)
            {
                if (entry == null || entry.Draft) continue;
                string version;
                try { version = NormalizeReleaseVersion(entry.Tag); } catch (InvalidDataException) { continue; }
                if (version != installed) continue;
                try
                {
                    Release current = SelectRelease(new List<GithubRelease> { entry }, true);
                    List<Release> result = new List<Release>(latest); result.Add(current); return result.ToArray();
                }
                catch (InvalidDataException error) { ConfigStore.Log(error); }
            }
            return latest;
        }

        internal static Release Check()
        {
            return CheckChannel(false);
        }

        internal static Release CheckChannel(bool includeBeta)
        {
            return CheckAvailable(includeBeta)[0];
        }

        internal static Release[] CheckAvailable(bool includeBeta)
        {
            CheckResult result = CheckWithDetails(includeBeta);
            if (result.RetryUtc.HasValue) throw new GithubRateLimitException(result.RetryUtc.Value);
            if (result.Error != null) throw new IOException(result.Error);
            return result.Releases;
        }

        internal static Release SelectReleaseFromJson(string json, bool includeBeta)
        {
            using (MemoryStream buffer = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return SelectRelease((List<GithubRelease>)new DataContractJsonSerializer(
                    typeof(List<GithubRelease>)).ReadObject(buffer), includeBeta);
        }

        private static Release[] SelectAvailable(List<GithubRelease> releases, bool includeBeta)
        {
            Release newest = SelectRelease(releases, includeBeta);
            if (!newest.IsBeta) return new Release[] { newest };
            // When a newer beta exists, a stable version must still be selectable.
            Release stable = SelectRelease(releases, false);
            return new Release[] { newest, stable };
        }

        internal static Release[] SelectAvailableFromJson(string json, bool includeBeta)
        {
            using (MemoryStream buffer = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return SelectAvailable((List<GithubRelease>)new DataContractJsonSerializer(
                    typeof(List<GithubRelease>)).ReadObject(buffer), includeBeta);
        }

        private static Release SelectRelease(List<GithubRelease> releases, bool includeBeta)
        {
            GithubRelease release = null;
            string versionText = null;
            if (releases != null)
                foreach (GithubRelease candidate in releases)
                {
                    if (candidate == null || candidate.Draft ||
                        (candidate.Prerelease && !includeBeta)) continue;
                    string tag;
                    try { tag = NormalizeReleaseVersion(candidate.Tag); }
                    catch (InvalidDataException) { continue; }
                    bool beta = tag.IndexOf("-beta.", StringComparison.Ordinal) >= 0;
                    if (beta != candidate.Prerelease) continue;
                    if (release == null || CompareReleaseVersions(tag, versionText) > 0)
                    {
                        release = candidate;
                        versionText = tag;
                    }
                }
            if (release == null)
                throw new InvalidDataException(LocalizeText("Нет подходящего опубликованного релиза.", "No suitable published release found."));
            Version version = CoreVersion(versionText);
            GithubAsset asset = null;
            if (release.Assets != null)
                foreach (GithubAsset item in release.Assets)
                    if (item != null && item.Name == "AppShelf.exe")
                    {
                        asset = item;
                        break;
                    }
            if (asset == null || asset.Size < 10000 || asset.Size > MaximumDownloadBytes)
                throw new InvalidDataException(
                    LocalizeText("Релиз должен содержать AppShelf.exe допустимого размера.", "The release must contain AppShelf.exe of a supported size."));

            string hash = ExtractSha256(asset.Digest);
            if (hash == null)
                throw new InvalidDataException(
                    LocalizeText("GitHub не предоставил SHA-256 для AppShelf.exe. Установка запрещена.", "GitHub did not provide a SHA-256 for AppShelf.exe. Installation is blocked."));

            Uri download;
            if (!Uri.TryCreate(asset.DownloadUrl, UriKind.Absolute, out download) ||
                download.Scheme != Uri.UriSchemeHttps ||
                !String.Equals(download.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(download.AbsolutePath, "/" + Owner + "/" + Repository +
                    "/releases/download/" + release.Tag.Trim() + "/AppShelf.exe", StringComparison.Ordinal) ||
                !String.IsNullOrEmpty(download.Query) || !String.IsNullOrEmpty(download.Fragment))
                throw new InvalidDataException(LocalizeText("GitHub вернул неожиданный адрес EXE.", "GitHub returned an unexpected EXE address."));

            return new Release
            {
                Version = version,
                VersionText = versionText,
                IsBeta = release.Prerelease,
                Notes = String.IsNullOrWhiteSpace(release.Body)
                    ? LocalizeText("Описание отсутствует.", "No description provided.") : release.Body,
                DownloadUrl = asset.DownloadUrl,
                Sha256 = hash,
                Size = asset.Size
            };
        }

        internal static string ExtractSha256(string digest)
        {
            if (String.IsNullOrWhiteSpace(digest) ||
                !Regex.IsMatch(digest, @"\Asha256:[0-9a-fA-F]{64}\z"))
                return null;
            return digest.Substring(7).ToLowerInvariant();
        }

        private static string FileHash(string file)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream input = File.OpenRead(file))
            {
                byte[] value = sha.ComputeHash(input);
                return BitConverter.ToString(value).Replace("-", "").ToLowerInvariant();
            }
        }


        // Independent plugin releases use numeric package versions, with the
        // GitHub prerelease flag as an explicit publication channel.
        internal sealed class PluginRelease
        {
            internal string Repository, Version, Tag, Asset, DownloadUrl, Sha256, Notes;
            internal long Size;
            internal bool Preview;
        }

        private const long MaxPluginDownload = 128L * 1024 * 1024;
        internal static bool ValidPluginRepository(string repository)
        {
            return repository != null && Regex.IsMatch(repository,
                @"\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9_][A-Za-z0-9_.-]{0,99}\z",
                RegexOptions.CultureInvariant) && !repository.EndsWith(".", StringComparison.Ordinal);
        }

        private static string PluginVersion(string tag)
        {
            if (tag == null) return null;
            string version = tag.StartsWith("v", StringComparison.Ordinal) ? tag.Substring(1) : tag;
            return Regex.IsMatch(version, @"\A(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})\z",
                RegexOptions.CultureInvariant) ? version : null;
        }

        private static bool ValidPluginAsset(string asset)
        {
            return asset != null && Regex.IsMatch(asset, @"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,119}\.asplugin\z",
                RegexOptions.CultureInvariant);
        }

        private static bool ValidPluginDownload(string url, string repository, string tag, string asset)
        {
            Uri uri;
            return ValidPluginRepository(repository) && PluginVersion(tag) != null && ValidPluginAsset(asset) &&
                Uri.TryCreate(url, UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeHttps &&
                uri.IsDefaultPort && String.IsNullOrEmpty(uri.UserInfo) && String.IsNullOrEmpty(uri.Query) &&
                String.IsNullOrEmpty(uri.Fragment) && String.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) &&
                String.Equals(uri.AbsolutePath, "/" + repository + "/releases/download/" + tag + "/" + asset, StringComparison.Ordinal);
        }

        private static PluginRelease[] SelectPluginReleases(List<GithubRelease> entries, string repository, string installed, bool includeInstalled = false)
        {
            if (!ValidPluginRepository(repository) || PluginVersion(installed) != installed || installed == null)
                throw new InvalidDataException(LocalizeText("Некорректный источник или установленная версия плагина.", "Invalid plugin update source or installed version."));
            if (entries == null) throw new InvalidDataException(LocalizeText("Некорректный список релизов.", "Invalid release list."));
            PluginRelease stable = null, preview = null, current = null;
            foreach (GithubRelease entry in entries)
            {
                if (entry == null || entry.Draft) continue;
                string version = PluginVersion(entry.Tag);
                if (version == null || new Version(version).CompareTo(new Version(installed)) < (includeInstalled ? 0 : 1)) continue;
                GithubAsset selected = null;
                int count = 0;
                if (entry.Assets != null)
                    foreach (GithubAsset asset in entry.Assets)
                        if (asset != null && ValidPluginAsset(asset.Name)) { selected = asset; count++; }
                if (count != 1 || selected.Size <= 0 || selected.Size > MaxPluginDownload ||
                    !ValidPluginDownload(selected.DownloadUrl, repository, entry.Tag, selected.Name)) continue;
                string hash = ExtractSha256(selected.Digest);
                if (hash == null) continue;
                PluginRelease release = new PluginRelease { Repository = repository, Version = version,
                    Tag = entry.Tag, Asset = selected.Name, DownloadUrl = selected.DownloadUrl, Sha256 = hash,
                    Size = selected.Size, Preview = entry.Prerelease,
                    Notes = String.IsNullOrWhiteSpace(entry.Body) ? LocalizeText("Описание отсутствует.", "No description provided.") : entry.Body };
                if (version == installed) { current = release; continue; }
                PluginRelease previous = entry.Prerelease ? preview : stable;
                if (previous != null && new Version(previous.Version).CompareTo(new Version(version)) >= 0) continue;
                if (entry.Prerelease) preview = release; else stable = release;
            }
            List<PluginRelease> result = new List<PluginRelease>();
            if (stable != null) result.Add(stable);
            if (preview != null && (stable == null || new Version(preview.Version).CompareTo(new Version(stable.Version)) > 0)) result.Add(preview);
            if (current != null) result.Add(current);
            return result.ToArray();
        }

        internal static PluginRelease[] SelectPluginReleasesFromJson(string json, string repository, string installed)
        {
            using (MemoryStream input = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return SelectPluginReleases((List<GithubRelease>)new DataContractJsonSerializer(typeof(List<GithubRelease>)).ReadObject(input), repository, installed);
        }

        private static string ReadPluginFeed(string repository)
        {
            if (UsesPublicFeed(repository)) return ReadPublicFeed(repository);
            List<GithubRelease> all = new List<GithubRelease>();
            bool complete = false;
            for (int page = 1; page <= 5; page++)
            {
                List<GithubRelease> part = ReadGithub<List<GithubRelease>>("https://api.github.com/repos/" +
                    repository + "/releases?per_page=100&page=" + page, false);
                if (part == null) throw new InvalidDataException(LocalizeText("Некорректный список релизов.", "Invalid release list."));
                all.AddRange(part);
                if (part.Count < 100) { complete = true; break; }
            }
            if (!complete) throw new InvalidDataException(LocalizeText("Слишком много релизов. Установите пакет вручную.", "Too many releases. Install the package manually."));
            using (MemoryStream buffer = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(List<GithubRelease>)).WriteObject(buffer, all);
                return Encoding.UTF8.GetString(buffer.ToArray());
            }
        }

        // Cache feeds, not installed-version-specific choices. All repositories
        // and the core share the existing persisted rate-limit cooldown.
        internal static PluginRelease[] CheckPluginReleasesWithCache(string repository, string installed,
            string root, Func<string, string> fetch, DateTime now)
        {
            if (!ValidPluginRepository(repository) || installed == null || PluginVersion(installed) != installed)
                throw new InvalidDataException(LocalizeText("Некорректный источник или установленная версия плагина.", "Invalid plugin update source or installed version."));
            lock (CacheGate)
            {
                string cooldown = Path.Combine(root, "cooldown.json");
                DateTime? retry = CacheTime(LoadCache(cooldown));
                if (retry.HasValue && retry.Value > now) throw new GithubRateLimitException(retry.Value);
                // Owner cannot contain underscores, so the separator is unambiguous.
                string path = Path.Combine(root, "plugin-" + repository.Replace("/", "__") + ".json");
                CachedFeed saved = LoadCache(path);
                DateTime? checkedUtc = CacheTime(saved);
                if (checkedUtc.HasValue && checkedUtc.Value <= now &&
                    now - checkedUtc.Value < TimeSpan.FromSeconds(60))
                {
                    try { return SelectPluginReleasesFromJson(saved.Json, repository, installed); }
                    catch (Exception error) { ConfigStore.Log(error); }
                }
                try
                {
                    string json = fetch(repository);
                    PluginRelease[] releases = SelectPluginReleasesFromJson(json, repository, installed);
                    SaveCache(path, new CachedFeed { CheckedUtcTicks = now.Ticks, Json = json });
                    return releases;
                }
                catch (GithubRateLimitException error)
                {
                    SaveCache(cooldown, new CachedFeed { CheckedUtcTicks = error.RetryUtc.Ticks });
                    throw;
                }
            }
        }

        internal static PluginRelease[] CheckPluginReleases(string repository, string installed)
        {
            return CheckPluginReleasesWithCache(repository, installed, SourceCacheRoot(CacheRoot, repository), ReadPluginFeed, DateTime.UtcNow);
        }

        internal sealed class PluginCheckResult
        {
            internal PluginRelease[] Releases;
            internal DateTime? CheckedUtc, RetryUtc;
            internal bool FromCache;
            internal string Error;
        }

        internal static PluginRelease[] SelectManualPluginFeed(string json, string repository, string installed)
        {
            using (MemoryStream input = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return SelectPluginReleases((List<GithubRelease>)new DataContractJsonSerializer(typeof(List<GithubRelease>)).ReadObject(input), repository, installed, true);
        }

        internal static PluginCheckResult CheckPluginManuallyWithCache(string repository, string installed, string root, Func<string, string> fetch, DateTime now)
        {
            if (!ValidPluginRepository(repository) || installed == null || PluginVersion(installed) != installed)
                throw new InvalidDataException(LocalizeText("Некорректный источник или версия плагина.", "Invalid plugin source or version."));
            return SingleFlight("plugin:" + Path.GetFullPath(root) + ":" + repository + ":" + installed, delegate
            {
                lock (CacheGate)
                {
                    string path = Path.Combine(root, "plugin-" + repository.Replace("/", "__") + ".json");
                    CachedFeed saved = LoadCache(path); DateTime? checkedUtc = CacheTime(saved);
                    PluginRelease[] cached = null;
                    if (checkedUtc.HasValue && checkedUtc.Value <= now)
                    {
                        try { cached = SelectManualPluginFeed(saved.Json, repository, installed); }
                        catch (Exception error) { ConfigStore.Log(error); checkedUtc = null; }
                    }
                    else checkedUtc = null;
                    DateTime? retry = CacheTime(LoadCache(Path.Combine(root, "cooldown.json")));
                    if (retry.HasValue && retry.Value > now)
                        return new PluginCheckResult { Releases = cached, CheckedUtc = checkedUtc, RetryUtc = retry, FromCache = cached != null };
                    try
                    {
                        string json = fetch(repository);
                        PluginRelease[] releases = SelectManualPluginFeed(json, repository, installed);
                        SaveCache(path, new CachedFeed { Json = json, CheckedUtcTicks = now.Ticks });
                        return new PluginCheckResult { Releases = releases, CheckedUtc = now };
                    }
                    catch (GithubRateLimitException error)
                    {
                        SaveCache(Path.Combine(root, "cooldown.json"), new CachedFeed { CheckedUtcTicks = error.RetryUtc.Ticks });
                        return new PluginCheckResult { Releases = cached, CheckedUtc = checkedUtc, RetryUtc = error.RetryUtc, FromCache = cached != null };
                    }
                    catch (Exception error)
                    {
                        return new PluginCheckResult { Releases = cached, CheckedUtc = checkedUtc, FromCache = cached != null, Error = error.Message };
                    }
                }
            });
        }

        internal static PluginCheckResult CheckPluginManually(string repository, string installed)
        {
            return CheckPluginManuallyWithCache(repository, installed, SourceCacheRoot(CacheRoot, repository), ReadPluginFeed, DateTime.UtcNow);
        }

        internal static PluginRelease[] CheckPluginManualReleases(string repository, string installed)
        {
            PluginCheckResult result = CheckPluginManually(repository, installed);
            if (result.RetryUtc.HasValue) throw new GithubRateLimitException(result.RetryUtc.Value);
            if (result.Error != null) throw new IOException(result.Error);
            return result.Releases ?? new PluginRelease[0];
        }

        internal static bool CanInstallCore(string candidate, string installed)
        {
            return CompareReleaseVersions(candidate, installed) >= 0;
        }

        internal static bool CanInstallPlugin(string candidate, string installed)
        {
            if (PluginVersion(candidate) != candidate || PluginVersion(installed) != installed ||
                candidate == null || installed == null) return false;
            return new Version(candidate).CompareTo(new Version(installed)) >= 0;
        }

        internal sealed class AutoTarget
        {
            internal string Id, Name, Repository, Installed;
            internal string Key { get { return "plugin:" + Id + "@" + Repository.ToLowerInvariant(); } }
        }

        internal sealed class UpdateNotice
        {
            internal string Key, Name, Installed, Version;
            internal bool Preview;
            internal string Caption { get { return Name + ": " + Installed + " → " + Version +
                (Preview ? LocalizeText(" (предварительная)", " (pre-release)") : ""); } }
        }

        internal sealed class AutoBatch
        {
            internal readonly List<UpdateNotice> Available = new List<UpdateNotice>();
            internal int Checked, Failed;
            internal DateTime? RetryUtc;
            // Per-source results are transient UI metadata; scheduling and release selection are unchanged.
            internal readonly Dictionary<string, string> CheckedTargets = new Dictionary<string, string>(StringComparer.Ordinal);
            internal readonly HashSet<string> FailedTargets = new HashSet<string>(StringComparer.Ordinal);
            internal void InvalidatePluginResults()
            {
                Available.RemoveAll(delegate(UpdateNotice n) { return n.Key != "core"; });
                var keys = new List<string>(CheckedTargets.Keys);
                foreach (string key in keys) if (key != "core") CheckedTargets.Remove(key);
                FailedTargets.RemoveWhere(delegate(string key) { return key != "core"; });
            }
            internal bool WasChecked(string key, string installed)
            {
                string version;
                return CheckedTargets.TryGetValue(key, out version) && version == installed;
            }
        }

        // No downloads, installation or plugin process operations here. All
        // network boundaries are injectable for deterministic offline tests.
        internal static AutoBatch CollectAutomatic(string installedCore, bool core, bool beta, bool pluginPreview,
            IEnumerable<AutoTarget> targets, Func<bool, CheckResult> checkCore,
            Func<string, string, PluginRelease[]> checkPlugin, CancellationToken cancel)
        {
            AutoBatch batch = new AutoBatch();
            cancel.ThrowIfCancellationRequested();
            if (core)
            {
                try
                {
                    CheckResult result = checkCore(beta);
                    if (result.RetryUtc.HasValue) { batch.RetryUtc = result.RetryUtc; batch.Failed++; batch.FailedTargets.Add("core"); }
                    else if (result.Error != null || result.Releases == null) { batch.Failed++; batch.FailedTargets.Add("core"); }
                    else
                    {
                        batch.Checked++;
                        batch.CheckedTargets["core"] = installedCore;
                        Release newest = null;
                        foreach (Release candidate in result.Releases)
                            if ((!candidate.IsBeta || beta) && CompareReleaseVersions(candidate.VersionText, installedCore) > 0 &&
                                (newest == null || CompareReleaseVersions(candidate.VersionText, newest.VersionText) > 0))
                                newest = candidate;
                        if (newest != null) batch.Available.Add(new UpdateNotice { Key = "core", Name = "AppShelf",
                            Installed = installedCore, Version = newest.VersionText, Preview = newest.IsBeta });
                    }
                }
                catch (GithubRateLimitException error) { batch.RetryUtc = error.RetryUtc; batch.Failed++; batch.FailedTargets.Add("core"); }
                catch (Exception error) { ConfigStore.Log(error); batch.Failed++; batch.FailedTargets.Add("core"); }
            }
            // Check public sources before third-party REST sources. A rate limit at
            // one public repository does not suppress checks of the others.
            List<AutoTarget> ordered = new List<AutoTarget>();
            List<AutoTarget> rest = new List<AutoTarget>();
            foreach (AutoTarget target in targets)
                if (target != null && UsesPublicFeed(target.Repository)) ordered.Add(target);
                else rest.Add(target);
            ordered.AddRange(rest);
            foreach (AutoTarget target in ordered)
            {
                cancel.ThrowIfCancellationRequested();
                if (target == null || !ValidPluginRepository(target.Repository)) continue;
                try
                {
                    PluginRelease newest = null;
                    foreach (PluginRelease candidate in checkPlugin(target.Repository, target.Installed))
                        if ((!candidate.Preview || pluginPreview) && new Version(candidate.Version) > new Version(target.Installed) &&
                            (newest == null || new Version(candidate.Version) > new Version(newest.Version)))
                            newest = candidate;
                    batch.Checked++;
                    batch.CheckedTargets[target.Key] = target.Installed;
                    if (newest != null) batch.Available.Add(new UpdateNotice { Key = target.Key, Name = target.Name,
                        Installed = target.Installed, Version = newest.Version, Preview = newest.Preview });
                }
                catch (GithubRateLimitException error)
                {
                    if (!batch.RetryUtc.HasValue || error.RetryUtc > batch.RetryUtc.Value) batch.RetryUtc = error.RetryUtc;
                    batch.Failed++;
                    batch.FailedTargets.Add(target.Key);
                    if (!UsesPublicFeed(target.Repository)) break;
                }
                catch (Exception error) { ConfigStore.Log(error); batch.Failed++; batch.FailedTargets.Add(target.Key); }
            }
            cancel.ThrowIfCancellationRequested();
            return batch;
        }

        [DataContract]
        internal sealed class AutoState
        {
            [DataMember] internal long AnchorTicks, LastAttemptTicks, LastSuccessTicks, RetryTicks, SnoozeTicks;
            [DataMember] internal Dictionary<string, string> Seen = new Dictionary<string, string>(StringComparer.Ordinal);
            // null means no successful online observation yet. Keep the union
            // of known IDs, including entries removed and later restored.
            [DataMember(EmitDefaultValue = false)] internal List<string> KnownCatalogIds;

            internal List<CatalogEntry> ObserveCatalog(CatalogResult result)
            {
                List<CatalogEntry> added = new List<CatalogEntry>();
                if (result == null || result.FromCache || result.Bundled ||
                    !result.CheckedUtc.HasValue || !String.IsNullOrEmpty(result.Error)) return added;
                ValidateCatalog(new CatalogDocument { Schema = 1, Plugins = result.Entries });
                bool first = KnownCatalogIds == null;
                HashSet<string> known = new HashSet<string>(KnownCatalogIds ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
                List<string> next = new List<string>(KnownCatalogIds ?? new List<string>());
                foreach (CatalogEntry entry in result.Entries)
                    if (known.Add(entry.Id))
                    {
                        next.Add(entry.Id);
                        if (!first && entry.Compatible) added.Add(entry);
                    }
                if (next.Count > 4096) throw new InvalidDataException("Known catalog ID limit exceeded.");
                KnownCatalogIds = next;
                return added;
            }

            internal static DateTime? Time(long ticks)
            {
                return ticks > 0 && ticks <= DateTime.MaxValue.Ticks ? (DateTime?)new DateTime(ticks, DateTimeKind.Utc) : null;
            }

            internal static int Interval(int hours)
            {
                return hours == 1 || hours == 3 || hours == 6 || hours == 12 ? hours : 24;
            }

            internal void EnsureAnchor(DateTime now)
            {
                if (!Time(AnchorTicks).HasValue || AnchorTicks > now.Ticks) AnchorTicks = now.Ticks;
            }

            internal bool Due(DateTime now, int hours, bool startup, bool first, bool notify)
            {
                DateTime? retry = Time(RetryTicks);
                if (retry.HasValue && retry.Value > now) return false;
                DateTime? attempted = Time(LastAttemptTicks);
                DateTime baseline = attempted.HasValue && attempted.Value <= now ? attempted.Value :
                    (Time(AnchorTicks) ?? now);
                if (retry.HasValue) return true;
                if (notify && SnoozeTicks > 0 && SnoozeTicks <= now.Ticks && LastAttemptTicks < SnoozeTicks) return true;
                if (first && startup && (!attempted.HasValue || attempted.Value > now ||
                    now - attempted.Value >= TimeSpan.FromMinutes(5))) return true;
                return now - baseline >= TimeSpan.FromHours(Interval(hours));
            }

            internal void Complete(AutoBatch batch, DateTime now)
            {
                if (batch.Failed == 0)
                {
                    LastSuccessTicks = now.Ticks;
                    RetryTicks = 0;
                    if (SnoozeTicks > 0 && SnoozeTicks <= now.Ticks && batch.Available.Count == 0) SnoozeTicks = 0;
                }
                else
                {
                    DateTime retry = now.AddMinutes(30);
                    if (batch.RetryUtc.HasValue && batch.RetryUtc.Value > retry) retry = batch.RetryUtc.Value;
                    RetryTicks = retry.Ticks;
                }
            }

            private static string SeenKey(UpdateNotice item)
            {
                // Each channel remembers its own highest announced release.
                // A newly available stable version must not be hidden by a
                // numerically newer preview that was previously announced.
                return item.Key + (item.Preview ? "|preview" : "|stable");
            }

            private bool IsNew(UpdateNotice item)
            {
                string old;
                if (Seen == null || !Seen.TryGetValue(SeenKey(item), out old)) return true;
                if (item.Key == "core")
                {
                    try { return CompareReleaseVersions(item.Version, old) > 0; }
                    catch (InvalidDataException) { return true; }
                }
                // Plugin manifests allow numeric components above the core
                // assembly's 65534 limit.
                Version previous, next;
                return !Version.TryParse(old, out previous) || !Version.TryParse(item.Version, out next) || next > previous;
            }

            internal List<UpdateNotice> Pending(AutoBatch batch, DateTime now)
            {
                List<UpdateNotice> result = new List<UpdateNotice>();
                if (SnoozeTicks > now.Ticks) return result;
                bool repeat = SnoozeTicks > 0;
                foreach (UpdateNotice item in batch.Available)
                    if (repeat || IsNew(item)) result.Add(item);
                return result;
            }

            internal void MarkNotified(IEnumerable<UpdateNotice> notices)
            {
                if (Seen == null) Seen = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (UpdateNotice notice in notices)
                    if (IsNew(notice)) Seen[SeenKey(notice)] = notice.Version;
                SnoozeTicks = 0;
            }

            internal void Snooze(DateTime now) { SnoozeTicks = now.AddHours(6).Ticks; }
        }

        internal static AutoState LoadAutoState(string path)
        {
            CachedFeed saved = LoadCache(path);
            if (saved != null && !String.IsNullOrEmpty(saved.Json))
                try
                {
                    using (MemoryStream input = new MemoryStream(Encoding.UTF8.GetBytes(saved.Json)))
                    {
                        AutoState state = (AutoState)new DataContractJsonSerializer(typeof(AutoState)).ReadObject(input);
                        if (state != null)
                        {
                            if (state.Seen == null) state.Seen = new Dictionary<string, string>(StringComparer.Ordinal);
                            return state;
                        }
                    }
                }
                catch (Exception error) { ConfigStore.Log(error); }
            return new AutoState();
        }

        internal static void SaveAutoState(string path, AutoState state, bool strict = false)
        {
            using (MemoryStream output = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(AutoState)).WriteObject(output, state);
                SaveCache(path, new CachedFeed { CheckedUtcTicks = state.LastAttemptTicks,
                    Json = Encoding.UTF8.GetString(output.ToArray()) }, strict);
            }
        }

        internal static void DownloadPluginRelease(PluginRelease release, string path)
        {
            DownloadOnce("plugin:" + (release == null ? "" : release.DownloadUrl), delegate
            {
                DownloadPluginCore(release, path); return true;
            });
        }

        private static void DownloadPluginCore(PluginRelease release, string path)
        {
            if (release == null || !ValidPluginDownload(release.DownloadUrl, release.Repository, release.Tag, release.Asset) ||
                release.Version != PluginVersion(release.Tag) || release.Size <= 0 || release.Size > MaxPluginDownload ||
                ExtractSha256("sha256:" + release.Sha256) == null)
                throw new InvalidDataException(LocalizeText("Нет проверенных данных релиза плагина.", "No verified plugin release data."));
            Uri address = new Uri(release.DownloadUrl);
            bool created = false, success = false;
            try
            {
                for (int hop = 0; hop <= 5; hop++)
                {
                    HttpWebRequest request = (HttpWebRequest)WebRequest.Create(address);
                    request.UserAgent = "AppShelf-plugin-update";
                    request.Timeout = 25000; request.ReadWriteTimeout = 25000; request.AllowAutoRedirect = false;
                    using (HttpWebResponse response = AssetResponse(request))
                    {
                        int status = (int)response.StatusCode;
                        if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308)
                        {
                            Uri next;
                            if (!Uri.TryCreate(address, response.Headers["Location"], out next) ||
                                next.Scheme != Uri.UriSchemeHttps || !next.IsDefaultPort ||
                                !String.IsNullOrEmpty(next.UserInfo) ||
                                !(next.Host == "release-assets.githubusercontent.com" || next.Host == "objects.githubusercontent.com" ||
                                  next.Host == "github-releases.githubusercontent.com"))
                                throw new InvalidDataException(LocalizeText("Недоверенный адрес загрузки пакета.", "Untrusted package download address."));
                            address = next; continue;
                        }
                        if (status != 200 || (response.ContentLength >= 0 && response.ContentLength != release.Size))
                            throw new InvalidDataException(LocalizeText("Размер или ответ сервера не соответствует релизу.", "Server response or file size does not match the release."));
                        using (Stream input = response.GetResponseStream())
                        using (FileStream output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            created = true;
                            byte[] buffer = new byte[65536]; long received = 0; int count;
                            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                received += count;
                                if (received > release.Size) throw new InvalidDataException(LocalizeText("Пакет больше заявленного размера.", "Package exceeds its declared size."));
                                output.Write(buffer, 0, count);
                            }
                            output.Flush(true);
                            if (received != release.Size) throw new InvalidDataException(LocalizeText("Пакет загружен не полностью.", "Package download is incomplete."));
                        }
                        if (!String.Equals(FileHash(path), release.Sha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException(LocalizeText("SHA-256 пакета не совпадает.", "Package SHA-256 does not match."));
                        success = true; return;
                    }
                }
                throw new InvalidDataException(LocalizeText("Слишком много перенаправлений загрузки.", "Too many download redirects."));
            }
            finally
            {
                if (created && !success) try { File.Delete(path); } catch (Exception error) { ConfigStore.Log(error); }
            }
        }

        internal static PreparedUpdate Download(Release release, Action<long, long> progress)
        {
            return DownloadOnce("core:" + (release == null ? "" : release.DownloadUrl), delegate { return DownloadCore(release, progress); });
        }

        internal static void SavePreparedUpdate(PreparedUpdate update, string path)
        {
            if (update == null) throw new ArgumentNullException("update");
            SaveVerifiedFile(update.Payload, update.Sha256, path);
        }

        internal static void SaveVerifiedFile(string source, string expectedHash, string path)
        {
            if (ExtractSha256("sha256:" + expectedHash) == null || !String.Equals(FileHash(source), expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(LocalizeText("Файл обновления изменён.", "Update file changed."));
            bool created = false, success = false;
            try
            {
                using (FileStream input = File.OpenRead(source))
                using (FileStream output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true; input.CopyTo(output); output.Flush(true);
                }
                if (!String.Equals(FileHash(path), expectedHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(LocalizeText("SHA-256 сохранённого EXE не совпадает.", "Saved EXE SHA-256 mismatch."));
                success = true;
            }
            finally { if (created && !success) try { File.Delete(path); } catch (Exception error) { ConfigStore.Log(error); } }
        }

        private static PreparedUpdate DownloadCore(Release release, Action<long, long> progress)
        {
            if (release == null || release.Size < 10000 ||
                release.Size > MaximumDownloadBytes ||
                ExtractSha256("sha256:" + release.Sha256) == null)
                throw new InvalidOperationException(LocalizeText("Нет проверенных данных о релизе.", "No verified release data."));

            Directory.CreateDirectory(StagingRoot);
            string folder = Path.Combine(StagingRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string temporary = Path.Combine(folder, "AppShelf.exe.part");
            string payload = Path.Combine(folder, "AppShelf.exe");
            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(release.DownloadUrl);
                request.UserAgent = "AppShelf-update-download";
                request.Timeout = 25000;
                request.ReadWriteTimeout = 25000;
                request.AllowAutoRedirect = true;
                using (HttpWebResponse response = AssetResponse(request))
                using (Stream source = response.GetResponseStream())
                using (FileStream output = new FileStream(temporary,
                    FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (response.ResponseUri == null ||
                        response.ResponseUri.Scheme != Uri.UriSchemeHttps)
                        throw new InvalidDataException(LocalizeText("Небезопасная ссылка на файл обновления.", "Unsafe update file link."));
                    if (response.ContentLength > release.Size)
                        throw new InvalidDataException(LocalizeText("Размер EXE отличается от данных релиза.", "EXE size differs from release metadata."));
                    long received = 0;
                    byte[] bytes = new byte[65536];
                    int count;
                    while ((count = source.Read(bytes, 0, bytes.Length)) > 0)
                    {
                        received += count;
                        if (received > release.Size || received > MaximumDownloadBytes)
                            throw new InvalidDataException(LocalizeText("Файл обновления больше заявленного.", "Update file exceeds its declared size."));
                        output.Write(bytes, 0, count);
                        if (progress != null) progress(received, release.Size);
                    }
                    output.Flush(true);
                    if (received != release.Size)
                        throw new InvalidDataException(LocalizeText("Файл обновления загружен не полностью.", "Update file download is incomplete."));
                }
                if (!String.Equals(FileHash(temporary), release.Sha256,
                    StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(LocalizeText("SHA-256 файла обновления не совпадает.", "Update file SHA-256 does not match."));

                // The standard AppShelf release is a .NET Framework executable.
                // Reject unrelated programs even if they are named AppShelf.exe.
                AssemblyName identity = AssemblyName.GetAssemblyName(temporary);
                if (!String.Equals(identity.Name, "AppShelf",
                    StringComparison.OrdinalIgnoreCase) ||
                    !new Version(identity.Version.Major, identity.Version.Minor,
                        identity.Version.Build).Equals(release.Version) ||
                    !String.Equals(FileVersionInfo.GetVersionInfo(temporary).ProductVersion,
                        release.VersionText, StringComparison.Ordinal))
                    throw new InvalidDataException(
                        LocalizeText("Файл обновления не соответствует версии AppShelf.", "Update file does not match the AppShelf version."));
                File.Move(temporary, payload);
                return new PreparedUpdate
                {
                    Directory = folder,
                    Payload = payload,
                    Sha256 = release.Sha256,
                    Version = release.VersionText
                };
            }
            catch
            {
                try { Directory.Delete(folder, true); }
                catch (Exception error) { ConfigStore.Log(error); }
                throw;
            }
        }

        private static string Quote(string argument)
        {
            if (argument.IndexOf('"') >= 0)
                throw new InvalidOperationException(LocalizeText("Недопустимый путь обновления.", "Invalid update path."));
            return "\"" + argument + "\"";
        }

        internal static void ValidateInstalledTarget(string target, string expectedHash)
        {
            if (!String.Equals(Path.GetExtension(target), ".exe", StringComparison.OrdinalIgnoreCase) ||
                WithinStaging(target) || !File.Exists(target) ||
                !String.Equals(AssemblyName.GetAssemblyName(target).Name, "AppShelf",
                    StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(FileHash(target), expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(LocalizeText("Исходный EXE не соответствует запущенному AppShelf.", "Original EXE does not match the running AppShelf."));
        }

        internal static bool CanSelfUpdate { get { return !AppProfile.IsCustomDataDirectory; } }

        internal static void StartInstaller(PreparedUpdate update)
        {
            if (!CanSelfUpdate)
                throw new InvalidOperationException(LocalizeText(
                    "Установка обновлений отключена в изолированном тестовом профиле.",
                    "Update installation is disabled in the isolated test profile."));
            if (update == null) throw new ArgumentNullException("update");
            string target = Path.GetFullPath(Process.GetCurrentProcess().MainModule.FileName);
            ValidateInstalledTarget(target, FileHash(typeof(AppUpdate).Assembly.Location));
            if (!String.Equals(FileHash(update.Payload), update.Sha256,
                StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(LocalizeText("Файл обновления был изменён после загрузки.", "Update file was modified after download."));

            string helper = Path.Combine(update.Directory, "AppShelfUpdater.exe");
            File.Copy(target, helper, false);
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = helper,
                UseShellExecute = false,
                WorkingDirectory = update.Directory,
                Arguments = "--apply-update " +
                    Process.GetCurrentProcess().Id + " " + Quote(target) + " " +
                    Quote(update.Payload) + " " + update.Sha256
            };
            Process.Start(psi);
        }

        internal static void Discard(PreparedUpdate update)
        {
            if (update == null || String.IsNullOrWhiteSpace(update.Directory)) return;
            try
            {
                string folder = Path.GetFullPath(update.Directory);
                if (!WithinStaging(folder) ||
                    !String.Equals(Path.GetDirectoryName(folder),
                        Path.GetFullPath(StagingRoot).TrimEnd('\\', '/'),
                        StringComparison.OrdinalIgnoreCase))
                    return;
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
            catch (Exception error) { ConfigStore.Log(error); }
        }

        private static bool WithinStaging(string path)
        {
            string prefix = Path.GetFullPath(StagingRoot).TrimEnd(
                Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(prefix,
                StringComparison.OrdinalIgnoreCase);
        }

        // This mode runs in the copied *old* EXE, outside the application's
        // single-instance mutex, after the main application exits.
        internal static void Apply(string[] args)
        {
            if (!CanSelfUpdate)
                throw new InvalidOperationException(LocalizeText(
                    "Установка обновлений отключена в изолированном тестовом профиле.",
                    "Update installation is disabled in the isolated test profile."));
            if (args == null || args.Length != 5 || args[0] != "--apply-update")
                throw new InvalidOperationException(LocalizeText("Неверные параметры установщика.", "Invalid installer arguments."));
            int parentId;
            if (!Int32.TryParse(args[1], out parentId) || parentId <= 0)
                throw new InvalidOperationException(LocalizeText("Неверный идентификатор процесса.", "Invalid process ID."));
            string target = Path.GetFullPath(args[2]);
            string payload = Path.GetFullPath(args[3]);
            string expectedHash = args[4];
            if (!WithinStaging(payload) || !WithinStaging(
                    Process.GetCurrentProcess().MainModule.FileName) ||
                !String.Equals(Path.GetExtension(target), ".exe",
                    StringComparison.OrdinalIgnoreCase) || WithinStaging(target) ||
                !String.Equals(Path.GetFileName(payload), "AppShelf.exe",
                    StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Path.GetDirectoryName(payload),
                    Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName),
                    StringComparison.OrdinalIgnoreCase) ||
                ExtractSha256("sha256:" + expectedHash) == null ||
                !File.Exists(target) || !File.Exists(payload))
                throw new InvalidOperationException(LocalizeText("Некорректные пути или хеш обновления.", "Invalid update paths or hash."));

            try
            {
                using (Process previous = Process.GetProcessById(parentId))
                {
                    string parentPath = null;
                    try
                    {
                        if (!previous.HasExited)
                            parentPath = Path.GetFullPath(previous.MainModule.FileName);
                    }
                    catch (InvalidOperationException) { if (!previous.HasExited) throw; }
                    catch (System.ComponentModel.Win32Exception) { if (!previous.HasExited) throw; }
                    if (parentPath != null && !String.Equals(parentPath, target,
                        StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(LocalizeText("Установщик запущен не для исходного процесса AppShelf.", "Installer was not started for the original AppShelf process."));
                    if (!previous.WaitForExit(60000))
                        throw new IOException(LocalizeText("AppShelf не закрылся за 60 секунд.", "AppShelf did not close within 60 seconds."));
                }
            }
            catch (ArgumentException) { } // The old process already exited.

            if (!String.Equals(FileHash(payload), expectedHash,
                StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(LocalizeText("Проверка SHA-256 перед установкой не пройдена.", "SHA-256 verification before installation failed."));

            string candidate = target + ".update-" + Guid.NewGuid().ToString("N") + ".tmp";
            // The old EXE is already backed up under the user-selected root.
            // The running helper in staging is also an emergency local rollback source.
            // Do not leave .previous beside the application after every update.
            string backup = Process.GetCurrentProcess().MainModule.FileName;
            ValidateInstalledTarget(target, FileHash(backup));
            bool replaced = false;
            try
            {
                // Temp copy and destination live on the same volume for File.Replace.
                File.Copy(payload, candidate, false);
                if (!String.Equals(FileHash(candidate), expectedHash,
                    StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(LocalizeText("Файл изменился во время копирования.", "File changed during copying."));
                File.Replace(candidate, target, null, true);
                replaced = true;
                Process.Start(new ProcessStartInfo
                {
                    FileName = target,
                    WorkingDirectory = Path.GetDirectoryName(target),
                    UseShellExecute = true
                });
                // Persistent data and old EXE are stored together in BeforeUpdate.
            }
            catch
            {
                if (!replaced)
                {
                    // On permissions/IO failure the original EXE is still intact.
                    // Restart it so the user is not left with a closed application.
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = target,
                            WorkingDirectory = Path.GetDirectoryName(target),
                            UseShellExecute = true
                        });
                    }
                    catch (Exception error) { ConfigStore.Log(error); }
                }
                if (replaced && File.Exists(backup))
                {
                    string rollback = target + ".rollback-" +
                        Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.Copy(backup, rollback, false);
                        File.Replace(rollback, target, null, true);
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = target,
                            WorkingDirectory = Path.GetDirectoryName(target),
                            UseShellExecute = true
                        });
                    }
                    catch (Exception error) { ConfigStore.Log(error); }
                    finally
                    {
                        try { if (File.Exists(rollback)) File.Delete(rollback); }
                        catch { }
                    }
                }
                throw;
            }
            finally
            {
                try { if (File.Exists(candidate)) File.Delete(candidate); }
                catch { }
            }
        }
    }
}
