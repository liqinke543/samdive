namespace Samdive;

public sealed record Secret(string Resource,string User);
// System credential facility. A secret value crosses this boundary only in Add and Reveal.
public interface IVault {
    // Random non-secret marker kept in the app's private settings. Null when it cannot be confirmed.
    string? Owner {get;}
    string? Claim();
    IReadOnlyList<Secret> List(); // names for Keyring.Resource only, never values
    string Reveal(Secret entry);
    void Add(Secret entry,string value);
    void Remove(Secret entry);
}
// Reference to the one stored key this installation created itself. Entries that share the
// resource name but not the owner marker are foreign: never read, replaced or deleted.
// Nothing here writes the value to a file, a setting or a log.
public sealed class Keyring(IVault vault) {
    public const string Resource="Samdive.DeepSeek";
    public enum State { Unavailable, Missing, Stored, Ambiguous }
    // Changes on every save or removal, so work prepared against an older key cannot be handed off.
    public long Revision {get;private set;}
    public int Foreign {get;private set;}
    List<Secret> Mine(string? owner) {
        var all=vault.List();
        var mine=all.Where(x=>owner!=null && x.Resource==Resource && x.User==owner).ToList();
        Foreign=all.Count-mine.Count;
        return mine;
    }
    public State Status() {
        try {
            return Mine(vault.Owner).Count switch {0=>State.Missing,1=>State.Stored,_=>State.Ambiguous};
        } catch { Foreign=0; return State.Unavailable; }
    }
    public static bool WellFormed(string? value)=>value is {Length:>=8 and <=512} && value.All(c=>c>' ' && c<127);
    public string Take() {
        try {
            var mine=Mine(vault.Owner);
            if(mine.Count==1 && vault.Reveal(mine[0]) is string value && WellFormed(value)) return value;
        } catch { }
        throw new ServiceError(Fault.Login);
    }
    public void Save(string value) {
        if(!WellFormed(value)) throw new ArgumentException("format");
        Revision++;
        try {
            string owner=vault.Owner ?? vault.Claim() ?? throw new ServiceError(Fault.Login);
            foreach(var old in Mine(owner)) vault.Remove(old);
            vault.Add(new(Resource,owner),value);
            if(Mine(owner).Count!=1) throw new ServiceError(Fault.Login);
        } catch(Exception e) when(e is not ServiceError) { throw new ServiceError(Fault.Login); }
    }
    public int Remove() {
        Revision++;
        try {
            var mine=Mine(vault.Owner);
            foreach(var entry in mine) vault.Remove(entry);
            return mine.Count;
        } catch(Exception e) when(e is not ServiceError) { throw new ServiceError(Fault.Login); }
    }
}
