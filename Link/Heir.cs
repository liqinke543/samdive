using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Samdive.Link;

// What the main application hands to a supervisor it creates: a real handle to the
// application itself, that can wait and query and nothing else. The supervisor
// knows its owner by it, and ends when the owner is gone.
//
// Cage.Start() passes this one handle through the list of inherited handles, and
// no other. Its number goes into the environment of the new process, which holds
// what is named here and nothing of our own environment.
//
// Make it right before the start and close it right behind. As long as it is open,
// a process that other code starts with every inheritable handle gets it as well.
public sealed class Heir : IDisposable {
    internal const string Name="SAMDIVE_PATRON";
    internal const uint Watch=0x00101000; // SYNCHRONIZE | QUERY_LIMITED_INFORMATION
    const string Library="kernel32.dll";
    [DllImport(Library)] static extern nint GetCurrentProcess();
    [DllImport(Library,SetLastError=true)]
    static extern bool DuplicateHandle(nint from,nint handle,nint to,out SafeFileHandle copy,uint access,bool inherit,uint options);

    readonly SafeFileHandle given;
    public Heir() {
        nint self=GetCurrentProcess();
        if (!DuplicateHandle(self,self,self,out given,Watch,true,0)) throw new Win32Exception();
    }
    internal SafeFileHandle Given => given;
    // In the order Windows expects. "runtime" is where .NET is installed, for a
    // supervisor that does not bring its own.
    public string[] Variables(string? runtime=null) {
        string windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string[] place=runtime==null ? [] : ["DOTNET_ROOT_X64="+runtime];
        return ["DOTNET_CLI_TELEMETRY_OPTOUT=1","DOTNET_EnableDiagnostics=0",..place,
            Name+"="+given.DangerousGetHandle(),"SystemRoot="+windows,"windir="+windows];
    }
    public void Dispose() => given.Dispose();
}
