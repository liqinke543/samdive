using System.Runtime.InteropServices;

namespace Samdive.CrossApp;

// Two different things the user can do to a running task, kept apart:
//  - touching the mouse or keyboard interrupts it. Nothing new starts until
//    a while after the last reported input, then the same run may go on;
//  - a full stop is final for this run. No later input, no waiting and no
//    call opens it again. The next run is a new supervisor, which is paused.
sealed class Attention(Func<long> clock) {
    internal const int QuietMs=3000;
    readonly object gate=new();
    long quiet=long.MinValue;
    bool stopped;
    // The wait counts from the last input. It is no deadline of a stop.
    internal void Touch() { if (!Stopped) Interlocked.Exchange(ref quiet,clock()+QuietMs); }
    // True for the one call that stopped it.
    internal bool Stop() {
        lock (gate) {
            if (stopped) return false;
            Volatile.Write(ref stopped,true);
            return true;
        }
    }
    // A suspended thread starts to run in here or not at all: either before the
    // stop, or never.
    internal bool Release(Func<bool> thaw) { lock (gate) return !stopped && thaw(); }
    internal bool Stopped => Volatile.Read(ref stopped);
    internal bool Interrupted => !Stopped && clock()<Interlocked.Read(ref quiet);
    internal bool Free => !Stopped && clock()>=Interlocked.Read(ref quiet);
}

// Esc twice in a row, by two separate presses. A key held down repeats and
// counts once. Any other key in between starts over.
sealed class StopKeys {
    internal const int GapMs=600;
    long first=-1;
    internal bool Escape(long tick,bool repeat) {
        if (repeat) return false;
        bool twice=first>=0 && tick-first<=GapMs;
        first=twice ? -1 : tick;
        return twice;
    }
    internal void Other() => first=-1;
}

// Ctrl+Shift+Period, also while another window has the focus. The system gives
// a combination to one program only, so Claim() can fail. The panel then says
// so and still hears the keys in its own window.
static class StopShortcut {
    internal const int Message=0x0312, Id=1;
    const uint Modifiers=0x4002|0x0004, Period=0xBE; // no repeat, Ctrl, Shift
    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint window,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint window,int id);
    internal static bool Claim(nint window) => RegisterHotKey(window,Id,Modifiers,Period);
    internal static void Release(nint window) => UnregisterHotKey(window,Id);
}
