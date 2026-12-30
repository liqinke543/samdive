using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
namespace Samdive;

// The native ticket gate is taken only from the application directory, and only after the file
// passed the checks below against the digest recorded by the build. Anything else fails closed:
// no name-based search, no retry, no approval.
public static class Gate {
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int Entry(ref Ticket pending,in Ticket current,long now,int approved);
    static readonly object sync=new();
    static Entry? entry;
    static bool decided;
    static string? file, digest;
    public static string? Loaded {get;private set;}
    static string Recorded()=>typeof(Gate).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(x=>x.Key=="GateHash")?.Value ?? "";
    // Synthetic tests bind one published DLL and an independently computed digest before first use.
    internal static void Use(string path,string sha256) {
        lock(sync) {
            if(decided) throw new InvalidOperationException();
            file=Path.GetFullPath(path); digest=sha256;
        }
    }
    // Decision taken before anything is mapped: exact digest, x64 PE32+ image, DLL.
    public static bool Acceptable(Stream image,string expected) {
        try {
            if(expected.Length!=64 || !image.CanSeek || image.Length is <=0 or >4194304) return false;
            image.Position=0;
            if(!string.Equals(Convert.ToHexString(SHA256.HashData(image)),expected,StringComparison.OrdinalIgnoreCase)) return false;
            image.Position=0;
            using var pe=new PEReader(image,PEStreamOptions.LeaveOpen);
            var headers=pe.PEHeaders;
            return headers.IsDll && headers.CoffHeader.Machine==Machine.Amd64 && headers.PEHeader?.Magic==PEMagic.PE32Plus;
        } catch { return false; }
    }
    static Entry? Resolve() {
        lock(sync) {
            if(decided) return entry;
            decided=true;
            try {
                string path=file ?? Path.Combine(AppContext.BaseDirectory,"SamdiveGate.dll");
                // The checked file stays open, denying writers, until the loader has mapped it.
                using var image=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(!Acceptable(image,digest ?? Recorded())) return null;
                nint module=NativeLibrary.Load(path);
                if(Marshal.SizeOf<Ticket>()!=48 || !NativeLibrary.TryGetExport(module,"redeem",out nint address)) return null;
                entry=Marshal.GetDelegateForFunctionPointer<Entry>(address);
                Loaded=path;
            } catch { entry=null; }
            return entry;
        }
    }
    internal static int Redeem(ref Ticket pending,in Ticket current,long now,int approved) {
        var call=Resolve();
        if(call==null) { pending=default; return 0; }
        return call(ref pending,in current,now,approved);
    }
}
