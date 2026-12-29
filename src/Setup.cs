namespace AmigaSubsystem;

internal static class Setup
{
    internal static bool Edit(Settings initial)
    {
        using var form = new Form {
            Text = "Windows Subsystem for Amiga", ClientSize = new Size(650, 672), AutoScroll = true,
            BackColor = Color.FromArgb(245,247,250), StartPosition = FormStartPosition.CenterScreen,
            Font = new Font("Segoe UI", 10), MaximizeBox = false, MinimizeBox = false,
            FormBorderStyle = FormBorderStyle.FixedDialog, AutoScaleDimensions = new SizeF(96,96), AutoScaleMode = AutoScaleMode.Dpi
        };
        var main = Color.FromArgb(24,44,74);
        T At<T>(T c, int x, int y, int w, int h) where T: Control
        {
            c.SetBounds(x,y,w,h);
            form.Controls.Add(c);
            return c;
        }
        void Label(string t, int y) => At(new Label { Text = t, ForeColor = main },22,y,608,24);
        At(new Label { Text = "Amiga  /  Explorer settings", Font = new Font("Segoe UI Semibold",17),
                       ForeColor = main },20,13,580,40);
        Label("Blank ROM fields use the open AROS firmware. Workbench is optional.",58);
        TextBox PathRow(string title, string initialPath, int y, string? filter = null)
        {
            At(new Label { Text = title, ForeColor = main, TextAlign = ContentAlignment.MiddleLeft },22,y,154,29);
            var field = At(new TextBox { Text = initialPath, AccessibleName = title },177,y+1,355,29);
            var browse = At(new Button { Text = "Browse…", AccessibleName = "Choose "+title },540,y-1,86,30);
            browse.Click += (_,_) =>
            {
                if (filter != null)
                {
                    using var file = new OpenFileDialog { Filter = filter, Title = title, CheckFileExists = true };
                    if (file.ShowDialog(form) == DialogResult.OK) field.Text = file.FileName;
                }
                else
                {
                    using var folder = new FolderBrowserDialog { Description = title, SelectedPath = field.Text };
                    if (folder.ShowDialog(form) == DialogResult.OK) field.Text = folder.SelectedPath;
                }
            };
            return field;
        }
        const string romFilter = "Kickstart image|*.rom;*.bin;*.kick|All files|*.*";
        var engine = PathRow("WinUAE", initial.Engine, 91, "WinUAE executable|*.exe");
        var prog = PathRow("OCS application ROM", initial.ProgramRom, 129, romFilter);
        var game = PathRow("OCS floppy ROM", initial.GameRom, 167, romFilter);
        var aga = PathRow("AGA ROM", initial.AgaRom, 205, romFilter);
        var sys = PathRow("Workbench drawer", initial.SystemDrawer, 243);
        var exchange = PathRow("Shared Work drawer", initial.Exchange, 281);
        var share = PathRow("Windows (read only)", initial.ReadOnlyShare, 319);
        var cursor = PathRow("Window cursor", initial.CursorFile, 357, "Windows cursor|*.cur;*.ani");
        CheckBox Option(string t, bool value, int x, int y, int w) =>
            At(new CheckBox { Text = t, Checked = value, ForeColor = main },x,y,w,26);
        var compose = Option("Use DirectComposition", initial.Compose, 23,400,282);
        var tool = Option("Use Workbench tool icons", initial.UseIcons,330,400,297);
        var clipboard = Option("Share the clipboard with apps", initial.ShareClipboard,23,428,295);
        var ntsc = Option("Use NTSC instead of PAL", initial.Ntsc,330,428,297);
        var menus = Option("Use Windows frames and menus", initial.Menus, 23,456,296);
        var explorer = Option("Enable Explorer integration", true,330,456,300);
        var quick = Option("Fast boot",initial.QuickBoot,23,484,103);
        var floppy = Option("Turbo floppy reads",initial.TurboFloppy,132,484,190);
        using var help = new ToolTip();
        floppy.AccessibleDescription = "Speed up standard ADF loads. Turn off for original drive timing if a game stalls.";
        help.SetToolTip(floppy, floppy.AccessibleDescription);
        var diskShares = Option("Share folders with boot disks", initial.ShareWithDisks,330,484,300);
        var fit = Option("Use integer scale fit to screen for programs without a saved scale",initial.FitByDefault,23,512,600);
        help.SetToolTip(fit,"Otherwise use the monitor's Windows scale. Change a program's scale with Alt+Space, Amiga (WSA).");
        Label("Windows is optional and read only. Work is writable and shared across apps.",550);
        Label("Save in Work to keep files. Only run software you trust.",574);
        var open = At(new Button { Text = "Open Work" },22,617,120,34);
        open.Click += (_,_) =>
        {
            try { Program.Explore(Shares.Check(exchange.Text,true,true)); }
            catch(Exception e) { MessageBox.Show(form, e.Message); }
        };
        var loader = At(new Button { Text = "Install WHDLoad" },152,617,158,34);
        loader.Click += async (_,_) =>
        {
            loader.Enabled=false;
            try
            {
                await Loader.InstallOfficial();
                MessageBox.Show(form, "WHDLoad 21.0 is ready. Some games also require their original Kickstart and RTB files.", "WSA");
            }
            catch(Exception e) { MessageBox.Show(form,e.Message,"WHDLoad setup"); }
            finally { loader.Enabled=true; }
        };
        var cancel = At(new Button { Text = "Cancel", DialogResult = DialogResult.Cancel },393,617,104,34);
        var apply = At(new Button { Text = "Save", BackColor = main, ForeColor = Color.White, FlatStyle = FlatStyle.Flat },508,617,118,34);
        form.AcceptButton = apply;
        form.CancelButton = cancel;
        apply.Click += (_,_) =>
        {
            try
            {
                string Value(TextBox t) => t.Text.Trim().Trim('"');
                foreach (var item in new[] {engine, prog, game, aga, cursor})
                    if (Value(item) != "" && (!Path.IsPathFullyQualified(Value(item)) || !File.Exists(Value(item))))
                        throw new IOException("File not found — " + Value(item));
                if (Value(sys) != "" && !File.Exists(Path.Combine(Value(sys),"S","Startup-Sequence")))
                    throw new IOException("The system drawer must contain S\\Startup-Sequence.");
                if (!Path.IsPathFullyQualified(Value(exchange)) || Path.GetPathRoot(Value(exchange)) == Value(exchange))
                    throw new IOException("Choose a dedicated Work folder.");
                Shares.Check(Value(exchange), true, true);
                if (Value(share) != "") Shares.Check(Value(share), false);
                (initial with { ReadOnlyShare = Value(share), CursorFile = Value(cursor), QuickBoot = quick.Checked,
                    FitByDefault = fit.Checked, TurboFloppy = floppy.Checked, ShareWithDisks = diskShares.Checked,
                    Engine = Value(engine), ProgramRom = Value(prog), GameRom = Value(game),
                    AgaRom = Value(aga), SystemDrawer = Value(sys), Exchange = Value(exchange),
                    Compose = compose.Checked, ShareClipboard = clipboard.Checked, UseIcons = tool.Checked,
                    Menus = menus.Checked, Ntsc = ntsc.Checked }).Save();
                if (explorer.Checked) Shell.Register(); else Shell.Remove();
                form.DialogResult = DialogResult.OK;
            }
            catch (Exception e) { MessageBox.Show(form, e.Message, "WSA settings", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        };
        return form.ShowDialog() == DialogResult.OK;
    }
}
