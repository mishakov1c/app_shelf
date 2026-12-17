// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Globalization;
using System.Text;

namespace AppShelf.Shopping
{
    // This manifest names a room. It does not grant membership, authenticate its
    // author, or establish a provider's overwrite semantics.
    internal sealed class SharedListManifest
    {
        private const string Header = "app-shelf-shared-lists-v1";
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        internal readonly string Room, Owner;
        internal readonly int Epoch;

        internal SharedListManifest(string room, int epoch, string owner)
        {
            if (!ValidId(room) || !ValidId(owner) || epoch < 1)
                throw new ArgumentException("Invalid shared list manifest.");
            Room = room; Epoch = epoch; Owner = owner;
        }

        internal static bool ValidId(string value)
        {
            Guid id;
            return value != null && Guid.TryParseExact(value, "D", out id) &&
                id != Guid.Empty && id.ToString("D") == value;
        }

        internal byte[] Encode()
        {
            return Utf8.GetBytes(Header + "\nroom=" + Room + "\nepoch=" +
                Epoch.ToString(CultureInfo.InvariantCulture) + "\nowner=" + Owner + "\n");
        }

        internal static SharedListManifest Parse(byte[] data)
        {
            if (data == null || data.Length < 1 || data.Length > 256) return null;
            string raw;
            try { raw = Utf8.GetString(data); }
            catch (DecoderFallbackException) { return null; }
            var lines = raw.Split('\n');
            if (lines.Length != 5 || lines[0] != Header || lines[4] != "" ||
                !lines[1].StartsWith("room=", StringComparison.Ordinal) ||
                !lines[2].StartsWith("epoch=", StringComparison.Ordinal) ||
                !lines[3].StartsWith("owner=", StringComparison.Ordinal)) return null;
            string room = lines[1].Substring(5), number = lines[2].Substring(6), owner = lines[3].Substring(6);
            int epoch;
            if (!ValidId(room) || !ValidId(owner) ||
                !Int32.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out epoch) ||
                epoch < 1 || epoch.ToString(CultureInfo.InvariantCulture) != number) return null;
            return new SharedListManifest(room, epoch, owner);
        }
    }

    internal enum SharedListRole { Unknown, Owner, Editor, Viewer }
    internal enum SharedListAccess { Refused, ReadOnly, ReadWrite }

    internal sealed class SharedListPin
    {
        internal readonly string Scope, Actor, Generation;
        internal readonly SharedListManifest Manifest;

        // Scope is the adapter's canonical provider + immutable folder identity.
        // Store it in shared local state only, never inside the room manifest.
        internal SharedListPin(string scope, string actor, string generation, SharedListManifest manifest)
        {
            if (!ValidOpaque(scope) || !ValidOpaque(generation) || !SharedListManifest.ValidId(actor) || manifest == null)
                throw new ArgumentException("Invalid shared list pin.");
            Scope = scope; Actor = actor; Generation = generation; Manifest = manifest;
        }

        internal static bool ValidOpaque(string value)
        {
            if (String.IsNullOrWhiteSpace(value) || value.Length > 1024) return false;
            foreach (char c in value) if (Char.IsControl(c)) return false;
            return true;
        }
    }

    // Only a current, independently authenticated provider adapter may supply
    // this observation. A shared file, UI flag, or email string is not proof.
    internal sealed class SharedListObservation
    {
        internal readonly string Scope, Actor, Generation;
        internal readonly SharedListRole Role;
        internal readonly bool IdentityProven, AclProven, AtomicCreateProven;

        internal SharedListObservation(string scope, string actor, string generation, SharedListRole role,
            bool identityProven = false, bool aclProven = false, bool atomicCreateProven = false)
        {
            Scope = scope; Actor = actor; Generation = generation; Role = role;
            IdentityProven = identityProven; AclProven = aclProven; AtomicCreateProven = atomicCreateProven;
        }
    }

    internal static class SharedListBinding
    {
        // Caller must re-observe the provider and use the live session generation
        // before I/O. This decision alone does not execute or secure a write.
        internal static SharedListAccess Decide(SharedListPin pin, SharedListManifest remote,
            SharedListObservation proof, string liveGeneration)
        {
            if (pin == null || remote == null || proof == null ||
                !proof.IdentityProven || !proof.AclProven ||
                !SharedListPin.ValidOpaque(liveGeneration) || liveGeneration != proof.Generation || liveGeneration != pin.Generation ||
                pin.Scope != proof.Scope || pin.Actor != proof.Actor ||
                pin.Manifest.Room != remote.Room || pin.Manifest.Epoch != remote.Epoch ||
                pin.Manifest.Owner != remote.Owner) return SharedListAccess.Refused;
            bool owner = proof.Actor == remote.Owner;
            if ((proof.Role != SharedListRole.Owner && proof.Role != SharedListRole.Editor &&
                 proof.Role != SharedListRole.Viewer) || (proof.Role == SharedListRole.Owner) != owner)
                return SharedListAccess.Refused;
            return proof.Role != SharedListRole.Viewer && proof.AtomicCreateProven
                ? SharedListAccess.ReadWrite : SharedListAccess.ReadOnly;
        }
    }
}
