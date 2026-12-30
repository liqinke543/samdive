#include <cstdint>
#ifdef _WIN32
#define API extern "C" __declspec(dllexport)
#else
#define API extern "C"
#endif
// Serialized by the UI dispatcher. Every decision (even a mismatch) burns the ticket.
struct Ticket {
    int64_t epoch, frame, window, control, issued, serial;
};
API int redeem(Ticket* pending, const Ticket* current, int64_t now, int approved) {
    if (!pending) return 0;
    const Ticket p = *pending;
    *pending = {};
    return approved == 1 && current && p.serial > 0 && p.serial == current->serial &&
        p.epoch > 0 && p.epoch == current->epoch && p.frame > 0 && p.frame == current->frame &&
        p.window && p.window == current->window && p.control == 1 && current->control == 1 &&
        p.issued >= 0 && p.issued == current->issued && now >= p.issued && now-p.issued < 30000;
}
