using System;
using System.IO;
using System.Linq;
using AppShelf;
using AppShelf.Shopping;

internal static class ShoppingHttpsDavLab
{
    private const string Marker = "ph-space-v1.json";
    private const string StaticSpace = "12345678-1234-4123-8123-123456789abc";
    private const string LabList = "Android lab list";
    private const string LabItem = "Android lab item";
    private const string LabEdit = "Windows lab item";
    private static readonly string Proof = new string('a',64);

    private static void Check(bool ok,string label)
    { if(!ok) throw new InvalidDataException(label); }

    private static void Refuses(Action action,string label)
    {
        try { action(); }
        catch(IOException) { return; }
        throw new InvalidDataException(label);
    }

    private static void Bind(PersonalLists store,string space)
    {
        var old=store.Snapshot();
        Check(old.Link==null,"Profile was already opted in.");
        store.ChangeSync(b=>JournalLocal.Bind(b,space,Proof),true);
        Check(store.Snapshot().Link.Enabled,"Explicit lab opt-in failed.");
    }

    private static LocalBoard Sync(PersonalLists store,ShoppingSession session)
    {
        var before=store.Snapshot();
        Check(session.Matches(before.Link),"Synthetic binding changed.");
        var result=JournalLocal.Transfer(session.Folder,before.Link);
        session.Commit(()=>store.ChangeSync(b=>JournalLocal.Accept(b,before.Revision,result)));
        return store.Snapshot();
    }

    internal static void Run(string home,string endpoint,bool paired)
    {
        var parent=new ReminderWebDavObjectStore(endpoint,"sync-lab","synthetic-fixture-only");
        if(!paired)
        {
            Check(parent.ListNames().Count==0,"Synthetic parent is not empty.");
            parent.CreateIfAbsent(Marker,new ReminderSyncSpace { SpaceId=StaticSpace }.Encode());
        }
        string parentBytes=parent.Read(Marker);
        string space=ReminderSyncSpace.Decode(parentBytes).SpaceId;
        Check(paired||space==StaticSpace,"Unknown static marker.");
        var settings=new ReminderSyncSettings { Provider="webdav",FolderUrl=endpoint,Username="sync-lab",
            ProtectedPassword=ReminderSyncSecret.Protect("synthetic-fixture-only") };
        bool current=true;
        var folder=new ShoppingCloudFolder(settings,()=>current,
            ()=>ReminderSyncSpace.Decode(parent.Read(Marker)).SpaceId);
        Check(!folder.UsesVerifiedMailStage,"Loopback cannot qualify the Mail provider.");
        var session=new ShoppingSession(space,Proof,folder,operation=>{
            if(!current) throw new IOException("Synthetic connection changed.");
            operation();
        });
        if(!paired)
        {
            var seed=new PersonalLists(Path.Combine(home,"static-peer"));
            seed.Change(b=>{
                var list=new LocalList { Id=PersonalLists.Identity(),Title=LabList };
                list.Items.Add(new LocalItem { Id=PersonalLists.Identity(),Title=LabItem,Quantity="2 kg" });
                b.Lists.Add(list); b.SelectedId=list.Id;
            });
            Bind(seed,space);
            Check(Sync(seed,session).Link.Events.Count==2,"Wrong static peer output.");
        }
        string profile=Path.Combine(home,"windows-shopping");
        var store=new PersonalLists(profile);
        Bind(store,space);
        var imported=Sync(store,session);
        Check(imported.Link.Events.Count==2&&imported.Link.Events.All(e=>e.Confirmed)&&imported.Lists.Count==1,
            "Expected exactly two initial immutable events.");
        var listRow=imported.Lists.Single();
        var received=listRow.Items.Single();
        Check(listRow.Title==LabList&&received.Title==LabItem&&received.Quantity=="2 kg"&&!received.Purchased,
            "Wrong Android list/item data.");
        var oldInventory=folder.Inventory().ToDictionary(n=>n,n=>folder.Read(n,EventWire.MaxBytes));
        Check(oldInventory.Count==3&&oldInventory.ContainsKey(EventWire.Probe),"Missing create-only probe.");
        string existing=oldInventory.Keys.First(n=>n.StartsWith(EventWire.Prefix,StringComparison.Ordinal));
        Check(!folder.CreateIfAbsent(existing,EventWire.Utf8.GetBytes("forbidden overwrite"))&&
            folder.Read(existing,EventWire.MaxBytes).SequenceEqual(oldInventory[existing]),
            "Cloud accepted an overwrite of a committed event.");

        var stale=JournalLocal.Transfer(folder,imported.Link);
        current=false;
        store.Change(b=>{
            var item=b.Lists.Single(x=>x.Id==listRow.Id).Items.Single(x=>x.Id==received.Id);
            item.Title=LabEdit; item.Quantity="3 kg"; item.Purchased=true;
        });
        var reopened=new PersonalLists(profile);
        var pending=reopened.Snapshot();
        Check(pending.Link.Events.Count(e=>!e.Confirmed)==1,"Offline edit was not durably queued.");
        Refuses(()=>reopened.ChangeSync(b=>JournalLocal.Accept(b,imported.Revision,stale)),
            "A stale version replaced the pending local edit.");
        Refuses(()=>Sync(reopened,session),"Disconnected guarded transport acknowledged pending data.");
        Check(reopened.Snapshot().Link.Events.Count(e=>!e.Confirmed)==1,"Failed pass cleared durable pending work.");
        current=true;
        Check(folder.Inventory().SequenceEqual(oldInventory.Keys.OrderBy(x=>x,StringComparer.Ordinal)),
            "A failed or stale pass wrote to the server.");
        var sent=Sync(reopened,session);
        var edited=sent.Lists.Single().Items.Single();
        Check(edited.Id==received.Id&&edited.Title==LabEdit&&edited.Quantity=="3 kg"&&edited.Purchased&&
            sent.Link.Events.Count==3&&sent.Link.Events.All(e=>e.Confirmed),"Reconnect changed identity or acknowledgment state.");
        var names=folder.Inventory();
        Check(names.Count==4&&oldInventory.All(kv=>folder.Read(kv.Key,EventWire.MaxBytes).SequenceEqual(kv.Value)),
            "Reconnection published other changes or changed old objects.");
        string answer=names.Single(n=>!oldInventory.ContainsKey(n));
        var reply=EventWire.Read(answer,folder.Read(answer,EventWire.MaxBytes),space);
        var initial=oldInventory.Where(kv=>kv.Key!=EventWire.Probe)
            .Select(kv=>EventWire.Read(kv.Key,kv.Value,space)).Single(e=>e.Item==received.Id);
        Check(reply.List==listRow.Id&&reply.Item==received.Id&&reply.Parents.SequenceEqual(new[]{initial.Id}),
            "New Windows edit was not causally linked to the exact Android item.");
        Check(parent.Read(Marker)==parentBytes,"The parent reminder binding changed.");
        Sync(new PersonalLists(profile),session);
        Check(folder.Inventory().SequenceEqual(names),"Restart duplicated a personal list event.");
        Console.WriteLine("PASS actual Windows personal lists HTTPS: explicit opt-in, stale version refused, immutable bytes, pending/reconnect, exact causal edit, replay.");
    }
}
