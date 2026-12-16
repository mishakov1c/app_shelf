// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Security.Cryptography;

namespace AppShelf.Shopping
{
    internal sealed class ShoppingConnection
    {
        internal readonly string Space, Proof;
        internal readonly IShoppingFolderV2 Folder;
        private ShoppingConnection(string space, string proof, IShoppingFolderV2 folder)
        { Space = space; Proof = proof; Folder = folder; }

        private static Tuple<string, string> Binding(string profile)
        {
            if (profile != ConfigStore.DirectoryPath) return null;
            return ReminderStore.WithSyncWriter(delegate(SqliteReminderStore store)
            {
                string space = store.ReadSyncBinding();
                if (String.IsNullOrEmpty(space)) return null;
                string path = new ReminderProfileTransition(profile).DatabasePath;
                using (var db = new ReminderSqlConnection(path, 1))
                using (var read = db.Prepare("SELECT b.space_id,c.device_id FROM sync_connection b " +
                    "JOIN sync_clock c ON c.id=b.id WHERE b.id=1"))
                {
                    if (!read.Next() || read.StringValue(0) != space) return null;
                    return Tuple.Create(space, read.StringValue(1));
                }
            });
        }

        // Call only after an explicit local shopping sync action. Capture itself
        // reads local settings and binding only; no provider is contacted.
        internal static ShoppingConnection Capture()
        {
            string profile = ConfigStore.DirectoryPath;
            ReminderSyncSettings settings = ReminderSyncSettings.Load();
            if (settings == null || !settings.IsConfigured || settings.Provider != "webdav" && settings.Provider != "yandex")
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
                if (profile != ConfigStore.DirectoryPath) return false;
                var live = ReminderSyncSettings.Load();
                return live != null && live.IsConfigured && live.Provider == settings.Provider &&
                    live.FolderUrl == settings.FolderUrl && live.Username == settings.Username &&
                    live.ProtectedPassword == settings.ProtectedPassword && binding.Equals(Binding(profile));
            };
            return new ShoppingConnection(binding.Item1, proof, new ShoppingCloudFolder(settings, current, delegate {
                if (parent == null) parent = settings.CreateStore();
                return ReminderSyncSpace.Decode(parent.Read(ReminderSyncSpace.ObjectName)).SpaceId;
            }));
        }
    }
}
