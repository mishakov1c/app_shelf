// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AppShelf.Workouts
{
    // Commands are scoped by the provider adapter. Only the marker is ever read in
    // the parent folder. Tests use an in-memory endpoint, never real accounts.
    internal sealed class WorkoutEndpoint
    {
        internal readonly string Provider, Space, Key;
        internal readonly bool AliasArea;
        internal readonly Func<bool> Current;
        internal readonly Func<string> ReadSpace;
        internal readonly Action<bool> OpenFolder;
        internal readonly Func<IList<string>> List;
        internal readonly Func<string,string> Read;
        internal readonly Action<string,string> Create;

        // A connected profile can replace credentials without resetting its device ID.
        // AppShelf persists the same randomized DPAPI envelope on ordinary saves.
        // A manually replaced envelope requires fresh consent, even with an identical
        // provider, username, folder and copied marker. Never digest a plaintext password.
        internal static string BindingIdentity(string folder, string username, string device, string protectedEnvelope)
        {
            if (String.IsNullOrWhiteSpace(folder) || String.IsNullOrWhiteSpace(username) ||
                !SyncWire.IsUuid(device) || String.IsNullOrWhiteSpace(protectedEnvelope)) throw new InvalidDataException();
            string envelopeStamp = SyncWire.Hash(SyncWire.Utf8.GetBytes(protectedEnvelope));
            return SyncWire.Hash(SyncWire.Utf8.GetBytes(folder.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                ":" + folder + username + ":" + device + ":" + envelopeStamp));
        }

        internal WorkoutEndpoint(string provider, string space, string identity, Func<bool> current,
            Func<string> readSpace, Action<bool> openFolder, Func<IList<string>> list, Func<string,string> read,
            Action<string,string> create, bool aliasArea = false)
        {
            Provider = provider; Space = space; AliasArea = aliasArea;
            Key = SyncWire.Hash(SyncWire.Utf8.GetBytes(provider + "\n" + space + "\n" + identity));
            Current = current; ReadSpace = readSpace; OpenFolder = openFolder; List = list; Read = read; Create = create;
            Choice(true).Validate();
        }

        internal SyncChoice Choice(bool enabled)
        {
            return new SyncChoice { Enabled = enabled, Key = Key, Space = Space, Provider = Provider };
        }
    }

    internal sealed class WorkoutTransfer
    {
        private readonly WorkoutEndpoint target;
        private readonly Func<bool> active;

        internal WorkoutTransfer(WorkoutEndpoint destination, Func<bool> optedIn)
        {
            if (destination == null || destination.AliasArea) throw new ArgumentException("Workout cloud namespace.");
            target = destination;
            active = optedIn;
        }

        private void Guard()
        {
            if (!active() || !target.Current()) throw new OperationCanceledException();
        }

        internal void CheckSpace()
        {
            Guard();
            if (target.ReadSpace() != target.Space) throw new InvalidDataException("Unexpected workout cloud space.");
            Guard();
        }

        internal SyncGraph Pull(SyncGraph cached, bool first, bool full)
        {
            if (cached.Space != target.Space) throw new OperationCanceledException();
            CheckSpace();
            target.OpenFolder(first);
            Guard();
            IList<string> names = target.List();
            if (names == null || names.Count > SyncWire.MaxEvents) throw new InvalidDataException();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            List<CloudNode> remote = new List<CloudNode>();
            int size = 0;
            foreach (string name in names)
            {
                if (!SyncWire.IsName(name) || !seen.Add(name)) throw new InvalidDataException();
                CloudNode known = cached.Find(name.Substring(5, 36));
                CloudNode node;
                // Manual sync revalidates the full immutable inventory, automatic passes
                // reuse only items already confirmed by an exact structural read-back.
                if (!full && known != null && known.Confirmed) node = known;
                else
                {
                    Guard();
                    node = new CloudNode(target.Space, name, target.Read(name), true);
                    if (known != null && node.Identity != known.Identity) throw new InvalidDataException();
                }
                size += node.Size;
                if (size > SyncWire.MaxInventory) throw new InvalidDataException();
                remote.Add(node);
            }
            if (cached.Nodes.Any(n => n.Confirmed && !seen.Contains(n.Name))) throw new InvalidDataException();
            // The remote snapshot must stand alone: an unconfirmed local parent must
            // not repair an incomplete listing on the server.
            SyncGraph result = new SyncGraph(target.Space, remote);
            Guard();
            IList<string> after = target.List();
            if (after == null || after.Count != seen.Count || !seen.SetEquals(after))
                throw new InvalidDataException("Workout inventory changed during download.");
            CheckSpace();
            return result;
        }

        internal SyncGraph Push(SyncGraph staged)
        {
            if (staged.Space != target.Space) throw new OperationCanceledException();
            List<CloudNode> confirmed = new List<CloudNode>();
            foreach (CloudNode node in staged.Pending)
            {
                CheckSpace();
                target.Create(node.Name, node.Raw);
                Guard();
                var stored = new CloudNode(target.Space, node.Name, target.Read(node.Name), true);
                if (stored.Identity != node.Identity) throw new InvalidDataException("Unexpected immutable cloud event.");
                confirmed.Add(stored);
            }
            CheckSpace();
            return new SyncGraph(target.Space, staged.Nodes.Concat(confirmed));
        }
    }
}
