namespace Samdive;

public sealed record Secret(string Resource,string User);
// System credential facility. A secret value crosses this boundary only in Add and Reveal.
public interface IVault {
    // Package-private write-ahead flag. A failed settings read must throw, never mean false.
    bool Unresolved {get;set;}
    // Null means absent. An unavailable settings store must throw.
    string? Owner {get;}
    string? Claim();
    IReadOnlyList<Secret> List(); // names for Keyring.Resource only, never values
    string Reveal(Secret entry);
    void Add(Secret entry,string value);
    void Remove(Secret entry);
    // Private, non-secret pointer to the entry in use. It is a name derived from Owner, never a value.
    string? Active {get;}
    void Activate(string? user);
    // Private record of the entry names this installation created. A name is recorded before
    // its entry is written and dropped only after the entry is proven gone.
    IReadOnlyList<string> Enlisted {get;}
    void Enlist(string user);
    void Delist(string user);
}
// Reference to the one stored key this installation created itself. Entries that share the
// resource name but not the owner marker are foreign: never read, replaced or deleted.
// Nothing here writes the value to a file, a setting or a log.
//
// An entry is this installation's own only when its name has the exact form (owner tag, dot,
// 32 lowercase hex digits) and is in the private record. A name that merely looks alike is
// foreign: never read, never deleted.
//
// A save never touches the key in use until the new one exists: it writes a new entry, confirms
// it, switches the private pointer and only then removes older owned entries. Any failure before
// the switch leaves the previous key and pointer exactly as they were.
public sealed class Keyring(IVault vault) {
    public const string Resource="Samdive.DeepSeek";
    // Ambiguous: owned entries exist but none is confirmed as the one in use. Such entries are
    // never read. They carry this installation's marker, so they may still be removed.
    public enum State { Unavailable, Missing, Stored, Ambiguous }
    public enum Saved { Clean, Leftover }
    // Changes on every save or removal, so work prepared against an older key cannot be handed off.
    public long Revision {get;private set;}
    public int Foreign {get;private set;}
    // A key was typed but neither saved nor discarded. While this is set the stored key is not
    // read, so nothing can be checked or sent under the previous account by accident.
    public bool Pending {get;private set;}
    // The last save switched to the new key but could not remove an older owned entry.
    public bool Leftover {get;private set;}
    public const int Capacity=16;
    // In-memory protection also covers a failed attempt to persist the journal.
    bool blocked;
    string? readSlot;
    public bool Doubt {
        get { try { return blocked || vault.Unresolved; } catch { return true; } }
        private set => blocked=value;
    }
    // A previously interrupted mutation is not resolved by another failed save.
    bool BeginChange() {
        Revision++;
        readSlot=null;
        bool prior=blocked;
        blocked=true;
        try {
            prior |= vault.Unresolved;
            vault.Unresolved=true;
            if(!vault.Unresolved) throw new ServiceError(Fault.Login);
            return prior;
        } catch { throw new ServiceError(Fault.Login); }
    }
    void Commit() {
        try {
            vault.Unresolved=false;
            if(vault.Unresolved) throw new ServiceError(Fault.Login);
        } catch {
            // A write may have taken effect even if its acknowledgement was lost.
            try { vault.Unresolved=true; } catch { }
            throw new ServiceError(Fault.Login);
        }
        blocked=false;
    }
    public bool CanDeliver() {
        try {
            if(Pending || Doubt || readSlot==null) return false;
            var owner=vault.Owner;
            return Current(Mine(owner),owner)?.User==readSlot && !Doubt;
        } catch { return false; }
    }
    public void Typed()=>Pending=true;
    public void Discard()=>Pending=false;
    static bool Hex(string text)=>text.Length==32 && text.All(c=>c is >='0' and <='9' or >='a' and <='f');
    // Exact name form of an entry created here. Length and prefix alone are not enough.
    public static bool Slot(string? user,string? owner)=>user!=null && owner!=null && Hex(owner) && user.Length==65 &&
        user.StartsWith(owner+".",StringComparison.Ordinal) && Hex(user[33..]);
    List<Secret> Mine(string? owner) {
        var all=vault.List();
        bool known=owner!=null && Hex(owner);
        var enlisted=known ? vault.Enlisted : Array.Empty<string>();
        // The entry named by the bare tag is what earlier versions wrote; the tag itself is its record.
        var mine=all.Where(x=>known && (x.Resource==Resource && x.User==owner || x.Resource==Resource && Slot(x.User,owner) && enlisted.Contains(x.User))).ToList();
        Foreign=all.Count-mine.Count;
        return mine;
    }
    Secret? Current(List<Secret> mine,string? owner) {
        string? slot=vault.Active;
        return owner!=null && slot!=null && Slot(slot,owner) ? mine.SingleOrDefault(x=>x.User==slot) : null;
    }
    public State Status() {
        try {
            string? owner=vault.Owner;
            var mine=Mine(owner);
            if(vault.Unresolved) return State.Ambiguous;
            return Doubt ? State.Ambiguous : Current(mine,owner)!=null ? State.Stored : mine.Count==0 ? State.Missing : State.Ambiguous;
        } catch { Foreign=0; return State.Unavailable; }
    }
    public static bool WellFormed(string? value)=>value is {Length:>=8 and <=512} && value.All(c=>c>' ' && c<127);
    public string Take() {
        readSlot=null;
        if(!Pending && !Doubt) {
            try {
                string? owner=vault.Owner;
                if(Current(Mine(owner),owner) is Secret entry && !Doubt && vault.Reveal(entry) is string value && WellFormed(value)) {
                    readSlot=entry.User;
                    if(CanDeliver()) return value;
                }
            } catch { }
        }
        throw new ServiceError(Fault.Login);
    }
    void DropEmpty(string user) {
        if(vault.List().Any(x=>x.Resource==Resource && x.User==user)) throw new ServiceError(Fault.Login);
        vault.Delist(user);
        if(vault.Enlisted.Contains(user)) throw new ServiceError(Fault.Login);
    }
    void Prune(string? owner,List<Secret> mine) {
        foreach(var name in vault.Enlisted.ToArray())
            if(Slot(name,owner) && !mine.Any(x=>x.User==name)) DropEmpty(name);
    }
    int Sweep(IEnumerable<Secret> entries,out bool complete) {
        int removed=0; complete=true;
        foreach(var entry in entries) {
            try { vault.Remove(entry); removed++; } catch { complete=false; continue; }
            try { DropEmpty(entry.User); } catch { complete=false; }
        }
        return removed;
    }
    public Saved Save(string value) {
        if(!WellFormed(value)) throw new ArgumentException("format");
        bool prior=BeginChange();
        Secret? fresh=null; string? previous=null; bool switching=false;
        List<Secret> older;
        try {
            string owner=vault.Owner ?? vault.Claim() ?? throw new ServiceError(Fault.Login);
            if(!Hex(owner)) throw new ServiceError(Fault.Login);
            older=Mine(owner);
            previous=vault.Active;
            Prune(owner,older);
            if(vault.Enlisted.Count>=Capacity) throw new ServiceError(Fault.Login);
            var name=owner+"."+Guid.NewGuid().ToString("N");
            // Recorded first, and the record confirmed, so no entry of ours exists unrecorded.
            vault.Enlist(name);
            if(!vault.Enlisted.Contains(name)) throw new ServiceError(Fault.Login);
            fresh=new(Resource,name);
            vault.Add(fresh,value);
            // Confirm the new reference exists exactly once before anything points at it.
            if(Mine(owner).Count(x=>x==fresh)!=1) throw new ServiceError(Fault.Login);
            switching=true;
            vault.Activate(fresh.User);
            if(vault.Active!=fresh.User) throw new ServiceError(Fault.Login);
        } catch {
            // The key that was in use before is never deleted on this path. The entry created
            // here is withdrawn only when the pointer is read back as not naming it. If the
            // switch had started and the pointer cannot be proven restored, the new entry may
            // be the one in use, so it stays and the state is marked as in doubt.
            bool restored=!switching;
            if(switching) {
                try { vault.Activate(previous); } catch { }
                try { restored=vault.Active==previous; } catch { }
            }
            if(!restored) Doubt=true;
            else if(fresh!=null) {
                try { vault.Remove(fresh); } catch { }
                // The record goes only once the entry is proven gone.
                try { if(!vault.List().Any(x=>x==fresh)) vault.Delist(fresh.User); } catch { }
            }
            if(restored && !prior) Commit();
            throw new ServiceError(Fault.Login);
        }
        // The new key is in use. Older owned entries are now leftovers and are never read again.
        Sweep(older,out bool complete);
        try {
            var confirmed=vault.Owner;
            if(vault.Active!=fresh.User || Current(Mine(confirmed),confirmed)!=fresh) throw new ServiceError(Fault.Login);
            Commit();
        } catch { throw new ServiceError(Fault.Login); }
        Pending=false;
        Leftover=!complete;
        return complete ? Saved.Clean : Saved.Leftover;
    }
    public int Remove() {
        BeginChange();
        try {
            var owner=vault.Owner;
            var mine=Mine(owner);
            // Clear the pointer first, and confirm it, so a partly removed set can never be read.
            vault.Activate(null);
            if(vault.Active!=null) throw new ServiceError(Fault.Login);
            int removed=Sweep(mine,out bool complete);
            if(!complete) throw new ServiceError(Fault.Login);
            var remaining=Mine(owner);
            if(remaining.Count!=0 || vault.Active!=null) throw new ServiceError(Fault.Login);
            Prune(owner,remaining);
            Commit();
            Leftover=false;
            return removed;
        } catch(Exception e) when(e is not ServiceError) { throw new ServiceError(Fault.Login); }
    }
}
