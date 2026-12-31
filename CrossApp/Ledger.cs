using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Samdive.CrossApp;

// The only thing the supervisor keeps on disk: runs whose clean end was not
// proven. One file, only ever appended to.
//
//   open <run>                        written and read back before a launch
//   seal <kind> <length> <digest>     covers every byte before it. "stopped" is
//                                     the record of a stop that left nothing
//                                     behind, "unstarted" that of a stop during the
//                                     pause, "cleared" the word of the user
//   fail <id>                         a seal before it did not go through
//   halt <id>                         a stop during the pause, on top of an alarm.
//                                     It is no seal, so the alarm stands
//
// The file is settled when it is empty or its last line is a seal over exactly
// what stands before it. Everything else blocks: an open run, half a line,
// foreign bytes, an edit, a file that cannot be read. Nothing is parsed.
//
// Settled means "no alarm". It never means "go": no content of this file, and
// no older copy of it, starts anything. Every supervisor begins paused, and
// that is not written down anywhere.
//
// A failure is not forgotten. Once this instance has seen an alarm, only a
// proven Clear() ends it, however the next read turns out. Once a read or a
// seal has failed, this instance never reads "stopped" again.
sealed class Ledger : IDisposable {
    internal enum Reading { Settled, Open }
    // The most that is ever read. A run needs less than Room to be closed.
    internal const int Most=4*1024*1024, Room=1024;
    // The lowest-level primitives. Tests wrap these on real directories to
    // observe or interrupt them. Nothing here is replaced by a stand-in.
    internal sealed class Disk {
        // Held for the whole run. Read access without delete sharing, so the
        // directory and every ancestor stay where they are while it is open.
        public Func<string,SafeFileHandle> Open=path=>CreateFileW(path,1,3,0,3,0x02000000,0);
        public Func<SafeFileHandle,string> Final=Resolve;
        public Func<string,bool> Guarded=Private;
        // The one writer. Others may read. A second writer, a rename and a
        // deletion are refused by the system for as long as this is open.
        public Func<string,FileStream> Hold=path=>
            new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read,1,FileOptions.WriteThrough);
        public Func<FileStream,byte[]> Load=Whole;
        public Action<FileStream,byte[]> Write=(file,bytes)=>file.Write(bytes,0,bytes.Length);
        public Action<FileStream> Sync=file=>file.Flush(true);
    }
    // The size is checked before anything is allocated or read.
    static byte[] Whole(FileStream file) {
        long size=file.Length;
        if (size>Most) throw new IOException();
        var bytes=new byte[(int)size];
        file.Position=0;
        file.ReadExactly(bytes);
        return bytes;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern SafeFileHandle CreateFileW(string name,uint access,uint share,nint security,uint disposition,uint flags,nint template);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle file,StringBuilder path,uint size,uint flags);
    // Where the open handle really leads, with every link on the way resolved.
    static string Resolve(SafeFileHandle handle) {
        var text=new StringBuilder(1024);
        uint used=GetFinalPathNameByHandleW(handle,text,1024,0);
        if (used is 0 or >=1024) throw new IOException();
        string path=text.ToString();
        if (!path.StartsWith(@"\\?\",StringComparison.Ordinal) || path.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase))
            throw new IOException();
        return path[4..];
    }
    // Owned by this user or the system, and not writable by any broad group.
    static bool Private(string path) {
        var rules=new DirectoryInfo(path).GetAccessControl();
        using var self=WindowsIdentity.GetCurrent();
        bool Own(IdentityReference? who) => who is SecurityIdentifier sid && (sid.Equals(self.User) ||
            sid.IsWellKnown(WellKnownSidType.LocalSystemSid) || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
        bool Broad(IdentityReference who) => who is SecurityIdentifier sid && (sid.IsWellKnown(WellKnownSidType.WorldSid) ||
            sid.IsWellKnown(WellKnownSidType.AuthenticatedUserSid) || sid.IsWellKnown(WellKnownSidType.BuiltinUsersSid) ||
            sid.IsWellKnown(WellKnownSidType.BuiltinGuestsSid) || sid.IsWellKnown(WellKnownSidType.AnonymousSid));
        if (!Own(rules.GetOwner(typeof(SecurityIdentifier)))) return false;
        const FileSystemRights change=FileSystemRights.Write|FileSystemRights.Delete|FileSystemRights.DeleteSubdirectoriesAndFiles|
            FileSystemRights.ChangePermissions|FileSystemRights.TakeOwnership;
        foreach (FileSystemAccessRule rule in rules.GetAccessRules(true,true,typeof(SecurityIdentifier)))
            if (rule.AccessControlType==AccessControlType.Allow && (rule.FileSystemRights&change)!=0 && Broad(rule.IdentityReference)) return false;
        return true;
    }
    readonly string place;
    readonly Disk disk;
    SafeFileHandle? pin;
    FileStream? file;
    byte[]? mine; // everything up to and including this run's open line
    bool used;
    bool alarmed;  // an alarm was read here and has not been cleared here
    bool doubtful; // a read or a seal failed here. Final for this instance.
    // One operation at a time. Callers may give up waiting, the disk does not.
    readonly object turn=new();
    internal const string Unread="unread";
    internal Ledger(string place,Disk disk) { this.place=place; this.disk=disk; }
    internal static string Name(string place) => Path.Combine(place,"supervisor.ledger");
    static bool Recoverable(Exception error) => error is IOException or UnauthorizedAccessException or
        System.Security.SecurityException or NotSupportedException or ArgumentException;
    static bool SamePath(string left,string right) => string.Equals(Path.TrimEndingDirectorySeparator(left),
        Path.TrimEndingDirectorySeparator(right),StringComparison.OrdinalIgnoreCase);
    public static string Home() {
        var root=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(root)) throw new IOException();
        return Directory.CreateDirectory(Path.Combine(root,"Samdive")).FullName;
    }
    static byte[] Seal(byte[] before,string kind) => Encoding.ASCII.GetBytes(
        "seal "+kind+" "+before.Length+" "+Convert.ToHexString(SHA256.HashData(before))+"\n");
    static bool Settled(byte[] all) {
        if (all.Length==0) return true;
        if (all[^1]!=(byte)'\n') return false;
        int start=all.AsSpan(0,all.Length-1).LastIndexOf((byte)'\n')+1;
        byte[] before=all[..start];
        var last=all.AsSpan(start);
        return last.SequenceEqual(Seal(before,"stopped")) || last.SequenceEqual(Seal(before,"unstarted")) ||
            last.SequenceEqual(Seal(before,"cleared"));
    }
    // Pins and checks the directory, then takes the file. Throws when either
    // is unavailable. Something else in the file's place is left alone and
    // reads as a block.
    internal void Take() {
        if (used) throw new IOException();
        used=true;
        if (!Path.IsPathFullyQualified(place)) throw new IOException();
        pin=disk.Open(place);
        if (pin.IsInvalid || !SamePath(disk.Final(pin),place) || !disk.Guarded(place)) throw new IOException();
        string path=Name(place);
        if (Directory.Exists(path) || File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return;
        file=disk.Hold(path);
    }
    byte[]? Content() {
        try { if (file!=null) return disk.Load(file); }
        catch (Exception error) when (Recoverable(error)) { }
        doubtful=true;
        return null;
    }
    static Reading Judge(byte[]? all) =>
        all!=null && all.Length<=Most-Room && Settled(all) ? Reading.Settled : Reading.Open;
    internal Reading Look() => See().Found;
    // What stands there, and which content that was said about.
    internal (Reading Found,string Mark) See() {
        lock (turn) {
            var all=Content();
            if (Judge(all)==Reading.Open) alarmed=true;
            return (alarmed || doubtful ? Reading.Open : Reading.Settled,Mark(all));
        }
    }
    static string Mark(byte[]? all) => all==null ? Unread : Convert.ToHexString(SHA256.HashData(all));
    void Put(byte[] line) {
        file!.Seek(0,SeekOrigin.End);
        int half=line.Length/2;
        disk.Write(file,line[..half]);
        disk.Write(file,line[half..]);
        disk.Sync(file);
    }
    // A seal that did not go through may still stand there whole. The line added
    // here takes it back for every later reader. Should that fail as well, this
    // instance stays blocked all the same.
    bool Doubt() {
        doubtful=true;
        try { if (file!=null && file.Length<=Most) Put(Encoding.ASCII.GetBytes("\nfail "+Guid.NewGuid().ToString("N")+"\n")); }
        catch (Exception error) when (Recoverable(error)) { }
        return false;
    }
    // Counts only when everything read back is exactly what was there before
    // plus the new line.
    bool Append(byte[] before,byte[] line) {
        try { Put(line); }
        catch (Exception error) when (Recoverable(error)) { return false; }
        var after=Content();
        return after!=null && after.Length==before.Length+line.Length &&
            after.AsSpan(0,before.Length).SequenceEqual(before) && after.AsSpan(before.Length).SequenceEqual(line);
    }
    // Before a launch. False: do not launch.
    internal bool Begin() {
        lock (turn) {
            var before=Content();
            if (mine!=null || alarmed || doubtful || Judge(before)!=Reading.Settled) return false;
            byte[] line=Encoding.ASCII.GetBytes("open "+Guid.NewGuid().ToString("N")+"\n");
            if (!Append(before!,line)) return false;
            mine=before!.Concat(line).ToArray();
            return true;
        }
    }
    // The run could not be ended cleanly. Its open line blocks as it stands. This
    // says so in words, and holds whatever becomes of that line.
    internal bool Denounce() { lock (turn) return Doubt(); }
    // After a proven end, and only on top of this run's own open line. A
    // seal that is proven only after "until" came too late and is taken back.
    internal bool Settle(long until=long.MaxValue) {
        lock (turn) {
            var before=mine;
            mine=null;
            var now=Content();
            if (before==null || now==null || doubtful || !now.AsSpan().SequenceEqual(before) || Environment.TickCount64>=until) return false;
            return Append(before,Seal(before,"stopped")) && Environment.TickCount64<until || Doubt();
        }
    }
    // A stop during the pause. Nothing was started, and that goes on record. It
    // never ends an alarm: over a file that is not settled the line is no seal.
    // True only when nothing blocks and the line was read back.
    internal bool Rest() {
        lock (turn) {
            var before=Content();
            // Too long to be read as settled. Nothing is added.
            if (mine!=null || before==null || before.Length>Most-Room) return false;
            bool settled=Settled(before);
            byte[] line=settled ? Seal(before,"unstarted") :
                Encoding.ASCII.GetBytes((before[^1]==(byte)'\n' ? "" : "\n")+"halt "+Guid.NewGuid().ToString("N")+"\n");
            return (Append(before,line) || Doubt()) && settled && !alarmed && !doubtful;
        }
    }
    // The user has seen the alarm "seen" names, and no other. Whatever stands in
    // the file stays there and is covered by a new last line. This starts
    // nothing. A step that fails leaves the block, here and in the file.
    // "permit" runs what it is given under the lock of the stop, if the request
    // still holds there, and says whether it did. It is asked before anything is
    // written, and again for the one step that ends the block. A seal that was
    // written for a request that no longer held is taken back.
    internal bool Clear(string seen,Func<Action,bool>? permit=null) {
        permit??=step=>{ step(); return true; };
        lock (turn) {
            if (mine!=null || doubtful) return false;
            var before=Content();
            if (before==null) return Doubt();
            // Not what the user was shown. Nothing is written.
            if (Mark(before)!=seen || before.Length>Most-Room) return false;
            if (!permit(()=>{ })) return false;
            bool covered=Settled(before);
            if (!covered) {
                byte[] gap=before[^1]==(byte)'\n' ? [] : [(byte)'\n'];
                byte[] line=gap.Concat(Seal(before.Concat(gap).ToArray(),"cleared")).ToArray();
                // Covered, the file would be too long to be read as settled.
                if (before.Length+line.Length>Most-Room) return false;
                if (!Append(before,line) || Judge(Content())!=Reading.Settled) return Doubt();
            }
            return permit(()=>alarmed=false) || !covered && Doubt();
        }
    }
    // Takes nothing and changes nothing. A missing file holds no alarm.
    internal static Reading Peek(string place) {
        try {
            if (!File.Exists(Name(place)) && !Directory.Exists(Name(place))) return Reading.Settled;
            using var view=new FileStream(Name(place),FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
            return Judge(Whole(view));
        } catch (Exception error) when (Recoverable(error)) { return Reading.Open; }
    }
    // The path a directory handle really leads to. Used to name test stores.
    internal static string Canonical(string path) {
        var disk=new Disk();
        using var handle=disk.Open(path);
        if (handle.IsInvalid) throw new IOException();
        return disk.Final(handle);
    }
    public void Dispose() {
        file?.Dispose();
        file=null;
        pin?.Dispose();
    }
}
