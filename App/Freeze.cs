using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using WinRT;
namespace Samdive;
public static class Freeze {
    [ComImport,Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IItem {
        nint CreateForWindow(nint window,ref Guid iid);
    }
    [DllImport("d3d11")] static extern int D3D11CreateDevice(nint adapter,int type,nint module,uint flags,
        nint levels,uint count,uint sdk,out nint device,out int level,out nint context);
    [DllImport("d3d11")] static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgi,out nint device);
    static IDirect3DDevice Device() {
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(0,1,0,32,0,0,7,out var d,out _,out var ctx));
        nint dx=0,wr=0;
        try {
            var iid=new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d,ref iid,out dx));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dx,out wr));
            return MarshalInterface<IDirect3DDevice>.FromAbi(wr);
        } finally {
            if(wr!=0) Marshal.Release(wr);
            if(dx!=0) Marshal.Release(dx);
            Marshal.Release(ctx);
            Marshal.Release(d);
        }
    }
    // Returns the frame inside its lease. The buffer never travels as a bare array.
    public static async Task<FrameLease> One(Target target,CancellationToken token) {
        if(!GraphicsCaptureSession.IsSupported() || !Desktop.Valid(target)) throw new InvalidOperationException();
        var iid=new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        var pointer=GraphicsCaptureItem.As<IItem>().CreateForWindow(target.H,ref iid);
        GraphicsCaptureItem item;
        try { item=GraphicsCaptureItem.FromAbi(pointer); } finally { Marshal.Release(pointer); }
        var size=item.Size;
        if(size.Width<=0 || size.Height<=0 || (long)size.Width*size.Height>16000000) throw new InvalidOperationException();
        using var device=Device();
        using var pool=Direct3D11CaptureFramePool.CreateFreeThreaded(device,DirectXPixelFormat.B8G8R8A8UIntNormalized,1,size);
        using var session=pool.CreateCaptureSession(item);
        var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pool.FrameArrived+=(_,_)=>ready.TrySetResult(true);
        item.Closed+=(_,_)=>ready.TrySetCanceled();
        token.ThrowIfCancellationRequested();
        session.IsCursorCaptureEnabled=false;
        session.StartCapture();
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(4),token);
        using var frame=pool.TryGetNextFrame();
        if(frame==null || !size.Equals(frame.ContentSize) || !Desktop.Valid(target)) throw new InvalidOperationException();
        using var bitmap=await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface).AsTask(token);
        session.Dispose();
        token.ThrowIfCancellationRequested();
        using var stream=new InMemoryRandomAccessStream();
        var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,stream).AsTask(token);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync().AsTask(token);
        if(stream.Size>8000000) throw new InvalidOperationException();
        using var reader=new DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)stream.Size).AsTask(token);
        token.ThrowIfCancellationRequested();
        var bytes=new byte[(int)stream.Size];
        using var owned=new FrameLease(bytes);
        reader.ReadBytes(bytes);
        token.ThrowIfCancellationRequested();
        return owned.Pass();
    }
}
