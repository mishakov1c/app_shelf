# Offline regression for the stable/beta release contract. Windows PowerShell 5.1 -STA.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use Windows PowerShell 5.1 -STA.' }
$root = Split-Path $PSScriptRoot -Parent
$provider = New-Object Microsoft.CSharp.CSharpCodeProvider
try {
    $source = [IO.File]::ReadAllText((Join-Path $root 'AppUpdate.cs'))
    $source = $source.Replace('using System.Windows;', '')
    $previousTestExe = $env:APPSHELF_UPDATE_TEST_EXE
    $env:APPSHELF_UPDATE_TEST_EXE = Join-Path $root 'AppShelf.exe'
    $harness = @'
using System;
using System.IO;
using System.Text;
using System.Runtime.Serialization.Json;

namespace AppShelf
{
    internal static class AppProfile { internal static bool IsCustomDataDirectory { get { return false; } } }
    internal static class ConfigStore {
        internal static string LocalDataDirectory { get { return Path.Combine(Path.GetTempPath(), "AppShelf"); } }
        internal static void Log(Exception error) { }
    }
    public static class BetaChannelTests
    {
        private static int count;
        private static void Assert(bool condition, string name)
        {
            if (!condition) throw new Exception(name);
            count++;
        }

        private static string Entry(string tag, bool beta, bool draft, string digest = null)
        {
            return "{\"tag_name\":\"" + tag + "\",\"prerelease\":" +
                (beta ? "true" : "false") + ",\"draft\":" +
                (draft ? "true" : "false") + ",\"assets\":[{\"name\":\"AppShelf.exe\",\"size\":20000," +
                "\"digest\":\"" + (digest ?? ("sha256:" + new string('a', 64))) + "\"," +
                "\"browser_download_url\":\"https://github.com/mishakov1c/app_shelf/releases/download/" +
                tag + "/AppShelf.exe\"}]}";
        }

        private static AppUpdate.Release Select(bool include, params string[] entries)
        {
            return AppUpdate.SelectReleaseFromJson("[" + String.Join(",", entries) + "]", include);
        }

        private static void Reject(Action action, string name)
        {
            try { action(); }
            catch (InvalidDataException) { count++; return; }
            throw new Exception(name);
        }


        private static string PluginEntry(string tag, bool preview, string repository, string hash)
        {
            return "{\"tag_name\":\"" + tag + "\",\"prerelease\":" + (preview ? "true" : "false") +
                ",\"assets\":[{\"name\":\"Sample.asplugin\",\"size\":100,\"digest\":\"" + hash +
                "\",\"browser_download_url\":\"https://github.com/" + repository + "/releases/download/" + tag + "/Sample.asplugin\"}]}";
        }

        private static void PublicFeedChecks()
        {
            const string core = "mishakov1c/app_shelf", clip = "mishakov1c/app_shelf_clipboard", net = "mishakov1c/app_shelf_network", myday = "mishakov1c/app_shelf_myday";
            string entries = "[" + Entry("2.25.0", false, false) + "," + Entry("2.26.0-beta.1", true, false) + "]";
            string manifest = "{\"schema\":1,\"repository\":\"" + core + "\",\"releases\":" + entries + "}";
            Assert(AppUpdate.PublicFeedAddress(core) == "https://raw.githubusercontent.com/" + core + "/update-feed/releases.json", "official static URL");
            Assert(AppUpdate.UsesPublicFeed(clip) && AppUpdate.UsesPublicFeed(net) && AppUpdate.UsesPublicFeed(myday) && !AppUpdate.UsesPublicFeed("example/plugin") && !AppUpdate.UsesPublicFeed("mishakov1c/app_shelf_myday-other"), "exact official allowlist");
            Reject(delegate { AppUpdate.PublicFeedAddress("example/plugin"); }, "no untrusted public URL");
            string parsed = AppUpdate.ValidatePublicFeedJson(manifest, core);
            Assert(AppUpdate.SelectAvailableFromJson(parsed, true)[0].VersionText == "2.26.0-beta.1", "manifest preview selection");
            Assert(AppUpdate.SelectAvailableFromJson(parsed, false)[0].VersionText == "2.25.0", "manifest stable selection");
            Reject(delegate { AppUpdate.ValidatePublicFeedJson(manifest, clip); }, "wrong repository");
            Reject(delegate { AppUpdate.ValidatePublicFeedJson(manifest.Replace("\"schema\":1", "\"schema\":2"), core); }, "unknown schema");
            Reject(delegate { AppUpdate.ValidatePublicFeedJson(manifest.Replace("\"draft\":false", "\"draft\":true"), core); }, "draft in manifest");
            Reject(delegate { AppUpdate.ValidatePublicFeedJson(manifest.Replace("2.26.0-beta.1", "2.25.0"), core); }, "duplicate tags");
            string root = Path.Combine(Path.GetTempPath(), "AppShelf-PublicFeed-" + Guid.NewGuid().ToString("N"));
            DateTime now = DateTime.UtcNow;
            try
            {
                AppUpdate.CheckWithCache(false, root, delegate(bool b) { throw new AppUpdate.GithubRateLimitException(now.AddHours(1)); }, now);
                int calls = 0;
                var coreRoot = AppUpdate.SourceCacheRoot(root, core);
                var result = AppUpdate.CheckWithCache(true, coreRoot, delegate(bool b) { calls++; return parsed; }, now);
                Assert(calls == 1 && !result.RetryUtc.HasValue && !result.FromCache, "API cooldown does not block official core");
                Assert(AppUpdate.SourceCacheRoot(root, clip) != coreRoot && AppUpdate.SourceCacheRoot(root, clip) != AppUpdate.SourceCacheRoot(root, net), "public caches independent");
                Assert(AppUpdate.SourceCacheRoot(root, "example/plugin") == root, "legacy API cache unchanged");
                Assert(AppUpdate.PublicFeedAddress(myday) == "https://raw.githubusercontent.com/" + myday + "/update-feed/releases.json", "MyDay static source URL");
                string mydayRoot = AppUpdate.SourceCacheRoot(root, myday);
                Assert(mydayRoot != root && mydayRoot != coreRoot && mydayRoot != AppUpdate.SourceCacheRoot(root, net) &&
                    mydayRoot != AppUpdate.SourceCacheRoot(root, clip), "MyDay independent cache");
                string mydayEntries = "[" + PluginEntry("v0.1.0", true, myday, "sha256:" + new string('a',64)) + "," +
                    PluginEntry("v0.1.1", true, myday, "sha256:" + new string('b',64)) + "]";
                string mydayManifest = "{\"schema\":1,\"repository\":\"" + myday + "\",\"releases\":" + mydayEntries + "}";
                string mydayParsed = AppUpdate.ValidatePublicFeedJson(mydayManifest, myday);
                var mydayCheck = AppUpdate.CheckPluginManuallyWithCache(myday, "0.1.0", mydayRoot,
                    delegate(string r) { Assert(r == myday, "MyDay repository identity"); return mydayParsed; }, now);
                Assert(!mydayCheck.RetryUtc.HasValue && mydayCheck.Error == null && !mydayCheck.FromCache &&
                    Array.Exists(mydayCheck.Releases, delegate(AppUpdate.PluginRelease r) { return r.Version == "0.1.1" && r.Preview; }),
                    "MyDay update remains available during REST cooldown");
                var mydayAuto = AppUpdate.CheckPluginReleasesWithCache(myday, "0.1.0", mydayRoot,
                    delegate(string r) { return mydayParsed; }, now);
                Assert(mydayAuto.Length == 1 && mydayAuto[0].Version == "0.1.1" && mydayAuto[0].Preview, "MyDay automatic update selection");
                var targets = new[] {
                    new AppUpdate.AutoTarget { Id = "third", Name = "Third", Repository = "example/plugin", Installed = "1.0.0" },
                    new AppUpdate.AutoTarget { Id = "clip", Name = "Clipboard", Repository = clip, Installed = "1.0.0" },
                    new AppUpdate.AutoTarget { Id = "net", Name = "Network", Repository = net, Installed = "1.0.0" }
                };
                var batch = AppUpdate.CollectAutomatic("2.25.0", true, true, true, targets,
                    delegate(bool b) { return new AppUpdate.CheckResult { RetryUtc = now.AddMinutes(1) }; },
                    delegate(string r, string v) {
                        if (r != net) throw new AppUpdate.GithubRateLimitException(now.AddMinutes(2));
                        return AppUpdate.SelectPluginReleasesFromJson("[" + PluginEntry("v1.1.0", true, net, "sha256:" + new string('a',64)) + "]", net, v);
                    }, System.Threading.CancellationToken.None);
                Assert(batch.Checked == 1 && batch.Failed == 3 && batch.Available.Count == 1 && batch.Available[0].Version == "1.1.0", "public failures and REST limit do not block other public feeds");
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        private static void PluginReleaseChecks()
        {
            const string repository = "example/plugin";
            string hash = "sha256:" + new string('a', 64);
            string stable = PluginEntry("v1.1.0", false, repository, hash);
            string preview = PluginEntry("v1.2.0", true, repository, hash);
            string wrong = PluginEntry("v9.0.0", false, "other/repo", hash);
            string unsigned = PluginEntry("v8.0.0", false, repository, "");
            string older = PluginEntry("v0.9.0", false, repository, hash);
            AppUpdate.PluginRelease[] result = AppUpdate.SelectPluginReleasesFromJson("[" +
                String.Join(",", stable, preview, wrong, unsigned, older) + "]", repository, "1.0.0");
            Assert(result.Length == 2 && result[0].Version == "1.1.0" && !result[0].Preview &&
                result[1].Version == "1.2.0" && result[1].Preview, "plugin releases select verified newer versions only");
            Assert(AppUpdate.SelectPluginReleasesFromJson("[" + stable + "]", repository, "1.1.0").Length == 0,
                "plugin equal version offered");
            Reject(delegate { AppUpdate.SelectPluginReleasesFromJson("[]", "example/../evil", "1.0.0"); }, "invalid plugin repository");
        }
        private static void CacheChecks()
        {
            string root = Path.Combine(Path.GetTempPath(), "AppShelf-UpdateCache-" + Guid.NewGuid().ToString("N"));
            DateTime now = new DateTime(2026, 11, 24, 7, 0, 0, DateTimeKind.Utc);
            int calls = 0;
            Func<bool, string> fetch = delegate(bool beta)
            {
                calls++;
                return "[" + Entry("2.23.0", false, false) +
                    (beta ? "," + Entry("2.24.0-beta.1", true, false) : "") + "]";
            };
            try
            {
                AppUpdate.CheckResult first = AppUpdate.CheckWithCache(true, root, fetch, now);
                Assert(calls == 1 && !first.FromCache && first.Releases[0].IsBeta, "fresh beta check");
                AppUpdate.CheckResult again = AppUpdate.CheckWithCache(true, root, fetch, now.AddSeconds(30));
                Assert(calls == 1 && again.FromCache && again.CheckedUtc == now, "cache hit and persisted timestamp");
                AppUpdate.CheckResult stable = AppUpdate.CheckWithCache(false, root, fetch, now.AddSeconds(30));
                Assert(calls == 2 && !stable.Releases[0].IsBeta, "separate stable cache");
                AppUpdate.CheckResult fresh = AppUpdate.CheckWithCache(true, root, fetch, now.AddSeconds(60));
                Assert(calls == 3 && !fresh.FromCache, "cache expires after sixty seconds");
                DateTime blockedUntil = now.AddMinutes(10);
                AppUpdate.CheckResult limited = AppUpdate.CheckWithCache(true, root, delegate(bool beta)
                {
                    calls++;
                    throw new AppUpdate.GithubRateLimitException(blockedUntil);
                }, now.AddMinutes(2));
                Assert(calls == 4 && limited.RetryUtc == blockedUntil &&
                    limited.FromCache && limited.CheckedUtc == now.AddSeconds(60), "rate limit retains old timestamp");
                AppUpdate.CheckResult blocked = AppUpdate.CheckWithCache(false, root, fetch, now.AddMinutes(3));
                Assert(calls == 4 && blocked.RetryUtc == blockedUntil && !blocked.Releases[0].IsBeta,
                    "persisted cooldown applies to both channels");
                AppUpdate.CheckResult recovered = AppUpdate.CheckWithCache(true, root, fetch, blockedUntil);
                Assert(calls == 5 && !recovered.RetryUtc.HasValue, "network resumes at reset");
                File.WriteAllText(Path.Combine(root, "beta.json"), "invalid");
                Assert(!AppUpdate.CheckWithCache(true, root, fetch, blockedUntil.AddSeconds(1)).FromCache &&
                    calls == 6, "corrupt cache falls back to network");
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
            Assert(!AppUpdate.RateLimitUntil(403, "12", "", "", now).HasValue,
                "ordinary forbidden is not falsely called rate limit");
            Assert(AppUpdate.RateLimitUntil(429, null, null, "120", now) == now.AddMinutes(2),
                "retry-after seconds");
            Assert(AppUpdate.RateLimitUntil(403, "0", "1795507200", "", now) ==
                new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(1795507200),
                "primary limit reset");
            Assert(AppUpdate.RateLimitUntil(429, null, null, null, now) == now.AddMinutes(1),
                "429 fallback cooldown");
        }

        private static void ManualChecks()
        {
            string root = Path.Combine(Path.GetTempPath(), "AppShelf-ManualUpdate-" + Guid.NewGuid().ToString("N"));
            DateTime now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            string core = "[" + Entry("2.26.0", false, false) + "," + Entry("2.25.0", false, false) + "]";
            string repo = "example/plugin", hash = "sha256:" + new string('a', 64);
            string plugin = "[" + PluginEntry("v1.2.0", true, repo, hash) + "," + PluginEntry("v1.1.0", false, repo, hash) + "]";
            int calls = 0;
            try
            {
                Func<bool, string> fetch = delegate(bool beta) { calls++; return core; };
                AppUpdate.CheckWithCache(false, root, fetch, now);
                AppUpdate.CheckWithCache(false, root, fetch, now.AddSeconds(1));
                Assert(calls == 1, "automatic core cache preserved");
                AppUpdate.CheckResult manual = AppUpdate.CheckWithCache(false, root, fetch, now.AddSeconds(2), true, "2.25.0");
                Assert(calls == 2 && !manual.FromCache && manual.Releases.Length == 2 &&
                    manual.Releases[1].VersionText == "2.25.0", "manual core bypasses cache and includes installed");
                var stale = AppUpdate.CheckWithCache(false, root, delegate(bool beta) { throw new IOException("offline"); }, now.AddSeconds(3), true, "2.25.0");
                Assert(stale.FromCache && stale.CheckedUtc == now.AddSeconds(2) && stale.Error == "offline" &&
                    stale.Releases.Length == 2, "core offline retains validated timestamp and repeat choice");
                var blocked = AppUpdate.CheckWithCache(false, root, delegate(bool beta) {
                    throw new AppUpdate.GithubRateLimitException(now.AddMinutes(5));
                }, now.AddSeconds(4), true, "2.25.0");
                Assert(blocked.RetryUtc == now.AddMinutes(5) && blocked.Releases.Length == 2, "core API limit retains download metadata");
                int blockedCalls = calls;
                AppUpdate.CheckWithCache(false, root, fetch, now.AddSeconds(5), true, "2.25.0");
                Assert(calls == blockedCalls, "force does not bypass real API limit");
                File.Delete(Path.Combine(root, "cooldown.json"));
                int pluginCalls = 0;
                Func<string, string> fetchPlugin = delegate(string repository) { pluginCalls++; return plugin; };
                var first = AppUpdate.CheckPluginManuallyWithCache(repo, "1.1.0", root, fetchPlugin, now);
                var again = AppUpdate.CheckPluginManuallyWithCache(repo, "1.1.0", root, fetchPlugin, now.AddSeconds(1));
                Assert(pluginCalls == 2 && !again.FromCache && first.Releases.Length == 2 &&
                    first.Releases[1].Version == "1.1.0", "manual plugin bypasses cache and includes installed");
                AppUpdate.CheckPluginReleasesWithCache(repo, "1.1.0", root, fetchPlugin, now.AddSeconds(2));
                Assert(pluginCalls == 2, "automatic plugin cache preserved after manual check");
                var old = AppUpdate.CheckPluginManuallyWithCache(repo, "1.1.0", root, delegate(string r) {
                    throw new IOException("offline");
                }, now.AddSeconds(3));
                Assert(old.FromCache && old.CheckedUtc == now.AddSeconds(1) && old.Error == "offline" &&
                    old.Releases.Length == 2, "plugin offline retains verified metadata");
                var limited = AppUpdate.CheckPluginManuallyWithCache(repo, "1.1.0", root, delegate(string r) {
                    throw new AppUpdate.GithubRateLimitException(now.AddMinutes(5));
                }, now.AddSeconds(4));
                Assert(limited.RetryUtc == now.AddMinutes(5) && limited.Releases.Length == 2, "plugin API limit retains metadata");
                AppUpdate.CheckPluginManuallyWithCache(repo, "1.1.0", root, fetchPlugin, now.AddSeconds(5));
                Assert(pluginCalls == 2, "manual plugin respects real cooldown");
                File.WriteAllText(Path.Combine(root, "plugin-example__plugin.json"), "broken");
                var invalid = AppUpdate.CheckPluginManuallyWithCache(repo, "1.1.0", root, fetchPlugin, now.AddSeconds(6));
                Assert(invalid.Releases == null && !invalid.CheckedUtc.HasValue, "corrupt cached metadata never enables downloading");
                Assert(AppUpdate.CanInstallCore("2.26.0", "2.26.0") && !AppUpdate.CanInstallCore("2.25.0", "2.26.0"), "core repeat allowed and downgrade blocked");
                Assert(AppUpdate.CanInstallPlugin("1.1.0", "1.1.0") && !AppUpdate.CanInstallPlugin("1.0.0", "1.1.0"), "plugin repeat allowed and downgrade blocked");
                byte[] bytes = Encoding.UTF8.GetBytes("synthetic-only");
                string source = Path.Combine(root, "synthetic.bin"); File.WriteAllBytes(source, bytes);
                string digest;
                using (var sha = System.Security.Cryptography.SHA256.Create()) digest = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
                string saved = Path.Combine(root, "saved.bin");
                AppUpdate.SaveVerifiedFile(source, digest, saved);
                Assert(File.ReadAllText(saved) == "synthetic-only", "verified export does not install");
                try { AppUpdate.SaveVerifiedFile(source, digest, saved); throw new Exception("overwritten"); }
                catch (IOException) { Assert(File.ReadAllText(saved) == "synthetic-only", "existing destination preserved"); }
                File.WriteAllText(source, "changed");
                Reject(delegate { AppUpdate.SaveVerifiedFile(source, digest, Path.Combine(root, "bad.bin")); }, "tampered source export");
                Assert(!File.Exists(Path.Combine(root, "bad.bin")), "tampered source creates no output");
                // API cooldown does not affect an independent asset operation.
                Assert(AppUpdate.DownloadOnce("test-asset-" + root, delegate { return 17; }) == 17, "asset path independent of API cooldown");
                string key = "limited-asset-" + root;
                try { AppUpdate.DownloadOnce<int>(key, delegate { throw new AppUpdate.GithubRateLimitException(DateTime.UtcNow.AddMinutes(1)); }); }
                catch (AppUpdate.GithubRateLimitException) { }
                bool attempted = false;
                try { AppUpdate.DownloadOnce(key, delegate { attempted = true; return 1; }); }
                catch (AppUpdate.GithubRateLimitException) { }
                Assert(!attempted && AppUpdate.DownloadOnce("other-" + key, delegate { return 2; }) == 2, "asset Retry-After blocks only that file");
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
            ConcurrentManualChecks();
        }

        private static void ConcurrentManualChecks()
        {
            int calls = 0, result = 0;
            string key = "flight-" + Guid.NewGuid().ToString("N");
            using (var entered = new System.Threading.ManualResetEventSlim())
            using (var release = new System.Threading.ManualResetEventSlim())
            using (var started = new System.Threading.ManualResetEventSlim())
            {
                Func<int> work = delegate { System.Threading.Interlocked.Increment(ref calls); entered.Set(); if (!release.Wait(5000)) throw new Exception("flight timeout"); return 42; };
                var owner = System.Threading.Tasks.Task.Factory.StartNew(delegate { return AppUpdate.SingleFlight(key, work); });
                Assert(entered.Wait(5000), "single flight owner entered");
                var follower = System.Threading.Tasks.Task.Factory.StartNew(delegate { started.Set(); return AppUpdate.SingleFlight(key, work); });
                Assert(started.Wait(5000), "single flight follower started");
                System.Threading.Thread.Sleep(100);
                release.Set();
                Assert(owner.Wait(5000) && follower.Wait(5000) && owner.Result == 42 && follower.Result == 42 && calls == 1, "concurrent identical checks share one fetch");
            }
            using (var entered = new System.Threading.ManualResetEventSlim())
            using (var release = new System.Threading.ManualResetEventSlim())
            {
                var owner = System.Threading.Tasks.Task.Factory.StartNew(delegate {
                    return AppUpdate.DownloadOnce(key, delegate { entered.Set(); if (!release.Wait(5000)) throw new Exception("download timeout"); return 3; });
                });
                Assert(entered.Wait(5000), "download owner entered");
                try { AppUpdate.DownloadOnce(key, delegate { result++; return 4; }); throw new Exception("parallel download allowed"); }
                catch (IOException) { Assert(result == 0, "parallel same asset rejected"); }
                release.Set(); Assert(owner.Wait(5000) && owner.Result == 3, "download completes");
                Assert(AppUpdate.DownloadOnce(key, delegate { return 4; }) == 4, "explicit repeat allowed after completion");
            }
        }

        private static void AutomaticChecks()
        {
            DateTime now = new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc);
            var state = new AppUpdate.AutoState(); state.EnsureAnchor(now);
            Assert(AppUpdate.AutoState.Interval(0) == 24 && AppUpdate.AutoState.Interval(6) == 6, "daily default and valid intervals");
            Assert(!state.Due(now.AddMinutes(1), 24, false, true, true) &&
                state.Due(now.AddMinutes(1), 24, true, true, true) &&
                state.Due(now.AddDays(1), 24, false, true, true), "startup/periodic schedule");
            state.LastAttemptTicks = now.Ticks;
            Assert(!state.Due(now.AddMinutes(4), 24, true, true, true) &&
                state.Due(now.AddMinutes(5), 24, true, true, true) &&
                !state.Due(now.AddHours(5), 6, false, false, true) &&
                state.Due(now.AddHours(6), 6, false, false, true), "restart throttle and interval");
            string repo = "example/plugin", hash = "sha256:" + new string('a', 64);
            string feed = "[" + PluginEntry("v1.1.0", false, repo, hash) + "," +
                PluginEntry("v1.2.0", true, repo, hash) + "]";
            var target = new AppUpdate.AutoTarget { Id = "example.plugin", Name = "Sample", Repository = repo, Installed = "1.0.0" };
            var targets = new[] { target };
            int calls = 0, coreCalls = 0;
            Func<bool, AppUpdate.CheckResult> checkCore = delegate(bool beta) {
                coreCalls++; return new AppUpdate.CheckResult { Releases = AppUpdate.SelectAvailableFromJson(
                    "[" + Entry("2.25.1", false, false) + "," + Entry("2.26.0-beta.1", true, false) + "]", beta) };
            };
            Func<string, string, AppUpdate.PluginRelease[]> checkPlugin = delegate(string r, string installed) {
                calls++; return AppUpdate.SelectPluginReleasesFromJson(feed, r, installed);
            };
            var batch = AppUpdate.CollectAutomatic("2.25.0", true, false, false, targets, checkCore, checkPlugin, System.Threading.CancellationToken.None);
            Assert(batch.Checked == 2 && batch.Failed == 0 && batch.Available.Count == 2 &&
                batch.Available[0].Version == "2.25.1" && batch.Available[1].Version == "1.1.0", "stable aggregation");
            Assert(batch.WasChecked("core", "2.25.0") && batch.WasChecked(target.Key, "1.0.0") &&
                !batch.WasChecked(target.Key, "1.1.0") && batch.FailedTargets.Count == 0, "per-target success and installed version");
            Assert(state.Pending(batch, now).Count == 2, "first notification");
            state.MarkNotified(batch.Available);
            Assert(state.Pending(batch, now).Count == 0, "same releases deduplicated");
            state.Snooze(now);
            Assert(state.Pending(batch, now.AddHours(5)).Count == 0 &&
                state.Due(now.AddHours(6), 24, false, false, true) &&
                state.Pending(batch, now.AddHours(6)).Count == 2, "snooze suppresses and repeats");
            state.MarkNotified(batch.Available);
            batch = AppUpdate.CollectAutomatic("2.25.0", false, true, true, targets, checkCore, checkPlugin, System.Threading.CancellationToken.None);
            Assert(coreCalls == 1 && calls == 2 && batch.Available.Count == 1 && batch.Available[0].Version == "1.2.0" &&
                state.Pending(batch, now).Count == 1, "core disabled, preview opt-in and newer notification");
            state.MarkNotified(batch.Available);
            batch = AppUpdate.CollectAutomatic("2.25.0", false, false, false, targets, checkCore, checkPlugin, System.Threading.CancellationToken.None);
            Assert(state.Pending(batch, now).Count == 0, "previously announced stable does not repeat after preview");
            var stableLater = new AppUpdate.AutoBatch();
            stableLater.Available.Add(new AppUpdate.UpdateNotice { Key = target.Key, Name = target.Name,
                Installed = "1.0.0", Version = "1.1.1", Preview = false });
            Assert(state.Pending(stableLater, now).Count == 1, "new stable below preview still announced");
            state.MarkNotified(stableLater.Available);
            stableLater.Available[0].Version = "99999.1.0";
            Assert(state.Pending(stableLater, now).Count == 1, "large valid plugin version");
            state.MarkNotified(stableLater.Available);
            Assert(state.Pending(stableLater, now).Count == 0, "large plugin version deduplicated");
            state.Complete(batch, now);
            Assert(state.LastSuccessTicks == now.Ticks, "successful check recorded");
            var failed = AppUpdate.CollectAutomatic("2.25.0", true, false, false, targets,
                delegate(bool b) { return new AppUpdate.CheckResult { Error = "offline", Releases = new[] { Select(false, Entry("9.0.0", false, false)) } }; },
                delegate(string r, string v) { throw new AppUpdate.GithubRateLimitException(now.AddHours(2)); }, System.Threading.CancellationToken.None);
            Assert(failed.Available.Count == 0 && failed.Failed == 2 && failed.RetryUtc == now.AddHours(2), "no stale notification, rate limit stops batch");
            Assert(failed.FailedTargets.Contains("core") && failed.FailedTargets.Contains(target.Key) &&
                !failed.WasChecked(target.Key, "1.0.0"), "per-target failures never reported current");
            failed.InvalidatePluginResults();
            Assert(failed.FailedTargets.Contains("core") && !failed.FailedTargets.Contains(target.Key), "plugin invalidation keeps core result");
            state.Complete(failed, now.AddMinutes(1));
            Assert(!state.Due(now.AddHours(1), 1, true, true, true) && state.Due(now.AddHours(2), 24, false, false, true) &&
                state.LastSuccessTicks == now.Ticks, "retry cooldown and last success");
            var token = new System.Threading.CancellationToken(true);
            bool cancelled = false;
            try { AppUpdate.CollectAutomatic("2.25.0", true, false, false, targets, checkCore, checkPlugin, token); }
            catch (OperationCanceledException) { cancelled = true; }
            Assert(cancelled, "cancel before requests");
            string root = Path.Combine(Path.GetTempPath(), "AppShelf-Automatic-" + Guid.NewGuid().ToString("N"));
            try
            {
                string path = Path.Combine(root, "state.json");
                var seed = AppUpdate.ReadCatalogWithCache(Path.Combine(root, "catalog"), delegate { throw new IOException("offline"); }, now);
                Assert(state.ObserveCatalog(seed).Count == 0 && state.KnownCatalogIds == null, "Seed must not initialize known catalog");
                var firstCatalog = new AppUpdate.CatalogResult { Entries = seed.Entries, CheckedUtc = now };
                Assert(state.ObserveCatalog(firstCatalog).Count == 0 && state.KnownCatalogIds.Count == seed.Entries.Length, "First online observation is silent");
                var entry = new AppUpdate.CatalogEntry { Id = "appshelf.future", Repository = "mishakov1c/app_shelf_future", NameRu = "\u041d\u043e\u0432\u044b\u0439", NameEn = "New",
                    DescriptionRu = "\u041e\u043f\u0438\u0441\u0430\u043d\u0438\u0435", DescriptionEn = "Description", MinCore = "1.0.0" };
                var changed = new System.Collections.Generic.List<AppUpdate.CatalogEntry>(seed.Entries); changed.Add(entry);
                var observation = new AppUpdate.CatalogResult { Entries = changed.ToArray(), CheckedUtc = now.AddHours(1), FromCache = true };
                Assert(state.ObserveCatalog(observation).Count == 0 && !state.KnownCatalogIds.Contains(entry.Id), "Cache must not discover new ID");
                observation.FromCache = false; observation.Error = "offline";
                Assert(state.ObserveCatalog(observation).Count == 0 && !state.KnownCatalogIds.Contains(entry.Id), "Error must not discover new ID");
                observation.Error = null;
                Assert(AppUpdate.ValidateCatalog(new AppUpdate.CatalogDocument { Schema = 1, Plugins = observation.Entries }) != null, "New catalog fixture must be valid");
                Assert(entry.Compatible, "Compatible fixture rejected by installed assembly version " + AppUpdate.InstalledVersion());
                Assert(state.ObserveCatalog(observation).Count == 1 && state.KnownCatalogIds.Contains(entry.Id), "New compatible ID not discovered");
                entry.NameEn = "Renamed";
                Assert(state.ObserveCatalog(observation).Count == 0, "Rename is not new plugin");
                Assert(state.ObserveCatalog(firstCatalog).Count == 0 && state.ObserveCatalog(observation).Count == 0, "Removed and returned ID repeated");
                var incompatible = new AppUpdate.CatalogEntry { Id = "appshelf.future-incompatible", Repository = "mishakov1c/app_shelf_future_incompatible",
                    NameRu = "Future", NameEn = "Future", DescriptionRu = "Requires newer core", DescriptionEn = "Requires newer core", MinCore = "99999.0.0" };
                changed.Add(incompatible);
                var incompatibleObservation = new AppUpdate.CatalogResult { Entries = changed.ToArray(), CheckedUtc = now.AddHours(2) };
                Assert(!incompatible.Compatible && state.ObserveCatalog(incompatibleObservation).Count == 0 &&
                    state.KnownCatalogIds.Contains(incompatible.Id), "Incompatible catalog ID must be remembered without a notification");
                AppUpdate.SaveAutoState(path, state, true);
                var restored = AppUpdate.LoadAutoState(path);
                Assert(restored.KnownCatalogIds.Contains(entry.Id) && restored.ObserveCatalog(observation).Count == 0, "Known catalog IDs lost on restart");
                Assert(restored.LastSuccessTicks == state.LastSuccessTicks && restored.RetryTicks == state.RetryTicks &&
                    restored.Pending(batch, now).Count == 0, "restart persists scheduling and deduplication");
                int requests = 0;
                Func<string, string> fetch = delegate(string r) { requests++; return feed; };
                var first = AppUpdate.CheckPluginReleasesWithCache(repo, "1.0.0", root, fetch, now);
                var second = AppUpdate.CheckPluginReleasesWithCache(repo, "1.1.0", root, fetch, now.AddSeconds(30));
                Assert(requests == 1 && first.Length == 2 && second.Length == 1 && second[0].Preview, "plugin feed cache reselects by installed version");
                bool limited = false;
                try { AppUpdate.CheckPluginReleasesWithCache(repo, "1.0.0", root,
                    delegate(string r) { throw new AppUpdate.GithubRateLimitException(now.AddHours(1)); }, now.AddMinutes(2)); }
                catch (AppUpdate.GithubRateLimitException) { limited = true; }
                Assert(limited, "plugin rate limit propagated");
                var blocked = AppUpdate.CheckWithCache(false, root, delegate(bool b) { throw new Exception("Unexpected request"); }, now.AddMinutes(3));
                Assert(blocked.RetryUtc == now.AddHours(1), "plugin cooldown shared with core");
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        private static void RenamedExecutableChecks()
        {
            string root = Path.Combine(Path.GetTempPath(), "AppShelf-Renamed-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string source = Environment.GetEnvironmentVariable("APPSHELF_UPDATE_TEST_EXE");
                string target = Path.Combine(root, "AppShelf (1).exe");
                File.Copy(source, target);
                string hash;
                using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
                using (FileStream input = File.OpenRead(source))
                    hash = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
                AppUpdate.ValidateInstalledTarget(target, hash);
                Assert(true, "renamed genuine AppShelf accepted");
                bool rejected = false;
                try { AppUpdate.ValidateInstalledTarget(target, new string('0', 64)); }
                catch (InvalidOperationException) { rejected = true; }
                Assert(rejected, "different executable hash rejected");
                string wrong = Path.Combine(root, "AppShelf.txt");
                File.Copy(source, wrong);
                rejected = false;
                try { AppUpdate.ValidateInstalledTarget(wrong, hash); }
                catch (InvalidOperationException) { rejected = true; }
                Assert(rejected, "non-exe target rejected");
            }
            finally { Directory.Delete(root, true); }
        }

        public static int Run()
        {
            PublicFeedChecks();
            PluginReleaseChecks();
            CacheChecks();
            ManualChecks();
            AutomaticChecks();
            RenamedExecutableChecks();
            Assert(!AppUpdate.CanInstallPlugin("1.1.0-beta.1","1.0.0"),"plugin versions remain numeric; prerelease uses GitHub flag");
            Assert(AppUpdate.CompareReleaseVersions("2.24.0-beta.10", "2.24.0-beta.2") > 0, "numeric beta order");
            Assert(AppUpdate.CompareReleaseVersions("2.33.0-beta.2", "2.33.0-beta.1") > 0, "2.33.0 beta upgrade order");
            Assert(Select(true, Entry("2.33.0-beta.1", true, false), Entry("2.33.0-beta.2", true, false),
                Entry("2.32.0", false, false)).VersionText == "2.33.0-beta.2", "2.33.0 beta upgrade selection");
            Assert(Select(false, Entry("2.33.0-beta.2", true, false), Entry("2.32.0", false, false)).VersionText == "2.32.0",
                "2.33.0 beta must not replace stable channel");
            Assert(AppUpdate.CompareReleaseVersions("2.24.0", "2.24.0-beta.999") > 0, "final beats beta");
            Assert(AppUpdate.CompareReleaseVersions("2.25.0-beta.1", "2.24.0") > 0, "next beta beats previous stable");
            Assert(AppUpdate.CompareReleaseVersions("2.23.0", "2.24.0-beta.1") < 0, "no downgrade");
            Assert(AppUpdate.CompareReleaseVersions("v2.24.0", "2.24.0") == 0, "v prefix");
            Reject(delegate { AppUpdate.NormalizeReleaseVersion("2.24.0-beta.0"); }, "beta zero");
            Reject(delegate { AppUpdate.NormalizeReleaseVersion("2.24.0-beta.01"); }, "leading zero");
            Reject(delegate { AppUpdate.NormalizeReleaseVersion("2.24.0-rc.1"); }, "unsupported suffix");
            Reject(delegate { AppUpdate.NormalizeReleaseVersion("2.24.65535"); }, "assembly component bound");
            string stable = Entry("2.23.0", false, false);
            string b2 = Entry("2.24.0-beta.2", true, false);
            string b10 = Entry("2.24.0-beta.10", true, false);
            string final = Entry("2.24.0", false, false);
            string draft = Entry("9.0.0", false, true);
            Assert(Select(false, b10, draft, stable).VersionText == "2.23.0", "stable channel excludes beta and draft");
            AppUpdate.Release selected = Select(true, b2, stable, b10, draft);
            Assert(selected.IsBeta && selected.VersionText == "2.24.0-beta.10", "beta channel numeric ordering");
            selected = Select(true, b10, final, stable);
            Assert(!selected.IsBeta && selected.VersionText == "2.24.0", "stable release remains available");
            AppUpdate.Release[] choices = AppUpdate.SelectAvailableFromJson(
                "[" + final + "," + Entry("2.25.0-beta.1", true, false) + "]", true);
            Assert(choices.Length == 2 && choices[0].IsBeta &&
                !choices[1].IsBeta && choices[1].VersionText == "2.24.0",
                "newer beta must not hide available stable update");
            choices = AppUpdate.SelectAvailableFromJson(
                "[" + final + "," + b10 + "]", false);
            Assert(choices.Length == 1 && !choices[0].IsBeta, "stable-only choices");
            Assert(Select(true, stable, Entry("3.0.0", true, false)).VersionText == "2.23.0", "flag/tag mismatch");
            Assert(Select(true, stable, Entry("3.0.0-beta.1", false, false)).VersionText == "2.23.0", "unmarked beta rejected");
            Reject(delegate { Select(false, b2, draft); }, "no stable release");
            Reject(delegate { Select(true, stable, Entry("2.24.0-beta.11", true, false, "bad")); }, "missing digest blocks latest");
            Reject(delegate { Select(true, b10.Replace("/download/2.24.0-beta.10/", "/download/2.24.0-beta.2/")); }, "tag/url mismatch");
            return count;
        }
    }
}
'@
    $parameters = New-Object System.CodeDom.Compiler.CompilerParameters
    $parameters.GenerateInMemory = $true
    $parameters.TreatWarningsAsErrors = $true
    foreach ($reference in @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Xml.dll')) {
        [void]$parameters.ReferencedAssemblies.Add($reference)
    }
    $versionSource = [IO.File]::ReadAllText((Join-Path $root 'VersionInfo.cs'))
    $result = $provider.CompileAssemblyFromSource($parameters, [string[]]@($source, $harness, $versionSource))
    if ($result.Errors.HasErrors) { throw ($result.Errors | Out-String) }
    $count = $result.CompiledAssembly.GetType('AppShelf.BetaChannelTests').GetMethod('Run').Invoke($null, $null)
    Write-Host "Beta channel: $count passed."
}
finally { $provider.Dispose(); $env:APPSHELF_UPDATE_TEST_EXE = $previousTestExe }
