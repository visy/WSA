// Included by WinUAE's Win32 host. Use its embedded A500 samples for
// emulated drives. The drive mixer handles motor, seek and insert events.
#pragma once
#include "driveclick.h"

void wsa_drive_sound(bool enabled) {
    bool changed = false;
    for (auto& slot : changed_prefs.floppyslots) {
        if (slot.dfxtype == DRV_NONE || slot.dfxtype == DRV_FB) continue;
        const int sound = enabled ? 1 : 0;
        if (slot.dfxclick == sound) continue;
        slot.dfxclick = sound;
        changed = true;
    }
    if (!changed) return;
    set_config_changed();
    // Apply on this frame. Initializing the mixer clears motor state, so
    // resume a running internal drive without waiting for another spin-up.
    // External drive LEDs can also signal select with the motor stopped.
    driveclick_check_prefs();
    write_log(_T("WSA drive sounds: %s\n"), !enabled ? _T("off") :
        driveclick_wave_initialized ? _T("A500 samples ready") : _T("unavailable"));
    if (enabled && driveclick_wave_initialized && gui_data.drives[0].drive_motor &&
        currprefs.floppyslots[0].dfxclick == 1)
        driveclick_motor(0, 1);
}
