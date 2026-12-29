namespace AmigaSubsystem;

internal static class Setup
{
    internal static bool Edit(Settings initial)
    {
        using var form = new SettingsWindow(initial, Shell.EnabledForSetup());
        return form.ShowDialog() == DialogResult.OK;
    }

    // Only the active page scrolls. Its sheet stays as wide as the viewport,
    // including after WinForms adds or removes a vertical scroll bar.
    sealed class Page : TabPage
    {
        readonly Panel sheet = new() { Dock = DockStyle.Top };
        readonly List<(Control Item, TextBox? Field, Button? Browse)> rows = [];
        readonly SettingsWindow owner;
        bool updating;

        public Page(SettingsWindow owner, string title)
        {
            this.owner = owner;
            Text = AccessibleName = title;
            BackColor = SystemColors.Window;
            ForeColor = SystemColors.WindowText;
            AutoScroll = true;
            Controls.Add(sheet);
            sheet.SizeChanged += (_,_) => Arrange();
            Enter += (_,_) => Arrange();
            owner.Tabs.TabPages.Add(this);
        }

        void Add(Control item, TextBox? field = null, Button? browse = null)
        {
            rows.Add((item,field,browse));
            sheet.Controls.Add(item);
            if (field != null) sheet.Controls.Add(field);
            if (browse != null) sheet.Controls.Add(browse);
        }

        public void Heading(string text) => Add(new Label {
            Text = text, Name = "Heading", UseMnemonic = false, ForeColor = owner.Accent });
        public void Hint(string text) => Add(new Label {
            Text = text, UseMnemonic = false,
            ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(66,78,94) });

        public CheckBox Option(string text, bool value, string? tip = null)
        {
            var option = new CheckBox { Text = text, Checked = value, AccessibleDescription = tip };
            if (tip != null) owner.Help.SetToolTip(option,tip);
            Add(option);
            return option;
        }

        public Button Action(string text)
        {
            var button = new Button { Text = text, UseVisualStyleBackColor = true };
            Add(button);
            return button;
        }

        public TextBox PathRow(string title, string initialPath, string? filter = null)
        {
            var field = new TextBox { Text = initialPath, AccessibleName = title };
            var browse = new Button { Text = "Browse…", AccessibleName = "Choose " + title, UseVisualStyleBackColor = true };
            Add(new Label { Text = title, TextAlign = ContentAlignment.MiddleLeft },field,browse);
            browse.Click += (_,_) =>
            {
                if (filter != null)
                {
                    using var file = new OpenFileDialog { Filter = filter, Title = title, CheckFileExists = true };
                    if (File.Exists(field.Text)) file.FileName = field.Text;
                    if (file.ShowDialog(owner) == DialogResult.OK) field.Text = file.FileName;
                }
                else
                {
                    using var folder = new FolderBrowserDialog { Description = title, SelectedPath = field.Text };
                    if (folder.ShowDialog(owner) == DialogResult.OK) field.Text = folder.SelectedPath;
                }
            };
            return field;
        }

        public void Arrange()
        {
            if (updating || sheet.Width < 1 || rows.Count == 0) return;
            updating = true;
            sheet.SuspendLayout();
            try
            {
                int P(int n) => owner.Pixels(n);
                int x = P(18), y = P(13), gap = P(9);
                int width = Math.Max(P(100),sheet.ClientSize.Width - 2*x);
                int labelWidth = 0, browseWidth = 0;
                foreach (var row in rows)
                {
                    if (row.Browse == null) continue;
                    labelWidth = Math.Max(labelWidth,TextRenderer.MeasureText(row.Item.Text,Font).Width + P(3));
                    browseWidth = Math.Max(browseWidth,owner.ButtonWidth(row.Browse));
                }
                int pathSpace = width - browseWidth - gap;
                bool stacked = pathSpace - labelWidth - gap < P(160);
                foreach (var (item,field,browse) in rows)
                {
                    if (field != null && browse != null)
                    {
                        int height = Math.Max(owner.ButtonHeight,field.PreferredHeight);
                        if (stacked)
                        {
                            item.SetBounds(x,y,width,Font.Height + P(4));
                            y += item.Height + P(2);
                        }
                        else item.SetBounds(x,y,labelWidth,height);
                        int offset = stacked ? 0 : labelWidth + gap;
                        field.SetBounds(x + offset,y + (height-field.PreferredHeight)/2,
                            Math.Max(1,pathSpace-offset),field.PreferredHeight);
                        browse.SetBounds(x+width-browseWidth,y,browseWidth,height);
                        y += height + P(8);
                        continue;
                    }
                    if (item is Button button)
                    {
                        button.SetBounds(x,y,owner.ButtonWidth(button),owner.ButtonHeight);
                        y += button.Height + P(8);
                        continue;
                    }
                    bool heading = item.Name == "Heading";
                    if (heading)
                    {
                        if (item != rows[0].Item) y += P(10);
                        item.Font = owner.HeadingFont;
                    }
                    bool check = item is CheckBox;
                    var size = TextRenderer.MeasureText(item.Text,item.Font,
                        new Size(Math.Max(1,width - (check ? P(30) : 0)),int.MaxValue),
                        TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
                    int heightNeeded = Math.Max(size.Height,item.Font.Height) + P(check ? 6 : 3);
                    item.SetBounds(x,y,width,heightNeeded);
                    y += heightNeeded + P(check ? 4 : 7);
                }
                sheet.Height = y + P(8);
            }
            finally
            {
                sheet.ResumeLayout(false);
                updating = false;
            }
        }
    }

    sealed class SettingsWindow : Form
    {
        public readonly TabControl Tabs = new() { AccessibleName = "Settings categories" };
        public readonly ToolTip Help = new();
        public Color Accent => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(21,62,107);
        readonly Button cancel = new() { Text = "Cancel", DialogResult = DialogResult.Cancel, UseVisualStyleBackColor = true };
        readonly Button save = new() { Text = "&Save", UseVisualStyleBackColor = true };
        // Control.Font can retain its current instance when assigned an equal
        // font. Hidden tabs can also keep their old heading until next layout.
        // Keep every font alive until the controls themselves are gone.
        readonly Dictionary<int,(Font Body,Font Heading)> fonts = [];
        int dpi = 96;
        public Font HeadingFont => fonts.TryGetValue(dpi,out var pair) ? pair.Heading : Font;
        public int Pixels(int value) => (value*dpi+48)/96;
        public int ButtonWidth(Button button) =>
            Math.Max(Pixels(90),TextRenderer.MeasureText(button.Text,Font).Width + Pixels(28));
        public int ButtonHeight => Math.Max(Pixels(32),Font.Height + Pixels(12));

        public SettingsWindow(Settings initial, bool registered)
        {
            Text = "Windows Subsystem for Amiga — Settings";
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            Location = Screen.FromPoint(Cursor.Position).WorkingArea.Location;
            FormBorderStyle = FormBorderStyle.Sizable;
            ShowIcon = false;
            if (!SystemInformation.HighContrast)
            {
                BackColor = Color.FromArgb(242,245,249);
                save.FlatStyle = FlatStyle.Flat;
                save.FlatAppearance.BorderSize = 0;
                save.BackColor = Accent;
                save.ForeColor = Color.White;
            }
            Controls.AddRange([Tabs,save,cancel]);
            AcceptButton = save;
            CancelButton = cancel;

            var general = new Page(this,"General");
            general.Heading("Launch Amiga programs");
            var engine = general.PathRow("WinUAE executable",initial.Engine,"WinUAE executable|*.exe");
            var explorer = general.Option("Enable &Explorer integration",registered,
                "Adds Amiga actions to Show more options (Shift+F10) and Open with. No association changes.");
            var tool = general.Option("Use &Workbench tool icons",initial.UseIcons);
            general.Heading("Startup");
            var quick = general.Option("&Fast boot",initial.QuickBoot);
            var floppy = general.Option("&Turbo floppy reads",initial.TurboFloppy,
                "Speed up standard ADF loads. Turn off for original drive timing if a game stalls.");
            general.Hint("Turn off turbo reads if a game needs the original floppy drive timing.");
            var loader = general.Action("&Install WHDLoad");

            var firmware = new Page(this,"Firmware");
            firmware.Heading("Kickstart ROMs");
            firmware.Hint("Leave a ROM field blank to use the built-in AROS firmware.");
            const string romFilter = "Kickstart image|*.rom;*.bin;*.kick|All files|*.*";
            var prog = firmware.PathRow("OCS application ROM",initial.ProgramRom,romFilter);
            var game = firmware.PathRow("OCS floppy ROM",initial.GameRom,romFilter);
            var aga = firmware.PathRow("AGA ROM",initial.AgaRom,romFilter);
            firmware.Heading("Workbench");
            firmware.Hint(@"Optional. Choose a system drawer that contains S\Startup-Sequence.");
            var sys = firmware.PathRow("Workbench drawer",initial.SystemDrawer);

            var folders = new Page(this,"Sharing");
            folders.Heading("Shared folders");
            folders.Hint("Amiga apps can read and write files in Work. Save here to keep them.");
            var exchange = folders.PathRow("Work folder",initial.Exchange);
            var open = folders.Action("&Open Work");
            folders.Hint("Optionally share a second folder as the read-only Windows drive.");
            var share = folders.PathRow("Windows folder",initial.ReadOnlyShare);
            folders.Heading("Access");
            var diskShares = folders.Option("Share folders with &boot disks",initial.ShareWithDisks);
            var clipboard = folders.Option("Share the &clipboard with Amiga apps",initial.ShareClipboard);
            folders.Hint("Only run Amiga software you trust.");

            var display = new Page(this,"Display");
            display.Heading("Windows and scaling");
            var menus = display.Option("Use Windows frames and &menus",initial.Menus);
            var fit = display.Option("&Fit to screen at an integer scale by default",initial.FitByDefault,
                "Applies to programs without a saved scale. Otherwise the Windows display scale is used.");
            display.Hint("Use Alt+Space and select Amiga (WSA) to change the scale for one program.");
            display.Heading("Video and pointer");
            var compose = display.Option("Use &DirectComposition",initial.Compose);
            var ntsc = display.Option("Use &NTSC instead of PAL",initial.Ntsc);
            var cursor = display.PathRow("Window cursor",initial.CursorFile,"Windows cursor|*.cur;*.ani");
            display.Hint("Leave this blank to use the Windows pointer.");

            open.Click += (_,_) =>
            {
                try { Program.Explore(Shares.Check(exchange.Text,true,true)); }
                catch(Exception e) { MessageBox.Show(this,e.Message,"Open Work"); }
            };
            loader.Click += async (_,_) =>
            {
                loader.Enabled=false;
                try
                {
                    await Loader.InstallOfficial();
                    if (!IsDisposed) MessageBox.Show(this,"WHDLoad 21.0 is ready. For games that require an original Kickstart ROM, put it and its matching .RTB file in a Kickstarts folder beside AmigaSubsystem.exe.","WSA");
                }
                catch(Exception e) { if (!IsDisposed) MessageBox.Show(this,e.Message,"WHDLoad setup"); }
                finally { if (!IsDisposed) loader.Enabled=true; }
            };

            save.Click += (_,_) =>
            {
                string Value(TextBox t) => t.Text.Trim().Trim('"');
                void Invalid(TextBox field, string message)
                {
                    Tabs.SelectedTab = (TabPage)field.Parent!.Parent!;
                    field.Focus();
                    field.SelectAll();
                    throw new IOException(message);
                }
                try
                {
                    foreach (var item in new[] {engine, prog, game, aga, cursor})
                        if (Value(item) != "" && (!Path.IsPathFullyQualified(Value(item)) || !File.Exists(Value(item))))
                            Invalid(item,"File not found - " + Value(item));
                    if (Value(sys) != "" && !File.Exists(Path.Combine(Value(sys),"S","Startup-Sequence")))
                        Invalid(sys,@"The system drawer must contain S\Startup-Sequence.");
                    if (!Path.IsPathFullyQualified(Value(exchange)) || Path.GetPathRoot(Value(exchange)) == Value(exchange))
                        Invalid(exchange,"Choose a dedicated Work folder.");
                    Shares.Check(Value(exchange),true,true);
                    if (Value(share) != "") Shares.Check(Value(share),false);
                    (initial with { ReadOnlyShare = Value(share), CursorFile = Value(cursor), QuickBoot = quick.Checked,
                        FitByDefault = fit.Checked, TurboFloppy = floppy.Checked, ShareWithDisks = diskShares.Checked,
                        Engine = Value(engine), ProgramRom = Value(prog), GameRom = Value(game),
                        AgaRom = Value(aga), SystemDrawer = Value(sys), Exchange = Value(exchange),
                        Compose = compose.Checked, ShareClipboard = clipboard.Checked, UseIcons = tool.Checked,
                        Menus = menus.Checked, Ntsc = ntsc.Checked }).Save();
                    if (explorer.Checked) Shell.Register(); else Shell.Remove();
                    DialogResult = DialogResult.OK;
                }
                catch (Exception e) { MessageBox.Show(this,e.Message,"WSA settings",MessageBoxButtons.OK,MessageBoxIcon.Error); }
            };
        }

        protected override void OnLoad(EventArgs e)
        {
            Configure(DeviceDpi,Screen.FromHandle(Handle).WorkingArea,true);
            base.OnLoad(e);
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            Configure(e.DeviceDpiNew,Screen.FromRectangle(e.SuggestedRectangle).WorkingArea,false);
        }

        // All spacing and fonts share a single DPI conversion. Never multiply
        // controls that WinForms has already scaled when changing monitors.
        internal void Configure(int deviceDpi, Rectangle work, bool center)
        {
            SuspendLayout();
            dpi = deviceDpi;
            if (!fonts.TryGetValue(dpi,out var pair))
            {
                pair = (new Font("Segoe UI",10f*dpi/72f,FontStyle.Regular,GraphicsUnit.Pixel),
                        new Font("Segoe UI Semibold",12f*dpi/72f,FontStyle.Regular,GraphicsUnit.Pixel));
                fonts.Add(dpi,pair);
            }
            Font = pair.Body;
            Tabs.Padding = new Point(Pixels(11),Pixels(5));
            int margin = Pixels(12);
            Size limit = new(Math.Max(1,work.Width-2*margin),Math.Max(1,work.Height-2*margin));
            Size Cap(Size size) => new(Math.Min(limit.Width,size.Width),Math.Min(limit.Height,size.Height));
            MinimumSize = Cap(SizeFromClientSize(new Size(Pixels(360),Pixels(240))));
            if (WindowState==FormWindowState.Normal)
            {
                Size = Cap(center ? SizeFromClientSize(new Size(Pixels(638),Pixels(474))) : Size);
                if (center) Location = new Point(work.Left + (work.Width-Width)/2,work.Top + (work.Height-Height)/2);
            }
            ResumeLayout(true);
            foreach (Page page in Tabs.TabPages) page.Arrange();
            Invalidate(true);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Tabs == null || ClientSize.Width <= 0) return;
            int edge = Pixels(14), gap = Pixels(9);
            int y = ClientSize.Height-edge-ButtonHeight;
            save.SetBounds(ClientSize.Width-edge-ButtonWidth(save),y,ButtonWidth(save),ButtonHeight);
            cancel.SetBounds(save.Left-gap-ButtonWidth(cancel),y,ButtonWidth(cancel),ButtonHeight);
            Tabs.SetBounds(edge,edge,Math.Max(1,ClientSize.Width-2*edge),Math.Max(1,y-2*edge));
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                Help.Dispose();
                foreach (var pair in fonts.Values)
                {
                    pair.Body.Dispose();
                    pair.Heading.Dispose();
                }
                fonts.Clear();
            }
        }
    }
}
