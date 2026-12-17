// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Security.Cryptography;

namespace AppShelf.Shopping
{
    internal static class ShoppingConnection
    {
        private static Tuple<string, string> Binding(string profile)
        {
            if (profile != ConfigStore.DirectoryPath) return null;
            string path = new ReminderProfileTransition(profile).DatabasePath;
            if (!File.Exists(path)) return null;
            try
            {
                using (var db = new ReminderSqlConnection(path, 1))
                using (var read = db.Prepare("SELECT b.space_id,c.device_id FROM sync_connection b " +
                    "JOIN sync_clock c ON c.id=b.id WHERE b.id=1"))
                {
                    if (!read.Next() || String.IsNullOrEmpty(read.StringValue(0))) return null;
                    return Tuple.Create(read.StringValue(0), read.StringValue(1));
                }
            }
            catch (Exception) { return null; }
        }

        // Call only after an explicit local shopping sync action. Capture itself
        // reads local settings and binding only; no provider is contacted.
        internal static ShoppingSession Capture()
        {
            string profile = ConfigStore.DirectoryPath;
            ReminderSyncSettings settings;
            long epoch;
            lock (ReminderSyncSettings.ConnectionGate)
            {
                epoch = ReminderSyncSettings.ConnectionEpoch;
                settings = ReminderSyncSettings.Load();
            }
            if (settings == null || !settings.IsConfigured || (settings.Provider != "webdav" && settings.Provider != "yandex") ||
                (settings.YandexAccessExpiresUtc > 0 && settings.YandexAccessExpiresUtc <= DateTime.UtcNow.Ticks))
                return null;
            var binding = Binding(profile);
            if (binding == null) return null;
            string identity = AppShelf.Workouts.WorkoutEndpoint.BindingIdentity(settings.FolderUrl, settings.Username,
                binding.Item2, settings.ProtectedPassword);
            string proof;
            using (var sha = SHA256.Create())
                proof = BitConverter.ToString(sha.ComputeHash(EventWire.Utf8.GetBytes(
                    "shopping-v2\n" + settings.Provider + "\n" + binding.Item1 + "\n" + identity)))
                    .Replace("-", "").ToLowerInvariant();
            IReminderSyncObjectStore parent = null;
            Func<bool> current = delegate {
                lock (ReminderSyncSettings.ConnectionGate)
                    if (epoch != ReminderSyncSettings.ConnectionEpoch) return false;
                if (profile != ConfigStore.DirectoryPath) return false;
                var live = ReminderSyncSettings.Load();
                return live != null && live.IsConfigured && live.Provider == settings.Provider &&
                    live.FolderUrl == settings.FolderUrl && live.Username == settings.Username &&
                    live.ProtectedPassword == settings.ProtectedPassword && binding.Equals(Binding(profile));
            };
            return new ShoppingSession(binding.Item1, proof, new ShoppingCloudFolder(settings, current, delegate {
                if (parent == null) parent = settings.CreateStore();
                return ReminderSyncSpace.Decode(parent.Read(ReminderSyncSpace.ObjectName)).SpaceId;
            }), commit => {
                lock (ReminderSyncSettings.ConnectionGate)
                {
                    if (!current()) throw new IOException("Lists connection changed.");
                    commit();
                }
            });
        }
    }
}
