using System.Diagnostics;
using System.Text;

namespace WinTools;

static class NativeOcr
{
    internal const string Title = "画像のOCRテキスト化";

    internal static Form CreateForm()
    {
        var form = new Form { Text = Title, Icon = Program.AppIcon.Value, StartPosition = FormStartPosition.CenterScreen,
            ClientSize = new Size(1000, 650), MinimumSize = new Size(580, 360) };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var fileRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 };
        fileRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fileRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var file = new TextBox { Dock = DockStyle.Fill, Anchor = AnchorStyles.Left | AnchorStyles.Right, PlaceholderText = "PDF または画像のパス" };
        var status = NativeUi.Description("");
        var result = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, ScrollBars = RichTextBoxScrollBars.Vertical, DetectUrls = false };
        CancellationTokenSource? active = null;

        void Report(Action action)
        {
            try { action(); }
            catch (Exception e) { MessageBox.Show(form, e.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
        var browse = Launcher.Button("参照", () =>
        {
            using var picker = new OpenFileDialog { Filter = "PDF・画像|*.pdf;*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.gif" };
            if (picker.ShowDialog(form) == DialogResult.OK) file.Text = picker.FileName;
        });
        fileRow.Controls.Add(file, 0, 0); fileRow.Controls.Add(browse, 1, 0);
        var pdfMode = new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList, Width=220, Enabled=false };
        pdfMode.Items.AddRange(["PDF：文字抽出（テキスト層）", "PDF：OCR（全ページ）"]);
        pdfMode.SelectedIndex=0;
        file.TextChanged += (_,_) => pdfMode.Enabled = Path.GetExtension(file.Text.Trim().Trim('"')).Equals(".pdf",StringComparison.OrdinalIgnoreCase);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        var run = Launcher.Button("実行");
        var cancel = Launcher.Button("中止", () => active?.Cancel());
        var copy = Launcher.Button("コピー", () => Report(() => Clipboard.SetText(result.Text)));
        var save = Launcher.Button("テキストに保存", () => Report(() =>
        {
            using var picker = new SaveFileDialog { Filter = "テキスト|*.txt", FileName = "OCR.txt" };
            if (picker.ShowDialog(form) == DialogResult.OK) File.WriteAllText(picker.FileName, result.Text);
        }));
        actions.Controls.AddRange([pdfMode, run, cancel, copy, save]);
        cancel.Enabled = copy.Enabled = save.Enabled = false;
        run.Click += async (_, _) =>
        {
            var path = file.Text.Trim().Trim('"');
            if (!File.Exists(path)) { status.Text = "PDF または画像を選択してください。"; return; }
            using var stop = new CancellationTokenSource();
            active = stop;
            run.Enabled = fileRow.Enabled = copy.Enabled = save.Enabled = false;
            string mode = pdfMode.Enabled && pdfMode.SelectedIndex == 0 ? "text" : "ocr";
            pdfMode.Enabled=false;
            cancel.Enabled = true;
            result.Clear();
            status.Text = "テキストを取得しています…";
            try
            {
                var (text, warning) = await Recognize(path, mode, stop.Token);
                if (form.IsDisposed) return;
                result.Text = text;
                status.Text = warning.Length != 0 ? "一部のページを読み取れませんでした。" :
                    text.Length == 0 ? "テキストを検出できませんでした。" : "テキストを取得しました。";
                if (warning.Length != 0) MessageBox.Show(form, warning, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (OperationCanceledException) { status.Text = "中止しました。"; }
            catch (Exception e) { if (!form.IsDisposed) { status.Text = "取得できませんでした。"; MessageBox.Show(form, e.Message, Title); } }
            finally
            {
                active = null;
                run.Enabled = fileRow.Enabled = true;
                pdfMode.Enabled=Path.GetExtension(path).Equals(".pdf",StringComparison.OrdinalIgnoreCase);
                cancel.Enabled = false;
                copy.Enabled = save.Enabled = result.TextLength != 0;
            }
        };
        form.FormClosing += (_, e) => { if (active != null) { e.Cancel = true; active.Cancel(); } };
        form.Tag=(Func<bool>)(()=>{if(active==null)return true;active.Cancel();return false;});
        form.Disposed += (_, _) => active?.Cancel();
        form.AcceptButton = run;
        layout.Controls.Add(NativeUi.Description("画像は OCR、PDF は文字抽出または全ページ OCR を選択できます。"), 0, 0);
        layout.Controls.Add(fileRow, 0, 1);
        layout.Controls.Add(result, 0, 2);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        footer.Controls.Add(actions);
        footer.Controls.Add(status);
        layout.Controls.Add(footer, 0, 3);
        form.Controls.Add(layout);
        return form;
    }

    static async Task<(string Text, string Warning)> Recognize(string path, string mode, CancellationToken token)
    {
        if (!File.Exists(Program.SearchEngine)) throw new FileNotFoundException("検索エンジンがありません。");
        var start = new ProcessStartInfo(Program.SearchEngine) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        start.ArgumentList.Add("ocr");
        start.ArgumentList.Add(path);
        start.ArgumentList.Add(mode);
        using var process = Process.Start(start) ?? throw new IOException("検索エンジンを起動できませんでした。");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync();
            throw;
        }
        var warning = (await errors).Trim();
        if (process.ExitCode != 0) throw new IOException(warning);
        return (await output, warning);
    }
}
