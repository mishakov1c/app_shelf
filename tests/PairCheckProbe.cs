// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AppShelf.Shopping;

internal static class PairCheckProbe
{
    const string Code = "001234567890";
    const string Root = "https://webdav.cloud.mail.ru/";
    const string Folder = Root + "AS-Test-" + Code + "/";
    private sealed class Mock
    {
        internal readonly Dictionary<string, byte[]> Data = new Dictionary<string, byte[]>();
        internal int Writes, Calls;
        internal bool Current = true, Deny, BadCollision, Change, Lose, DenyAfterWrite;
        internal PairCheck Session()
        {
            return new PairCheck(Root + "personal", Code, () => Current, Send);
        }
        private PairCheck.Response Send(string verb, Uri uri, Uri dest, byte[] bytes)
        {
            Calls++;
            Check(uri.AbsoluteUri.StartsWith(Folder, StringComparison.Ordinal), "scope");
            string name = uri.AbsoluteUri.Substring(Folder.Length);
            Check(!name.Contains("/") && name.EndsWith(".txt"), "flat path");
            Check((verb == "MOVE") == (dest != null), "destination");
            if (Change) Current = false;
            if (Deny) return new PairCheck.Response(403, null);
            if (verb == "GET")
            {
                byte[] body;
                return Data.TryGetValue(name, out body) ? new PairCheck.Response(200, body) : new PairCheck.Response(404, null);
            }
            Writes++;
            if (verb == "PUT")
            {
                Check(name.StartsWith("s-") && name.Length == 38 && !Data.ContainsKey(name), "fresh staging only");
                Data.Add(name, bytes);
                return new PairCheck.Response(201, null);
            }
            Check(verb == "MOVE" && dest.AbsoluteUri.StartsWith(Folder, StringComparison.Ordinal), "move scope");
            string target = dest.AbsoluteUri.Substring(Folder.Length);
            if (Data.ContainsKey(target))
            {
                if (BadCollision) Data[target] = Data[name]; // lies about Overwrite:F
                return new PairCheck.Response(412, null);
            }
            Data.Add(target, Data[name]); Data.Remove(name);
            if (target == "milk.txt" && DenyAfterWrite) Deny = true;
            if (target == "bread.txt" && Lose) return new PairCheck.Response(503, null);
            return new PairCheck.Response(201, null);
        }
    }
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }
    private static void Expect(PairCheck.Failure reason, Action run)
    {
        try { run(); }
        catch (PairCheck.Problem p) { if (p.Reason == reason) return; throw; }
        throw new Exception("Expected " + reason);
    }
    public static void Main()
    {
        foreach (string invalid in new[] { "", "../012345678", "12345678901/", "１２３４５６７８９０１２", Code + "\n" })
            Check(!PairCheck.Valid(invalid), "invalid code");
        foreach (string source in new[] { "http://webdav.cloud.mail.ru/p", Root, Root + "AS-test-" + Code + "/files",
            Root + "AS-Test-%30" + Code.Substring(1), "https://webdav.cloud.mail.ru.example/p",
            "https://user@webdav.cloud.mail.ru/p", Root + "p?secret" })
            Expect(PairCheck.Failure.Connection, () => new PairCheck(source, Code, null, null));

        var server = new Mock();
        PairCheck owner = server.Session(), guest = server.Session();
        Expect(PairCheck.Failure.Missing, () => guest.Run(PairCheck.Operation.Egg));
        Check(server.Writes == 0, "guest cannot initialize");
        Check(!owner.Run(PairCheck.Operation.Start).Any(x => x), "empty");
        Check(Encoding.ASCII.GetString(server.Data["pair-v1.txt"]) == "AS-TEST-1 001234567890 ready", "wire marker");
        Check(owner.Run(PairCheck.Operation.Egg).SequenceEqual(new[] { true, false, false }), "first mark");
        Check(Encoding.ASCII.GetString(server.Data["egg.txt"]) == "AS-TEST-1 001234567890 egg", "wire flag");
        int writes = server.Writes;
        Check(guest.Run(PairCheck.Operation.Refresh)[0] && guest.Run(PairCheck.Operation.Egg)[0], "other device");
        Check(server.Writes == writes, "refresh and duplicate never write");
        byte[] original = server.Data["egg.txt"];
        server.Data.Remove("egg.txt");
        Expect(PairCheck.Failure.Unexpected, () => guest.Run(PairCheck.Operation.Milk, new[] { true, false, false }));
        Check(server.Writes == writes, "missing existing flag must stop a write");
        server.Data["egg.txt"] = original;
        server.BadCollision = true;
        Expect(PairCheck.Failure.Collision, () => guest.Run(PairCheck.Operation.Milk));
        Check(!server.Data.ContainsKey("milk.txt"), "unsafe move");
        server.BadCollision = false;
        server.DenyAfterWrite = true;
        Expect(PairCheck.Failure.Permission, () => guest.Run(PairCheck.Operation.Milk));
        writes = server.Writes;
        Expect(PairCheck.Failure.Permission, () => guest.Run(PairCheck.Operation.Bread));
        Check(server.Writes == writes && !server.Data.ContainsKey("bread.txt"), "access denied");
        server.Deny = false;
        Check(owner.Run(PairCheck.Operation.Refresh).SequenceEqual(new[] { true, true, false }), "refresh after lost access");
        server.Lose = true;
        Expect(PairCheck.Failure.Network, () => owner.Run(PairCheck.Operation.Bread));
        writes = server.Writes;
        Check(owner.Run(PairCheck.Operation.Bread).All(x => x) && server.Writes == writes, "recover from lost reply");
        server.Data["egg.txt"] = Encoding.ASCII.GetBytes("unrecognized");
        Expect(PairCheck.Failure.Unexpected, () => guest.Run(PairCheck.Operation.Egg));
        Check(server.Writes == writes, "preserve unrecognized file");
        server.Change = true;
        int requests = server.Calls;
        Expect(PairCheck.Failure.Changed, () => guest.Run(PairCheck.Operation.Refresh));
        Expect(PairCheck.Failure.Changed, () => guest.Run(PairCheck.Operation.Start));
        Check(server.Calls == requests + 1, "stop after connection change");
        Console.WriteLine("PASS LIST-003 isolated Mail.ru test protocol, access changes, conflicts and retry");
    }
}
