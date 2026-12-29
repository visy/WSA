"""Capture the AROS pre-DOS machine, never a user's mounted filesystem."""
from pathlib import Path
import sys
from patch import insert

src = Path(sys.argv[1])
def change(name, *edits):
    path = src / (name + ".cpp")
    text = path.read_text(encoding="utf-8")
    for anchor, replacement in edits:
        text = insert(text, anchor, replacement)
    path.write_bytes(text.encode("utf-8"))

# Arm only after the last Zorro board. Miss the checkpoint rather than
# persisting any disk/application data if the ROM starts I/O before vblank.
change("expansion",
    ('static addrbank *expamem_init_last (void)\n{', '''static addrbank *expamem_init_last (void)
{
    extern void wsa_configured();
    wsa_configured();'''),
    ('expamem_board_pointer = ec->base;\n\t\t// Handle only IO boards',
     '''expamem_board_pointer = ec->base;
        // Generic UAE restore assumes the FS resident has already run.
        // Our checkpoint still needs its diagnostic ROM on the Zorro bus.
        extern bool wsa_resuming;
        if (wsa_resuming && ec->name && !_tcscmp(ec->name, _T("UAEFS")) &&
            ec->base >= 0xe90000 && ec->base < 0xf00000 && ec->size == 65536) {
            expamem_init_filesys(NULL);
            expamem_map_filesys(NULL);
            expamem_init_clear2();
        }
        // Handle only IO boards'''))

change("filesys",
    ('static struct fs_filehandle *fs_openfile (Unit *u, a_inode *aino, int flags)\n{', '''static struct fs_filehandle *fs_openfile (Unit *u, a_inode *aino, int flags)
{
    extern void wsa_app_read();
    if (u->ui.volname && !_tcsicmp(u->ui.volname, _T("App"))) wsa_app_read();'''),
    ('static uae_u32 REGPARAM2 filesys_diagentry (TrapContext *ctx)\n{', '''static uae_u32 REGPARAM2 filesys_diagentry (TrapContext *ctx)
{
    extern void wsa_boot_io();
    wsa_boot_io();'''),
    ('if (isrestore ())\n\t\treturn;\n\tload_injected_icons();', '''extern bool wsa_resuming;
    if (isrestore () && !wsa_resuming)
        return;
    load_injected_icons();'''),
    ('if (isrestore ()) {\n\t\tif (ui->unit_type == UNIT_CDFS)', '''extern bool wsa_resuming;
    if (isrestore () && !wsa_resuming) {
        if (ui->unit_type == UNIT_CDFS)'''))

change("disk",
    ('if (floppysupported)\n\t\t\t\t\tINTREQ_INT(12, 0);\n\t\t\t\tdone = 2;',
     '''if (floppysupported) {
                    INTREQ_INT(12, 0);
                    static bool wsa_logged;
                    if (!wsa_logged) {
                        extern void wsa_disk_read();
                        wsa_disk_read();
                        wsa_logged = true;
                        write_log(_T("WSA turbo floppy DMA: DF%d\\n"), dr);
                    }
                }
                done = 2;'''),
    ('void DSKLEN(uae_u16 v, int hpos)\n{', '''void DSKLEN(uae_u16 v, int hpos)
{
    extern void wsa_boot_io();
    if (v & 0x8000) wsa_boot_io();'''),
    ('_tcsncpy(changed_prefs.floppyslots[num].df, s, MAX_DPATH);', '''extern bool wsa_resuming;
    _tcsncpy(changed_prefs.floppyslots[num].df, wsa_resuming ? old : s, MAX_DPATH);'''),
    ('save_u32 (getadfcrc (drv));', '''extern bool wsa_capturing;
    save_u32 (wsa_capturing ? 0 : getadfcrc (drv));'''),
    ('save_path (usepath ? currprefs.floppyslots[num].df', '''save_path (usepath && !wsa_capturing ? currprefs.floppyslots[num].df'''),
    ('save_path_full(currprefs.floppyslots[num].df, SAVESTATE_PATH_FLOPPY);',
     'save_path_full(wsa_capturing ? _T("") : currprefs.floppyslots[num].df, SAVESTATE_PATH_FLOPPY);'))

# The FS and DSD chunks contain host paths, cached MFM tracks and handles.
# Leave those out, along with screenshots, logs and the CONF trailer.
change("savestate",
    ('restore_cpu_finish();\n\trestore_audio_finish();', '''restore_cpu_finish();
    if (wsa_resuming) write_log(_T("WSA CPU restored\\n"));
    restore_audio_finish();'''),
    ('void restore_state (const TCHAR *filename)\n{', '''bool wsa_resuming, wsa_capturing, wsa_warp_after_restore;
static bool wsa_armed, wsa_io, wsa_tracing;
static int wsa_resume_watch;
static TCHAR wsa_path[MAX_DPATH];

void wsa_boot_io() { wsa_io = true; wsa_resume_watch = 0; }

bool wsa_boot_tick()
{
    if (wsa_resume_watch > 0 && !--wsa_resume_watch) {
        write_log(_T("WSA boot watchdog: reset before DOS\\n"));
        wsa_armed = false;
        wsa_io = true;
        TCHAR file[MAX_DPATH];
        DWORD n = GetEnvironmentVariable(_T("WSA_BOOT_FAILED"), file, MAX_DPATH);
        if (n && n < MAX_DPATH) {
            HANDLE marker = CreateFile(file, GENERIC_WRITE, 0, NULL, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, NULL);
            if (marker != INVALID_HANDLE_VALUE) CloseHandle(marker);
        }
        return true;
    }
    return false;
}

void wsa_configured()
{
    if (wsa_io || wsa_armed || savestate_state) return;
    DWORD n = GetEnvironmentVariable(_T("WSA_BOOT_SAVE"), wsa_path, MAX_DPATH);
    wsa_armed = n && n < MAX_DPATH;
    if (wsa_armed) set_special(SPCFLAG_CHECK);
}

void wsa_trace_next_frame()
{
    if (wsa_armed && !wsa_io && !is_cpu_tracer())
        wsa_tracing = set_cpu_tracer(true);
}

void wsa_checkpoint()
{
    if (!wsa_armed) return;
    wsa_armed = false;
    if (!wsa_tracing) return;
    wsa_tracing = false;
    set_cpu_tracer(false);
    if (wsa_io || savestate_state) return;
    wsa_io = true;
    if (!save_filesys_cando()) return;
    wsa_capturing = true;
    savestate_initsave(wsa_path, 1, 1, true);
    int ok = save_state(wsa_path, _T("WSA AROS pre-DOS"));
    wsa_capturing = false;
    if (ok == 1) {
        TCHAR complete[MAX_DPATH];
        DWORD n = GetEnvironmentVariable(_T("WSA_BOOT_READY"), complete, MAX_DPATH);
        if (n && n < MAX_DPATH) MoveFileEx(wsa_path, complete, MOVEFILE_WRITE_THROUGH);
    }
    write_log(_T("WSA boot capture: %d\\n"), ok);
}

void restore_state (const TCHAR *filename)
{
    TCHAR wsa_file[MAX_DPATH];
    DWORD n = GetEnvironmentVariable(_T("WSA_BOOT_LOAD"), wsa_file, MAX_DPATH);
    wsa_resuming = n && n < MAX_DPATH && !_tcsicmp(filename, wsa_file);
    if (wsa_resuming) {
        SetEnvironmentVariable(_T("WSA_BOOT_LOAD"), NULL);
        write_log(_T("WSA boot resume\\n"));
    }'''),
    ('savestate_state = 0;\n\tinit_hz();', '''wsa_warp_after_restore = wsa_resuming;
    if (wsa_resuming) wsa_resume_watch = 30;
    wsa_resuming = false;
    savestate_state = 0;
    init_hz();'''),
    ('dst = save_disk2 (i, &len, 0);','dst = wsa_capturing ? NULL : save_disk2 (i, &len, 0);'),
    ('dst = save_filesys_common (&len);','dst = wsa_capturing ? NULL : save_filesys_common (&len);'),
    ('dst = save_screenshot(0, &len);', '''if (wsa_capturing) {
        zfile_fwrite(endhunk, 1, 8, f);
        zfile_fwrite(endhunk, 1, 8, f);
        return 1;
    }
    dst = save_screenshot(0, &len);'''))

change("custom", ('if (normal) {\n\t\tif (savestate_check()) {', '''if (normal) {
        extern bool wsa_boot_tick();
        if (wsa_boot_tick()) {
            uae_reset(1, 0);
            return true;
        }
        extern void wsa_checkpoint();
        wsa_checkpoint();
        if (savestate_check()) {'''))
# Vsync can interrupt a cycle-exact 68020 in the middle of a bus access.
# Ask UAE to save the instruction trace so it can replay the interrupted
# access correctly. Arm it at an instruction boundary only for this frame.
change("newcpu",
    ('m68k_reset_delay = 0;\n\t\tunset_special(SPCFLAG_CHECK);',
     '''m68k_reset_delay = 0;
        unset_special(SPCFLAG_CHECK);
        extern void wsa_trace_next_frame();
        wsa_trace_next_frame();'''),
    ('if ((cpu_keyboardreset || hardboot) && !restored) {', '''extern bool wsa_warp_after_restore;
        if ((cpu_keyboardreset || hardboot) && (!restored || wsa_warp_after_restore)) {
            wsa_warp_after_restore = false;'''))


# A host volume can be read on a worker thread. Release warp on the CPU's
# vsync, after the first App: open or the first completed turbo DMA transfer.
change("inputdevice",
    ('void inputdevice_vsync (void)\n{', '''static volatile LONG wsa_app_opened;
static bool wsa_disk_read_done;
void wsa_app_read() { InterlockedExchange(&wsa_app_opened, 1); }
void wsa_disk_read() { wsa_disk_read_done = true; }

void inputdevice_vsync (void)
{'''),
    ('if (currprefs.turbo_emulation > 2) {', '''if (currprefs.turbo_emulation > 2) {
        static const bool watchApp = GetEnvironmentVariable(_T("WSA_WARP_APP"), NULL, 0) > 0;
        static const bool watchDisk = GetEnvironmentVariable(_T("WSA_WARP_DISK"), NULL, 0) > 0;
        if ((watchApp && InterlockedExchange(&wsa_app_opened, 0)) ||
            (watchDisk && wsa_disk_read_done)) {
            write_log(_T("WSA boot warp finished on %s\\n"), watchApp ? _T("App: open") : _T("floppy DMA"));
            currprefs.turbo_emulation = 3;
        }'''))
