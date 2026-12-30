namespace WinTools;

// Shared visual language for native launcher, settings and utility dialogs.
static class NativeUi
{
    internal static ThemeColors? ActiveTheme { get; set; }
    static ThemeColors Colors(bool dark) => ActiveTheme ?? ThemeSelection.Presets[dark ? 1 : 0].Colors;
    internal static Color Background(bool dark)=>Color.FromArgb(Colors(dark).Background);
    internal static Color Surface(bool dark)=>Color.FromArgb(Colors(dark).Surface);
    internal static Color Text(bool dark)=>Color.FromArgb(Colors(dark).Text);
    internal static Color Border(bool dark)=>Color.FromArgb(Colors(dark).Border);
    internal static Color Accent(bool dark)=>Color.FromArgb(Colors(dark).Accent);
    internal static Color Primary(bool dark)=>Color.FromArgb(Colors(dark).Primary);
    internal static Button Button(string text, Action? action=null)
    {
        var button = new Button { Text=text, AutoSize=true, AutoSizeMode=AutoSizeMode.GrowAndShrink,
            Padding=new Padding(9,4,9,4), MinimumSize=new Size(0,32), Margin=new Padding(3,4,3,4) };
        if(action!=null)button.Click+=(_,_)=>action();
        return button;
    }

    internal static bool HasOpenCombo(Control control)=>
        (control is ComboBox box && box.DroppedDown)||control.Controls.Cast<Control>().Any(HasOpenCombo);

    internal static void RoundWindow(Form form, int radius)
    {
        var old = form.Region;
        int diameter = Math.Min(radius * form.DeviceDpi * 2 / 96, Math.Min(form.Width, form.Height));
        if (diameter <= 0) form.Region = null;
        else
        {
            using var path = new System.Drawing.Drawing2D.GraphicsPath();
            int x = form.Width - diameter, y = form.Height - diameter;
            path.AddArc(0, 0, diameter, diameter, 180, 90);
            path.AddArc(x, 0, diameter, diameter, 270, 90);
            path.AddArc(x, y, diameter, diameter, 0, 90);
            path.AddArc(0, y, diameter, diameter, 90, 90);
            path.CloseFigure();
            form.Region = new Region(path);
        }
        old?.Dispose();
    }
    internal static void FitToScreen(Form form, Form? owner = null)
    {
        var screen = owner == null ? Screen.FromPoint(Cursor.Position) : Screen.FromControl(owner);
        var area = screen.WorkingArea;
        FitToArea(form, area);
        if (form.StartPosition is FormStartPosition.CenterScreen or FormStartPosition.CenterParent)
        {
            var anchor = owner?.Bounds ?? area;
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(anchor.Left + (anchor.Width-form.Width)/2, anchor.Top+(anchor.Height-form.Height)/2);
            KeepInArea(form,area);
        }
        RememberWindow(form);
    }

    sealed record ToolGeometry(Rectangle Bounds,bool Maximized);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Form,object> Remembered=new();
    internal static void RememberWindow(Form form,string? key=null)
    {
        if(!form.TopLevel || (key==null && (form.Text is "Win Tools" or "分割エクスプローラ" or "ワークスペースのメモ")) || Remembered.TryGetValue(form,out _))return;
        Remembered.Add(form,new object());
        string id=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key??form.Text)));
        string path=Path.Combine(Program.UserDir,"ToolWindowStates",id+".json");
        bool ready=false;
        var timer=new System.Windows.Forms.Timer{Interval=500};
        void Save(){if(!ready||form.WindowState==FormWindowState.Minimized)return;try{Directory.CreateDirectory(Path.GetDirectoryName(path)!);AtomicFile.Write(path,System.Text.Json.JsonSerializer.Serialize(new ToolGeometry(form.WindowState==FormWindowState.Normal?form.Bounds:form.RestoreBounds,form.WindowState==FormWindowState.Maximized)));}catch(Exception e) when(e is IOException or UnauthorizedAccessException){System.Diagnostics.Trace.WriteLine(e.Message);}}
        form.Shown+=(_,_)=>{try{if(File.Exists(path)&&System.Text.Json.JsonSerializer.Deserialize<ToolGeometry>(File.ReadAllText(path)) is {Bounds:{Width:>=100,Height:>=100}} state){form.StartPosition=FormStartPosition.Manual;form.Bounds=state.Bounds;KeepInArea(form,Screen.FromRectangle(state.Bounds).WorkingArea);if(state.Maximized&&form.MaximizeBox)form.WindowState=FormWindowState.Maximized;}}catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException){System.Diagnostics.Trace.WriteLine(e.Message);}ready=true;};
        void Queue(){if(!ready)return;timer.Stop();timer.Start();}
        timer.Tick+=(_,_)=>{timer.Stop();Save();};form.Move+=(_,_)=>Queue();form.Resize+=(_,_)=>Queue();
        form.FormClosing+=(_,_)=>Save();form.Disposed+=(_,_)=>timer.Dispose();
    }

    internal static void FitToArea(Form form, Rectangle area)
    {
        form.MinimumSize = new Size(Math.Min(form.MinimumSize.Width, area.Width), Math.Min(form.MinimumSize.Height, area.Height));
        form.Size = new Size(Math.Min(form.Width, area.Width), Math.Min(form.Height, area.Height));
    }
    internal static void KeepInArea(Form form, Rectangle area)
    {
        FitToArea(form,area);
        form.Location = new Point(Math.Clamp(form.Left,area.Left,Math.Max(area.Left,area.Right-form.Width)),
            Math.Clamp(form.Top,area.Top,Math.Max(area.Top,area.Bottom-form.Height)));
    }

    internal static void Apply(Control control,bool dark) => Apply(control, Colors(dark));
    internal static void Apply(Control control,ThemeColors theme)
    {
        if (control.IsDisposed || control.Disposing) return;
        Color background=Color.FromArgb(theme.Background), surface=Color.FromArgb(theme.Surface),
            text=Color.FromArgb(theme.Text), border=Color.FromArgb(theme.Border), accent=Color.FromArgb(theme.Accent),
            primary=Color.FromArgb(theme.Primary);
        control.ForeColor=text;
        control.BackColor=control is TextBoxBase or ListView or ListBox or TreeView or ComboBox or NumericUpDown or GroupBox or System.Windows.Forms.Button?surface:background;
        if (control is LinkLabel link) link.LinkColor = link.VisitedLinkColor = link.ActiveLinkColor = accent;
        if (control is TreeView tree) tree.LineColor = border;
        if (control is Form { TopLevel: true, FormBorderStyle: not FormBorderStyle.None } form)
        {
            form.HandleCreated -= StyleTitle;
            form.HandleCreated += StyleTitle;
            if (form.IsHandleCreated) StyleTitle(form,EventArgs.Empty);
        }
        if(control is Button button){
            button.FlatStyle=FlatStyle.Flat;button.UseVisualStyleBackColor=false;
            button.FlatAppearance.BorderColor=border;
            button.FlatAppearance.MouseOverBackColor=Blend(surface,accent);
            if(button.Text is "保存" or "検索" or "開く" or "適用" or "保存して反映" or "選択を保存して今すぐ同期" or "実行" or "Excel に保存"){
                button.BackColor=primary;button.ForeColor=ThemeColors.Foreground(primary);
                button.FlatAppearance.MouseOverBackColor=Blend(primary,button.ForeColor);
            }
        }
        if(control is ListView list){list.BorderStyle=BorderStyle.FixedSingle;list.FullRowSelect=true;}
        if(control is TextBox textBox)textBox.BorderStyle=BorderStyle.FixedSingle;
        if(control is RichTextBox rich)rich.BorderStyle=BorderStyle.FixedSingle;
        if(control is Label label && label.Tag as string=="section")label.ForeColor=accent;
        if(control is DataGridView table)
        {
            table.EnableHeadersVisualStyles=false;table.BackgroundColor=surface;table.GridColor=border;
            table.DefaultCellStyle.BackColor=surface;table.DefaultCellStyle.ForeColor=Color.FromArgb(theme.Text);
            table.DefaultCellStyle.SelectionBackColor=primary;table.DefaultCellStyle.SelectionForeColor=ThemeColors.Foreground(primary);
            table.ColumnHeadersDefaultCellStyle.BackColor=background;table.ColumnHeadersDefaultCellStyle.ForeColor=Color.FromArgb(theme.Text);
            table.RowHeadersDefaultCellStyle.BackColor=background;table.RowHeadersDefaultCellStyle.ForeColor=Color.FromArgb(theme.Text);
        }
        if(control is ToolStrip strip)StyleMenu(strip,theme);
        if(control.ContextMenuStrip is {IsDisposed:false} menu)StyleMenu(menu,theme);
        if(control.HasChildren)foreach(Control child in control.Controls)Apply(child,theme);
    }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    static void StyleTitle(object? sender,EventArgs args)
    {
        if (sender is not Form form || !OperatingSystem.IsWindowsVersionAtLeast(10,0,19041)) return;
        int dark = ThemeColors.IsDark(form.BackColor) ? 1 : 0;
        _ = DwmSetWindowAttribute(form.Handle,20,ref dark,sizeof(int));
    }
    static Color Blend(Color a,Color b)=>Color.FromArgb((a.R*4+b.R)/5,(a.G*4+b.G)/5,(a.B*4+b.B)/5);
    internal static void StyleMenu(ToolStrip menu,ThemeColors theme)
    {
        var renderer=new ToolStripProfessionalRenderer(new ThemeMenuColors(theme));
        void ApplyMenu(ToolStrip strip)
        {
            if(strip.IsDisposed||strip.Disposing)return;
            strip.BackColor=Color.FromArgb(theme.Surface);strip.ForeColor=Color.FromArgb(theme.Text);
            strip.Renderer=renderer;
            foreach(ToolStripItem item in strip.Items)
            {
                item.ForeColor=strip.ForeColor;
                if(item is ToolStripDropDownItem {HasDropDownItems:true} child)ApplyMenu(child.DropDown);
            }
        }
        ApplyMenu(menu);
    }
    sealed class ThemeMenuColors(ThemeColors theme) : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground=>Color.FromArgb(theme.Surface);
        public override Color ToolStripGradientBegin=>ToolStripDropDownBackground;
        public override Color ToolStripGradientMiddle=>ToolStripDropDownBackground;
        public override Color ToolStripGradientEnd=>ToolStripDropDownBackground;
        public override Color ButtonSelectedGradientBegin=>MenuItemSelected;
        public override Color ButtonSelectedGradientMiddle=>MenuItemSelected;
        public override Color ButtonSelectedGradientEnd=>MenuItemSelected;
        public override Color MenuItemSelectedGradientBegin=>MenuItemSelected;
        public override Color MenuItemSelectedGradientEnd=>MenuItemSelected;
        public override Color ImageMarginGradientBegin=>Color.FromArgb(theme.Surface);
        public override Color ImageMarginGradientMiddle=>Color.FromArgb(theme.Surface);
        public override Color ImageMarginGradientEnd=>Color.FromArgb(theme.Surface);
        public override Color MenuBorder=>Color.FromArgb(theme.Border);
        public override Color MenuItemBorder=>Color.FromArgb(theme.Accent);
        public override Color MenuItemSelected=>Blend(Color.FromArgb(theme.Surface),Color.FromArgb(theme.Accent));
        public override Color SeparatorDark=>Color.FromArgb(theme.Border);
    }
    internal static void StyleMonitorButton(Button button, bool dark)
    {
        void Refresh()
        {
            button.BackColor = button.Enabled
                ? Primary(dark)
                : Background(dark);
            button.ForeColor = button.Enabled ? ThemeColors.Foreground(button.BackColor) : SystemColors.GrayText;
            button.FlatAppearance.BorderColor = button.Enabled ? Accent(dark) : Border(dark);
        }
        button.FlatAppearance.MouseOverBackColor = Blend(Primary(dark), ThemeColors.Foreground(Primary(dark)));
        button.EnabledChanged += (_, _) => Refresh();
        Refresh();
    }
    internal static void DrawTab(TabControl tabs,DrawItemEventArgs e,bool dark)
    {
        if(e.Index<0||e.Index>=tabs.TabCount)return;
        var r=e.Bounds;bool selected=e.Index==tabs.SelectedIndex;
        using var brush=new SolidBrush(selected?Surface(dark):Background(dark));e.Graphics.FillRectangle(brush,r);
        var textBounds=Rectangle.Inflate(r,-Math.Min(r.Width/4,Math.Max(4,8*tabs.DeviceDpi/96)),-2);
        TextRenderer.DrawText(e.Graphics,tabs.TabPages[e.Index].Text,tabs.Font,textBounds,selected?Accent(dark):Text(dark),TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding);
        if(selected){using var pen=new Pen(Accent(dark),3);e.Graphics.DrawLine(pen,r.Left+4,r.Bottom-3,r.Right-4,r.Bottom-3);}
        if((e.State&DrawItemState.Focus)!=0)ControlPaint.DrawFocusRectangle(e.Graphics,Rectangle.Inflate(r,-4,-4));
    }
    internal static void FitTabMetrics(TabControl tabs, int horizontalPadding)
    {
        if(tabs.IsDisposed||tabs.Disposing)return;
        int height=TextRenderer.MeasureText("フォルダー",tabs.Font).Height;
        int horizontal=Math.Max(horizontalPadding*tabs.DeviceDpi/96,height*3/4);
        int vertical=Math.Max(6*tabs.DeviceDpi/96,height/3);
        var padding=new Point(horizontal,vertical);
        var size=new Size(0,height+2*vertical);
        // Padding recreates the native tab window. Never change it during handle creation.
        if(tabs.Padding!=padding)tabs.Padding=padding;
        if(!tabs.IsHandleCreated||tabs.ItemSize!=size)tabs.ItemSize=size;
    }
    internal static void ConfigureTabMetrics(TabControl tabs, int horizontalPadding)
    {
        void Update()
        {
            if(tabs.IsDisposed||tabs.Disposing)return;
            if(tabs.IsHandleCreated)tabs.BeginInvoke(()=>FitTabMetrics(tabs,horizontalPadding));
            else FitTabMetrics(tabs,horizontalPadding);
        }
        tabs.FontChanged+=(_,_)=>Update();
        tabs.DpiChangedAfterParent+=(_,_)=>Update();
        FitTabMetrics(tabs,horizontalPadding);
    }
    internal static Label Heading(string text)=>new(){Text=text,Tag="section",AutoSize=true,Font=new Font("Yu Gothic UI",11,FontStyle.Bold),Margin=new Padding(3,12,3,5)};
    // A horizontal action group wraps only when the available width is too small.
    internal static FlowLayoutPanel ActionRow(FlowLayoutPanel parent)
    {
        var row=new FlowLayoutPanel{FlowDirection=FlowDirection.LeftToRight,WrapContents=true,
            AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Margin=new Padding(0,2,0,10)};
        parent.Controls.Add(row);
        void Fit(){int width=Math.Max(120,parent.ClientSize.Width-parent.Padding.Horizontal-SystemInformation.VerticalScrollBarWidth-12);
            if(row.MaximumSize.Width!=width){row.MaximumSize=new Size(width,0);row.PerformLayout();}}
        parent.ClientSizeChanged+=(_,_)=>Fit();Fit();return row;
    }
    internal static Label Description(string text)=>new(){Text=text,AutoSize=true,Margin=new Padding(3,0,3,5)};
    internal static Button MenuButton(string title, params Button[] actions)
    {
        var menu = new ContextMenuStrip();
        foreach (var action in actions)
        {
            var item = menu.Items.Add(action.Text, null, (_, _) => action.PerformClick());
            menu.Opening += (_, _) => item.Enabled = action.Enabled;
        }
        var button = Button(title + " ▾");
        button.ContextMenuStrip=menu;
        button.Click += (_, _) => { if(!menu.IsDisposed)menu.Show(button,new Point(0,button.Height)); };
        button.Disposed += (_, _) => { menu.Dispose(); foreach (var action in actions) action.Dispose(); };
        return button;
    }
    internal static void ResponsiveFields(FlowLayoutPanel panel){
        int Width() => Math.Max(120,panel.ClientSize.Width-panel.Padding.Horizontal-SystemInformation.VerticalScrollBarWidth-12);
        static void Fit(Control c,int width)
        {
            if(c is TextBox or ListBox)c.Width=width;
            if(c is Label label)label.MaximumSize=new Size(width,0);
        }
        void FitAll(){int width=Width();foreach(Control c in panel.Controls)Fit(c,width);}
        panel.ClientSizeChanged+=(_,_)=>FitAll();
        panel.ControlAdded+=(_,e)=>{if(e.Control is { } child)Fit(child,Width());};
        FitAll();
    }
}
