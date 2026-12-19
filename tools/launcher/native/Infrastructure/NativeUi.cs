namespace WinTools;

// Shared visual language for native launcher, settings and utility dialogs.
static class NativeUi
{
    internal static Color Background(bool dark)=>ColorTranslator.FromHtml(dark?"#171B23":"#F2F5F9");
    internal static Color Surface(bool dark)=>ColorTranslator.FromHtml(dark?"#242B36":"#FFFFFF");
    internal static Color Text(bool dark)=>ColorTranslator.FromHtml(dark?"#E8EDF4":"#202B3C");
    internal static Color Border(bool dark)=>ColorTranslator.FromHtml(dark?"#465267":"#CBD5E1");
    internal static Color Accent(bool dark)=>ColorTranslator.FromHtml(dark?"#9FC5FF":"#245CA8");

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

    internal static void Apply(Control control,bool dark)
    {
        control.ForeColor=Text(dark);
        control.BackColor=control is TextBoxBase or ListView or ListBox or ComboBox or NumericUpDown or GroupBox?Surface(dark):Background(dark);
        if(control is Button button){
            button.FlatStyle=FlatStyle.Flat;button.UseVisualStyleBackColor=false;
            button.FlatAppearance.BorderColor=Border(dark);button.BackColor=Surface(dark);
            button.FlatAppearance.MouseOverBackColor=ColorTranslator.FromHtml(dark?"#35445B":"#E1ECFC");
            if(button.Text is "保存" or "検索" or "開く" or "適用" or "保存（次回起動時に反映）" or "実行" or "Excel に保存"){
                button.BackColor=ColorTranslator.FromHtml(dark?"#315D98":"#245CA8");button.ForeColor=Color.White;
                button.FlatAppearance.MouseOverBackColor=ColorTranslator.FromHtml("#3974BD");
            }
        }
        if(control is ListView list){list.BorderStyle=BorderStyle.FixedSingle;list.FullRowSelect=true;}
        if(control is TextBox text)text.BorderStyle=BorderStyle.FixedSingle;
        if(control is RichTextBox rich)rich.BorderStyle=BorderStyle.FixedSingle;
        if(control is Label label && label.Tag as string=="section")label.ForeColor=Accent(dark);
        foreach(Control child in control.Controls)Apply(child,dark);
    }
    internal static void StyleMonitorButton(Button button, bool dark)
    {
        void Refresh()
        {
            button.BackColor = button.Enabled
                ? ColorTranslator.FromHtml(dark ? "#315D98" : "#245CA8")
                : Background(dark);
            button.ForeColor = button.Enabled ? Color.White : SystemColors.GrayText;
            button.FlatAppearance.BorderColor = button.Enabled ? Accent(dark) : Border(dark);
        }
        button.FlatAppearance.MouseOverBackColor = ColorTranslator.FromHtml("#3974BD");
        button.EnabledChanged += (_, _) => Refresh();
        Refresh();
    }
    internal static void DrawTab(TabControl tabs,DrawItemEventArgs e,bool dark)
    {
        if(e.Index<0||e.Index>=tabs.TabCount)return;
        var r=e.Bounds;bool selected=e.Index==tabs.SelectedIndex;
        using var brush=new SolidBrush(selected?Surface(dark):Background(dark));e.Graphics.FillRectangle(brush,r);
        TextRenderer.DrawText(e.Graphics,tabs.TabPages[e.Index].Text,tabs.Font,r,selected?Accent(dark):Text(dark),TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding);
        if(selected){using var pen=new Pen(Accent(dark),3);e.Graphics.DrawLine(pen,r.Left+4,r.Bottom-3,r.Right-4,r.Bottom-3);}
        if((e.State&DrawItemState.Focus)!=0)ControlPaint.DrawFocusRectangle(e.Graphics,Rectangle.Inflate(r,-4,-4));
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
        var button = Launcher.Button(title + " ▾");
        button.Click += (_, _) => menu.Show(button,new Point(0,button.Height));
        button.Disposed += (_, _) => { menu.Dispose(); foreach (var action in actions) action.Dispose(); };
        return button;
    }
    internal static void ResponsiveFields(FlowLayoutPanel panel){
        void Fit(){int width=Math.Max(120,panel.ClientSize.Width-panel.Padding.Horizontal-SystemInformation.VerticalScrollBarWidth-12);foreach(Control c in panel.Controls){if(c is TextBox or ListBox)c.Width=width;if(c is Label l)l.MaximumSize=new Size(width,0);}}
        panel.ClientSizeChanged+=(_,_)=>Fit();panel.ControlAdded+=(_,_)=>Fit();Fit();
    }
}
