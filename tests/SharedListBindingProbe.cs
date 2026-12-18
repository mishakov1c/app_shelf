// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text;
using AppShelf.Shopping;

internal static class SharedListBindingProbe
{
    private static void Require(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
    }

    private static void Main(string[] args)
    {
        byte[] golden = File.ReadAllBytes(args[0]);
        var manifest = SharedListManifest.Parse(golden);
        const string room = "11111111-1111-4111-8111-111111111111";
        const string owner = "22222222-2222-4222-8222-222222222222";
        const string actor = "33333333-3333-4333-8333-333333333333";
        const string scope = "fixture:folder-A", live = "credential-epoch-2";
        Require(manifest != null && manifest.Room == room && manifest.Epoch == 1 &&
            manifest.Owner == owner && manifest.Encode().SequenceEqual(golden), "Golden bytes");
        string raw = Encoding.UTF8.GetString(golden);
        foreach (string malformed in new[] {
            raw.Replace("epoch=1", "epoch=01"), raw.Replace("epoch=1", "epoch=0"),
            raw.Replace("epoch=1", "epoch=2147483648"), raw.Replace("epoch=1", "epoch=+1"),
            raw.Replace("v1", "v2"), raw.Replace("\n", "\r\n"), raw.TrimEnd('\n'),
            raw + "role=owner\n", raw + "owner=" + actor + "\n", "\uFEFF" + raw,
            raw.Replace(room, new String('0', 36)), raw.Replace(owner, owner.Replace('2', 'A'))
        }) Require(SharedListManifest.Parse(Encoding.UTF8.GetBytes(malformed)) == null, "Noncanonical manifest accepted");
        Require(SharedListManifest.Parse(new byte[] { 0xff }) == null, "Invalid UTF8");
        Require(SharedListManifest.Parse(new byte[257]) == null, "Oversized input");
        var pin = new SharedListPin(scope, actor, live, manifest);
        var edit = new SharedListObservation(scope, actor, live, SharedListRole.Editor, true, true, true);
        Require(SharedListBinding.Decide(pin, manifest, edit, live) == SharedListAccess.ReadWrite, "Proven editor");
        var viewer = new SharedListObservation(scope, actor, live, SharedListRole.Viewer, true, true, true);
        Require(SharedListBinding.Decide(pin, manifest, viewer, live) == SharedListAccess.ReadOnly, "Viewer cannot write");
        var noAtomic = new SharedListObservation(scope, actor, live, SharedListRole.Editor, true, true);
        Require(SharedListBinding.Decide(pin, manifest, noAtomic, live) == SharedListAccess.ReadOnly, "Unknown atomic capability");
        foreach (var proof in new[] {
            null, new SharedListObservation(scope, actor, live, SharedListRole.Editor),
            new SharedListObservation(scope, actor, live, SharedListRole.Editor, true, false, true),
            new SharedListObservation(scope, actor, live, SharedListRole.Owner, true, true, true),
            new SharedListObservation(scope, actor, live, (SharedListRole)19, true, true, true),
            new SharedListObservation(scope, owner, live, SharedListRole.Owner, true, true, true),
            new SharedListObservation("fixture:folder-B", actor, live, SharedListRole.Editor, true, true, true)
        }) Require(SharedListBinding.Decide(pin, manifest, proof, live) == SharedListAccess.Refused, "Unproven or mismatched session");
        Require(SharedListBinding.Decide(pin, manifest, edit, "old-generation") == SharedListAccess.Refused, "Switch or revoke");
        var freshProof = new SharedListObservation(scope, actor, "new-generation", SharedListRole.Editor, true, true, true);
        Require(SharedListBinding.Decide(pin, manifest, freshProof, "new-generation") == SharedListAccess.Refused, "Pin must be independently renewed");
        Require(SharedListBinding.Decide(pin, new SharedListManifest(room, 2, owner), edit, live) ==
            SharedListAccess.Refused, "Unexpected epoch");
        Require(SharedListBinding.Decide(pin, new SharedListManifest(room, 1, actor), edit, live) ==
            SharedListAccess.Refused, "Owner replacement");
        Console.WriteLine("PASS shared list canonical manifest, isolated pin, role and capability gates.");
    }
}
