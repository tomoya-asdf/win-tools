using System.Diagnostics;

namespace WinTools;

// Separate keyboard-first window; the existing launcher owns tool execution and history.
sealed class CommandPalette : LauncherWindow
{
    static readonly Size DefaultPaletteSize=new(680,290);
    sealed record Entry(string Name,string Search,Func<Task> Run, LaunchEntry? Launch = null) { public override string ToString()=>Name; }
    readonly Launcher owner;
    readonly LaunchEntries catalog;
    readonly ToolIcons.Renderer renderer = new();
    readonly TextBox input=new(){Dock=DockStyle.Fill,PlaceholderText="ツール名・アプリ名・コマンド（例：notepad, wt: search 報告書）"};
    readonly ListBox matches=new(){Dock=DockStyle.Fill,IntegralHeight=false,DrawMode=DrawMode.OwnerDrawFixed};
    readonly Label hint=NativeUi.Description("↑↓ 選択 / Enter 実行 / Esc 閉じる / cmd: 直接 / terminal: コンソール保持 / wt: 共通コマンド");
    Entry[] entries=[];
    bool executing, resetFilter, queued, stale = true;
    internal CommandPalette(Launcher owner, LaunchEntries catalog) : base(owner)
    {
        this.owner=owner;this.catalog=catalog;Text="Win Tools | コマンドパレット";AutoScaleMode=AutoScaleMode.Dpi;
        ClientSize=LogicalToDeviceUnits(DefaultPaletteSize);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(12),ColumnCount=1,RowCount=3};
        layout.ColumnStyles.Add(new(SizeType.Percent,100));
        hint.Dock=DockStyle.Fill;
        // The auto-sized help row must wrap within the same width as the results.
        void WrapHint() => hint.MaximumSize=new Size(Math.Max(1,layout.ClientSize.Width-layout.Padding.Horizontal-hint.Margin.Horizontal),0);
        layout.ClientSizeChanged+=(_,_)=>WrapHint();
        layout.PaddingChanged+=(_,_)=>WrapHint();
        hint.MarginChanged+=(_,_)=>WrapHint();
        layout.RowStyles.Add(new(SizeType.AutoSize));layout.RowStyles.Add(new(SizeType.Percent,100));layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(input,0,0);layout.Controls.Add(matches,0,1);layout.Controls.Add(hint,0,2);Controls.Add(layout);
        input.TextChanged+=(_,_)=>{if(Visible)Filter();};matches.DoubleClick+=(_,_)=>_=Execute();
        VisibleChanged += (_, _) => { if (!Visible && input.TextLength != 0) { input.Clear(); resetFilter = true; QueuePrepare(); } };
        owner.StylePopup(this);
        void Metrics() => matches.ItemHeight=Math.Max(matches.Font.Height+6,24*matches.DeviceDpi/96);
        matches.FontChanged+=(_,_)=>Metrics();
        matches.HandleCreated+=(_,_)=>Metrics();matches.DpiChangedAfterParent+=(_,_)=>Metrics();Metrics();
        matches.DrawItem+=(_,e)=>
        {
            if(e.Index<0||matches.Items[e.Index] is not Entry entry)return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            Color background = selected ? NativeUi.Primary(owner.DarkTheme) : matches.BackColor;
            Color foreground = selected ? ThemeColors.Foreground(background) : matches.ForeColor;
            using (var brush = new SolidBrush(background)) e.Graphics.FillRectangle(brush,e.Bounds);
            int side=e.Bounds.Height-4;
            var iconBox=new Rectangle(e.Bounds.X+4,e.Bounds.Y+2,side,side);
            if(entry.Launch is { } launch)renderer.DrawEntry(e.Graphics,iconBox,launch,foreground);
            else renderer.Draw(e.Graphics,iconBox,null,"terminal",foreground);
            int left=e.Bounds.X+side+10;
            var label=new Rectangle(left,e.Bounds.Y,Math.Max(1,Math.Min(e.Bounds.Right,matches.ClientSize.Width)-left-4),e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics,entry.Name,matches.Font,label,foreground,
                TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
            e.DrawFocusRectangle();
        };
        catalog.LocalChanged+=Reload;catalog.AppsChanged+=Reload;
        Disposed+=(_,_)=>{catalog.LocalChanged-=Reload;catalog.AppsChanged-=Reload;renderer.Dispose();};
    }
    void Reload()
    {
        stale = true;
        if (Visible) PrepareEntries(); else QueuePrepare();
    }
    void QueuePrepare()
    {
        if (queued || !IsHandleCreated || IsDisposed) return;
        queued = true;
        BeginInvoke(() => { queued = false; if (!Visible && !IsDisposed) PrepareEntries(); });
    }
    internal void PrepareEntries()
    {
        if (!stale && !resetFilter) return;
        string? selected = resetFilter ? null : (matches.SelectedItem as Entry)?.Launch?.Id;
        if (stale) entries = catalog.All.Select(t => new Entry(t.ToString(), t.Search, t.Run, t)).ToArray();
        stale = resetFilter = false;
        Filter();
        if(selected!=null)
        {
            for(int i=0;i<matches.Items.Count;i++)
                if(matches.Items[i] is Entry { Launch: { } launch } && launch.Id==selected){matches.SelectedIndex=i;break;}
        }
    }
    internal void Dismiss() => Hide();
    internal void PlaceCentered(Rectangle area) => Place(this, area, null, DefaultPaletteSize);
    internal void Reveal(bool run = false)
    {
        if (executing || IsDisposed || !owner.CanOpenPalette) return;
        if (!run && Visible && ActiveForm == this) { Dismiss(); return; }
        if (run)
        {
            input.Text = "cmd: ";
            input.SelectionStart = input.TextLength;
            if (!Visible) Filter();
        }
        else PrepareEntries();
        Present(input, DefaultPaletteSize, center: true);
    }
    void Filter()
    {
        string text=input.Text.Trim();bool terminal=text.StartsWith("terminal:",StringComparison.OrdinalIgnoreCase);bool explicitCommand=terminal||WorkspaceTargets.IsCommand(text);
        if(text.StartsWith("wt:",StringComparison.OrdinalIgnoreCase))
        {
            FilterShared(text[3..].Trim());return;
        }
        var words=text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        matches.BeginUpdate();
        try
        {
            matches.Items.Clear();
            if(words.Length==0)matches.Items.AddRange(entries);
            else if(!explicitCommand)matches.Items.AddRange(entries.Where(x=>words.All(w=>x.Search.Contains(w,StringComparison.OrdinalIgnoreCase)||x.Name.Contains(w,StringComparison.OrdinalIgnoreCase))).ToArray());
            if(text.Length>0)
            {
                string body=terminal?text[9..].Trim():explicitCommand?WorkspaceTargets.CommandBody(text):text;
                if(body.Length>0)matches.Items.Add(new Entry((terminal?"ターミナルで実行: ":"コマンド実行: ")+body,"",()=>{
                    var start=WorkspaceTargets.CommandStartInfo("cmd: "+body);
                    if(terminal)start.Arguments="/d /s /k \""+body+"\"";
                    using var process=Process.Start(start)??throw new IOException("コマンドを起動できません。");return Task.CompletedTask;
                }));
            }
            if(matches.Items.Count>0)matches.SelectedIndex=0;
        }
        finally{matches.EndUpdate();}
    }
    void FilterShared(string command)
    {
        matches.BeginUpdate();
        try
        {
            matches.Items.Clear();
            foreach(var spec in CommandRegistry.All.Where(s=>s.Id.StartsWith(command,StringComparison.OrdinalIgnoreCase) ||
                command.Equals(s.Id,StringComparison.OrdinalIgnoreCase) || command.StartsWith(s.Id+" ",StringComparison.OrdinalIgnoreCase)))
            {
                matches.Items.Add(new Entry(spec.Usage,"",async()=>{
                    string body=command;
                    // Prompt for missing arguments instead of launching a shell.
                    if(body.Length<spec.Id.Length || !body.StartsWith(spec.Id,StringComparison.OrdinalIgnoreCase))body=spec.Id;
                    string[] arguments=CommandLine.Split(body);
                    int required=spec.MinArgs;
                    if(arguments.Length<spec.Id.Split(' ').Length+required)
                    {
                        using var ask=new Form{Text=spec.Usage,Width=680,Height=160,StartPosition=FormStartPosition.CenterScreen};
                        var field=new TextBox{Dock=DockStyle.Top,Text=body};
                        var ok=Launcher.Button("実行",()=>ask.DialogResult=DialogResult.OK);ok.Dock=DockStyle.Bottom;
                        ask.Controls.Add(field);ask.Controls.Add(ok);ask.AcceptButton=ok;owner.Theme(ask);
                        if(ask.ShowDialog()!=DialogResult.OK)return;
                        arguments=CommandLine.Split(field.Text);
                    }
                    var parsed=CommandLine.Parse(arguments);
                    // Palette is an interactive local surface, not MCP. Output file option remains CLI-only.
                    if(parsed.Output!=null)throw new ArgumentException("--output はCLIで指定してください。");
                    using var cancel=new CancellationTokenSource();
                    using var resultForm=new Form{Text=parsed.Spec.Id,Width=900,Height=650,StartPosition=FormStartPosition.CenterScreen};
                    var resultText=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,Text="実行中…"};
                    resultForm.Controls.Add(resultText);owner.Theme(resultForm);
                    resultForm.FormClosed+=(_,_)=>cancel.Cancel();
                    resultForm.Show();
                    try
                    {
                        var result=await Task.Run(()=>CommandRegistry.Execute(parsed.Spec.Id,parsed.Args,false,cancel.Token));
                        if(!resultForm.IsDisposed)resultText.Text=System.Text.Json.JsonSerializer.Serialize(result,new System.Text.Json.JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
                    }
                    catch(Exception e){if(!resultForm.IsDisposed)resultText.Text=e.Message;}
                    if(!resultForm.IsDisposed)
                    {
                        var closed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        resultForm.FormClosed+=(_,_)=>closed.TrySetResult(true);
                        await closed.Task;
                    }
                }));
            }
            if(matches.Items.Count>0)matches.SelectedIndex=0;
        }
        finally{matches.EndUpdate();}
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
    {
        if(keyData==Keys.Escape){Dismiss();return true;}
        if(keyData==Keys.Enter){_=Execute();return true;}
        if((keyData is Keys.Up or Keys.Down) && matches.Items.Count>0){matches.SelectedIndex=Math.Clamp(matches.SelectedIndex+(keyData==Keys.Down?1:-1),0,matches.Items.Count-1);return true;}
        return base.ProcessCmdKey(ref msg,keyData);
    }
    async Task Execute()
    {
        if(executing||!owner.CanOpenPalette||matches.SelectedItem is not Entry entry)return;
        executing=true;Dismiss();
        try{await entry.Run();}
        catch(Exception e){MessageBox.Show(e.Message,"Win Tools | コマンドパレット");}
        finally{executing=false;}
    }
}
