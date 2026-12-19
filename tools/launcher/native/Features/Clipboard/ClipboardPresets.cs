using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WinTools;

sealed class ClipboardPresets : TableLayoutPanel
{
    const int Limit = 100;
    static readonly string Store = Path.Combine(Program.UserDir, "ClipboardPresets.json");
    sealed record Preset(string Name, byte[] Cipher);
    readonly ListBox names = new() { Dock = DockStyle.Fill, IntegralHeight = false, DisplayMember = nameof(Preset.Name) };
    readonly Label status = new() { AutoSize = true, Dock = DockStyle.Fill };
    List<Preset> items = [];
    bool loaded;

    internal ClipboardPresets(Launcher owner, Action<string> copy)
    {
        Dock = DockStyle.Fill; ColumnCount = 1; RowCount = 4; Padding = new Padding(8, 0, 0, 0);
        RowStyles.Add(new(SizeType.AutoSize)); RowStyles.Add(new(SizeType.Percent, 100));
        RowStyles.Add(new(SizeType.AutoSize)); RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(NativeUi.Heading("定型文（クリックでコピー）"), 0, 0);
        Controls.Add(names, 0, 1);
        Controls.Add(Launcher.Button("定型文を管理", () => { if (Load()) Manage(owner); }), 0, 2);
        Controls.Add(status, 0, 3);
        void Copy(int index)
        {
            if (index < 0 || index >= items.Count) return;
            try
            {
                var plain = UserDataProtection.Transform(items[index].Cipher, false);
                try { copy(Encoding.Unicode.GetString(plain)); }
                finally { CryptographicOperations.ZeroMemory(plain); }
                status.Text = "コピーしました。";
            }
            catch (Exception e) when (e is ExternalException or ArgumentException)
            { status.Text = "コピーできませんでした。登録内容やクリップボードの状態を確認してください。"; }
        }
        names.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Copy(names.IndexFromPoint(e.Location)); };
        names.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Copy(names.SelectedIndex); } };
        Load();
    }

    void RefreshNames() { names.DataSource = items.ToArray(); names.ClearSelected(); }
    bool Load()
    {
        if (loaded) return true;
        try
        {
            if (File.Exists(Store))
            {
                if (new FileInfo(Store).Length > 4 * 1024 * 1024) throw new InvalidDataException();
                var entries = JsonSerializer.Deserialize<List<Preset>>(File.ReadAllText(Store)) ?? throw new InvalidDataException();
                if (entries.Count > Limit || entries.Any(x => x == null || string.IsNullOrWhiteSpace(x.Name) || x.Cipher is not { Length: > 0 }))
                    throw new InvalidDataException();
                items = entries;
            }
            loaded = true; RefreshNames(); status.Text = ""; return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { status.Text = "定型文を読み込めません。保存ファイルは変更していません。"; return false; }
    }

    void Manage(Launcher owner)
    {
        using var form = new Form { Text = "定型文の管理", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(540, 420), MinimumSize = new Size(420, 350), Font = owner.Font };
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12) };
        form.Controls.Add(panel); NativeUi.ResponsiveFields(panel);
        panel.Controls.Add(NativeUi.Description("表示名にパスワードを入れないでください。本文は暗号化して保存します。コピー後は他のアプリから読み取れるため、重要な認証情報にはパスワード管理ツールを推奨します。"));
        var list = new ListBox { Height = 115, DisplayMember = nameof(Preset.Name) };
        panel.Controls.Add(list);
        panel.Controls.Add(NativeUi.Description("表示名"));
        var name = new TextBox { MaxLength = 100 }; panel.Controls.Add(name);
        panel.Controls.Add(NativeUi.Description("本文（更新時に空欄なら変更しません）"));
        var secret = new CheckBox { Text = "入力を隠す（1行）", AutoSize = true, Checked = true }; panel.Controls.Add(secret);
        var body = new TextBox { UseSystemPasswordChar = true, MaxLength = 8192 }; panel.Controls.Add(body);
        secret.CheckedChanged += (_, _) => {
            body.Clear(); body.Multiline = !secret.Checked; body.UseSystemPasswordChar = secret.Checked;
            body.Height = secret.Checked ? body.PreferredHeight : 65; body.ScrollBars = secret.Checked ? ScrollBars.None : ScrollBars.Vertical;
        };
        list.SelectedIndexChanged += (_, _) => { name.Text = (list.SelectedItem as Preset)?.Name ?? ""; body.Clear(); };
        void Refresh(int index) { list.DataSource = items.ToArray(); list.SelectedIndex = index; body.Clear(); }
        Refresh(-1);
        var bar = NativeUi.ActionRow(panel);
        void Apply(int mode)
        {
            try
            {
                int index = list.SelectedIndex;
                if (mode != 0 && index < 0) throw new ArgumentException("対象の定型文を選択してください。");
                var next = new List<Preset>(items);
                if (mode == 2)
                {
                    if (MessageBox.Show(form, "選択した定型文を削除しますか？", form.Text, MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                    next.RemoveAt(index); index = -1;
                }
                else
                {
                    if (mode == 0 && next.Count >= Limit) throw new ArgumentException($"登録は最大 {Limit} 件です。");
                    var label = name.Text.Trim();
                    if (label.Length == 0) throw new ArgumentException("表示名を入力してください。");
                    if (next.Where((_, i) => mode == 0 || i != index).Any(x => string.Equals(x.Name, label, StringComparison.OrdinalIgnoreCase)))
                        throw new ArgumentException("同じ表示名が登録されています。");
                    byte[] cipher;
                    if (body.TextLength == 0)
                    {
                        if (mode == 0) throw new ArgumentException("本文を入力してください。");
                        cipher = next[index].Cipher;
                    }
                    else
                    {
                        if (body.Text.Contains('\0')) throw new ArgumentException("本文に NUL 文字は使用できません。");
                        var plain = Encoding.Unicode.GetBytes(body.Text);
                        try { cipher = UserDataProtection.Transform(plain, true); }
                        finally { CryptographicOperations.ZeroMemory(plain); }
                    }
                    if (mode == 0) { index = next.Count; next.Add(new(label, cipher)); }
                    else next[index] = new(label, cipher);
                }
                NativeSettings.Atomic(Store, JsonSerializer.Serialize(next));
                items = next; Refresh(index); RefreshNames(); status.Text = "";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException)
            { MessageBox.Show(form, e.Message, form.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
        void Move(int delta)
        {
            int index = list.SelectedIndex;
            int target = index + delta;
            if (index < 0 || target < 0 || target >= items.Count) return;
            var next = new List<Preset>(items);
            (next[index], next[target]) = (next[target], next[index]);
            try
            {
                NativeSettings.Atomic(Store, JsonSerializer.Serialize(next));
                items = next;
                Refresh(target);
                RefreshNames();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { MessageBox.Show(form, e.Message, form.Text); }
        }
        var up = Launcher.Button("上へ", () => Move(-1));
        var down = Launcher.Button("下へ", () => Move(1));
        void SetMoveButtons()
        {
            up.Enabled = list.SelectedIndex > 0;
            down.Enabled = list.SelectedIndex >= 0 && list.SelectedIndex < items.Count - 1;
        }
        list.SelectedIndexChanged += (_, _) => SetMoveButtons();
        SetMoveButtons();
        bar.Controls.Add(up);
        bar.Controls.Add(down);
        bar.Controls.Add(Launcher.Button("追加", () => Apply(0)));
        bar.Controls.Add(Launcher.Button("更新", () => Apply(1)));
        bar.Controls.Add(Launcher.Button("削除", () => Apply(2)));
        var close = Launcher.Button("閉じる", form.Close); bar.Controls.Add(close); form.CancelButton = close;
        owner.Theme(form); form.ShowDialog(owner.DialogHost);
    }
}

static class UserDataProtection
{
    [StructLayout(LayoutKind.Sequential)] struct Blob { internal int Length; internal IntPtr Data; }
    [DllImport("crypt32.dll", SetLastError = true)] static extern bool CryptProtectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, uint flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true)] static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, uint flags, out Blob output);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr memory);

    internal static byte[] Transform(byte[] data, bool protect)
    {
        var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
        Blob output = default;
        try
        {
            var input = new Blob { Length = data.Length, Data = pin.AddrOfPinnedObject() };
            const uint noUi = 1; // CRYPTPROTECT_UI_FORBIDDEN; no machine-wide flag.
            bool ok = protect ? CryptProtectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, noUi, out output)
                              : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, noUi, out output);
            if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
            var result = new byte[output.Length];
            Marshal.Copy(output.Data, result, 0, result.Length);
            return result;
        }
        finally
        {
            pin.Free();
            if (output.Data != IntPtr.Zero)
            {
                if (!protect) for (int i = 0; i < output.Length; i++) Marshal.WriteByte(output.Data, i, 0);
                LocalFree(output.Data);
            }
        }
    }
}

static class PresetClipboard
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern uint RegisterClipboardFormat(string format);
    [DllImport("user32.dll", SetLastError = true)] static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll", SetLastError = true)] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr memory);
    static readonly uint Exclude = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    internal static bool Excluded => Exclude != 0 && IsClipboardFormatAvailable(Exclude);

    internal static void Copy(IntPtr owner, string text)
    {
        if (text.Length == 0 || text.Contains('\0')) throw new ArgumentException("コピーできない定型文です。");
        if (Exclude == 0) throw new ExternalException("履歴除外形式を登録できませんでした。");
        if (!OpenClipboard(owner)) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            if (!EmptyClipboard()) throw new Win32Exception(Marshal.GetLastWin32Error());
            // Publish the exclusion marker first. Never publish text without it.
            Put(Exclude, [0, 0, 0, 0]);
            var data = Encoding.Unicode.GetBytes(text + '\0');
            try { Put(13, data); } // CF_UNICODETEXT
            finally { CryptographicOperations.ZeroMemory(data); }
        }
        finally { CloseClipboard(); }
    }

    static void Put(uint format, byte[] bytes)
    {
        var memory = GlobalAlloc(2, (UIntPtr)bytes.Length); // GMEM_MOVEABLE
        if (memory == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var address = GlobalLock(memory);
            if (address == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try { Marshal.Copy(bytes, 0, address, bytes.Length); }
            finally { GlobalUnlock(memory); }
            if (SetClipboardData(format, memory) == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            memory = IntPtr.Zero; // Windows owns the handle after a successful SetClipboardData.
        }
        finally { if (memory != IntPtr.Zero) GlobalFree(memory); }
    }
}
