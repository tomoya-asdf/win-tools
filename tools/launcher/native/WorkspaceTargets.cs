using System.Diagnostics;
namespace WinTools;

// Keep existing Targets strings and layout keys compatible. Only the explicit cmd: prefix invokes a shell.
static class WorkspaceTargets
{
    const string CommandPrefix = "cmd:";
    internal const string InputHint = "1 行に 1 件：アプリ・ファイル・フォルダの絶対パス、HTTP(S) URL、または cmd: コマンド";
    internal const string CommandHint = "コマンドは起動・再起動・個別の「開く」で実行します。信頼できる内容のみ登録し、パスワードなどは入力しないでください。";
    internal static bool IsCommand(string target) => target.StartsWith(CommandPrefix, StringComparison.OrdinalIgnoreCase);
    internal static string CommandBody(string target) => target[CommandPrefix.Length..].Trim();
    internal static bool IsValid(string target) => !string.IsNullOrWhiteSpace(target) &&
        target.IndexOfAny(['\0', '\r', '\n']) < 0 && (IsCommand(target)
            ? CommandBody(target).Length is > 0 and <= 8000
            : Path.IsPathFullyQualified(target) ||
              (Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"));

    internal static string[] Parse(IEnumerable<string> lines)
    {
        var values = new List<string>();
        int lineNumber = 0;
        foreach (var line in lines)
        {
            lineNumber++;
            var value = line.Trim();
            if (value.Length == 0) continue;
            if (!IsValid(value)) throw new ArgumentException($"{lineNumber} 行目の登録内容を確認してください。\n{InputHint}\nコマンドは空欄不可、最大 8000 文字です。");
            values.Add(value);
        }
        if (values.Count == 0) throw new ArgumentException("起動する項目を 1 件以上登録してください。");
        return values.Distinct(StringComparer.Ordinal).ToArray();
    }

    internal static ProcessStartInfo CommandStartInfo(string target)
    {
        if (!IsCommand(target) || !IsValid(target)) throw new ArgumentException("登録コマンドが不正です。");
        // /d disables AutoRun. /s strips the outer pair of quotes, leaving the user's command intact.
        return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            UseShellExecute = false,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Arguments = "/d /s /c \"" + CommandBody(target) + "\""
        };
    }

    internal static void AddButtons(Form dialog, FlowLayoutPanel bar, TextBox targets, Func<string, Action, Button> button)
    {
        void Append(IEnumerable<string> paths)
        {
            targets.Lines = targets.Lines.Concat(paths).Select(line => line.Trim()).Where(line => line.Length != 0).ToArray();
            targets.SelectionStart = targets.TextLength;
            targets.ScrollToCaret();
        }
        bar.Controls.Add(button("アプリ・ファイルを追加", () =>
        {
            using var picker = new OpenFileDialog { Multiselect = true, Filter = "すべてのファイル|*.*" };
            if (picker.ShowDialog(dialog) == DialogResult.OK) Append(picker.FileNames);
        }));
        bar.Controls.Add(button("フォルダを追加", () =>
        {
            using var picker = new FolderBrowserDialog();
            if (picker.ShowDialog(dialog) == DialogResult.OK) Append([picker.SelectedPath]);
        }));
        bar.Controls.Add(button("コマンドを追加", () =>
        {
            using var prompt = new Form { Text = "コマンドを追加", Font = dialog.Font, StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(640, 220), MinimizeBox = false, MaximizeBox = false };
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12) };
            prompt.Controls.Add(panel); NativeUi.ResponsiveFields(panel);
            panel.Controls.Add(NativeUi.Description("cmd.exe で実行するコマンドを入力してください。例: start notepad.exe"));
            panel.Controls.Add(NativeUi.Description(CommandHint));
            var input = new TextBox { MaxLength = 8000, AccessibleName = "コマンド" };
            panel.Controls.Add(input);
            var actions = NativeUi.ActionRow(panel);
            var add = Launcher.Button("追加", () =>
            {
                var target = CommandPrefix + " " + input.Text.Trim();
                if (!IsValid(target)) { MessageBox.Show(prompt, "コマンドを 1 行で入力してください。", prompt.Text); return; }
                Append([target]); prompt.DialogResult = DialogResult.OK;
            });
            var cancel = Launcher.Button("キャンセル", () => prompt.DialogResult = DialogResult.Cancel);
            actions.Controls.AddRange([add, cancel]); prompt.AcceptButton = add; prompt.CancelButton = cancel;
            NativeUi.Apply(prompt, new Palette().Dark); NativeUi.FitToScreen(prompt, dialog); prompt.ShowDialog(dialog);
        }));
    }

    internal static string FailureLabel(string target) => IsCommand(target) ? "登録コマンド" : target;
}
