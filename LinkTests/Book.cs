using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

// Part of two test programs: LinkTests, whose owned cases begin and end with it, and
// CrossApp, for case 29 of the supervisor (SupervisorCases.cs). Each makes the ledger
// itself, only where there is none, and removes the one it has made. So neither has to
// come before the other.

// The one ledger of this user, which the real supervisor writes. The file is made
// here, empty, before any case, and only if there is none. A ledger that was there, or
// that nobody can tell about, is left alone, and nothing runs.
//
// From its creation on it is held by a handle that lets others read and write and
// nobody rename, replace or remove it. That goes with the way the supervisor takes it
// (Ledger.cs, Hold): one writer, which lets others read. So what is read here is always
// that one file, and the place always leads to it. What cannot be told counts as "no":
// nothing is cleared then and nothing removed. Only at the very end, while the file is
// handed on to the handle that removes it, could somebody rename it (Drop). Cases that
// try the refusals do so on ledgers in a folder of their own, never on this one.
sealed class Book : IDisposable {
    internal const string Shown=@"%LOCALAPPDATA%\Samdive\supervisor.ledger";
    // The same as in Ledger.cs. What is longer than the one without the other is an alarm there.
    internal const int Most=4*1024*1024, Room=1024;
    internal static Book Real=null!;
    internal static int Begun; // the runs that a supervisor said it has resumed
    internal string Place;
    readonly SafeFileHandle held;
    readonly string mine;
    byte[] known=[]; // what stood in it behind the last case
    // The number Windows gave for a call here that failed and was not meant to. It is
    // for the log, as a number and no more. Nothing is decided by it.
    internal static int Odd;
    static void Tell() => Odd=Marshal.GetLastPInvokeError();
    internal static string Number => Odd==0 ? "" : " win32="+(uint)Odd;
    Book(string place,SafeFileHandle held) { Place=place; this.held=held; mine=Identity(held); }
    public void Dispose() => held.Dispose();
    // Whether something stands there. Only the two answers that say "no" count as no.
    internal static string State(string place) {
        try { File.GetAttributes(place); return "present"; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return "absent"; }
        catch (Exception) { return "unclear"; }
    }
    // Null once the ledger of this user is ours. Otherwise why nothing may run.
    internal static string? Take() {
        try {
            string root=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!Path.IsPathFullyQualified(root)) return "unclear";
            string? why=Make(Path.Combine(root,"Samdive","supervisor.ledger"),out var made);
            if (why==null) Real=made!;
            return why;
        } catch (Exception) { return "unclear"; }
    }
    // The handle comes from the creation itself (CREATE_NEW), which fails if somebody
    // has made one since. It reads, and shares reading and writing.
    internal static string? Make(string place,out Book? made) {
        made=null;
        try {
            string found=State(place);
            if (found!="absent") return found;
            Directory.CreateDirectory(Path.GetDirectoryName(place)!);
            var file=CreateFileW(place,0x80000000,3,0,1,0x80,0);
            if (file.IsInvalid) { Tell(); return "unclear"; }
            try { made=new Book(place,file); } catch (Exception) { file.Dispose(); throw; }
            return null;
        } catch (Exception) { return "unclear"; }
    }
    // Whether the place still leads to the file that was made. A link there is not followed.
    bool Leads() {
        using var seen=CreateFileW(Place,0x80,7,0,3,0x00200000,0);
        if (seen.IsInvalid) Tell();
        return !seen.IsInvalid && Identity(seen)==mine;
    }
    // Whether one who asks to write is refused now because of the sharing. That shows a
    // handle that does not share writing, as the one of the supervisor. It does not show whose.
    internal bool Written() {
        using var second=CreateFileW(Place,0x40000000,7,0,3,0x00200000,0);
        int error=Marshal.GetLastPInvokeError();
        if (second.IsInvalid && error!=32) Odd=error;
        return second.IsInvalid && error==32 && Leads();
    }
    // All of it, out of the held file. Null when it is longer than the supervisor would
    // still call settled, or does not come whole. Nothing longer is ever read or kept.
    internal byte[]? Read() => Whole(held);
    static byte[]? Whole(SafeFileHandle file) {
        long size=RandomAccess.GetLength(file);
        if (size>Most-Room) return null;
        byte[] all=new byte[(int)size];
        int at=0;
        while (at<all.Length) {
            int part=RandomAccess.Read(file,all.AsSpan(at),at);
            if (part<=0) return null;
            at+=part;
        }
        return RandomAccess.Read(file,new byte[1].AsSpan(),size)==0 ? all : null;
    }
    // The very file, and byte for byte this content.
    internal bool Holds(byte[]? all) => all!=null && Leads() && Read() is {} now && now.AsSpan().SequenceEqual(all);
    // Behind each case: its doing is added to what stood there. Before the next one, and
    // before the end, nothing else may have come to it.
    internal bool Note() {
        if (!Leads() || Read() is not {} now || !now.AsSpan().StartsWith(known)) return false;
        known=now;
        return true;
    }
    internal bool Still() => Holds(known);
    internal static string Mark(byte[] all) => Convert.ToHexString(SHA256.HashData(all));
    // One run was begun on top of "before", and nothing else was written.
    internal static bool Opened(byte[]? before,byte[]? after) => before!=null && after!=null &&
        after.AsSpan().StartsWith(before) && Regex.IsMatch(Encoding.ASCII.GetString(after[before.Length..]),@"\Aopen [0-9a-f]{32}\n\z");
    // No alarm, by the rule of the supervisor: these two are its own, word for word
    // (Ledger.cs). The last line is made again and compared, and never parsed.
    internal static byte[] Seal(byte[] before,string kind) => Encoding.ASCII.GetBytes(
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
    internal static bool Quiet(byte[]? all) => all!=null && all.Length<=Most-Room && Settled(all);
    // Removes the file, or says why it stays. It stays whenever a case has failed. It goes
    // only if the place still leads to it, nobody has written to it since the last case,
    // it holds no alarm, and it has as many runs in it as this suite began. The file is
    // handed on from handle to handle, each opened out of the one before while that is
    // still open, and never by its name. The last one lets nobody write any more. Between
    // the first and the last somebody could rename it or mark it for removal. Then the
    // last does not open, or the place leads elsewhere, and whatever is there stays.
    internal string Drop(int begun,bool clean) {
        if (!clean) return "kept after-a-failure";
        try {
            using var bridge=ReOpenFile(held,0x80000000,7,0);
            if (bridge.IsInvalid) { Tell(); return "kept unclear"; }
            if (Identity(bridge)!=mine) return "kept unclear";
            held.Dispose(); // it does not allow a removal, and the next one asks for that
            using (var last=ReOpenFile(bridge,0x80010000,1,0)) {
                if (last.IsInvalid) { Tell(); return "kept unclear"; }
                if (Identity(last)!=mine) return "kept unclear";
                bridge.Dispose();
                if (!Leads()) return "kept another-file";
                byte[]? all=Whole(last);
                if (all==null || !Quiet(all)) return "kept with-alarm";
                if (!all.AsSpan().SequenceEqual(known)) return "kept changed-since";
                if (Regex.Matches(Encoding.ASCII.GetString(all),"(?m)^open ").Count!=begun) return "kept with-other-runs";
                byte yes=1;
                if (!SetFileInformationByHandle(last,4,ref yes,1)) { Tell(); return "kept not-removable"; }
            }
            return State(Place)=="absent" ? "removed" : "kept not-removable";
        } catch (Exception) { return "kept unclear"; }
    }
    // The volume, the number of the file on it, and when it was made.
    static string Identity(SafeFileHandle file) {
        var facts=new uint[13]; // BY_HANDLE_FILE_INFORMATION
        if (!GetFileInformationByHandle(file,facts)) { Tell(); throw new IOException(); }
        return $"{facts[7]:X8}-{facts[11]:X8}{facts[12]:X8}-{facts[2]:X8}{facts[1]:X8}";
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string name,uint access,uint share,nint security,uint disposition,uint flags,nint template);
    [DllImport("kernel32.dll",SetLastError=true)] static extern SafeFileHandle ReOpenFile(SafeFileHandle file,uint access,uint share,uint flags);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetFileInformationByHandle(SafeFileHandle file,[Out] uint[] facts);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,ref byte value,uint size);
}
