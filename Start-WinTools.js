var files = new ActiveXObject("Scripting.FileSystemObject");
var root = files.GetParentFolderName(WScript.ScriptFullName);
var shell = new ActiveXObject("WScript.Shell");
var powershell = shell.ExpandEnvironmentStrings("%SystemRoot%") +
    "\\System32\\WindowsPowerShell\\v1.0\\powershell.exe";

function quotePath(path) {
    // Backslashes immediately before a closing quote must be doubled.
    return '"' + path.replace(/(\\+)$/, "$1$1") + '"';
}

try {
    var options = "-NoProfile -Sta -ExecutionPolicy Bypass -WindowStyle Hidden -File ";
    var args = WScript.Arguments;
    if (args.length === 0) {
        options += quotePath(files.BuildPath(root, "Start-WinTools.ps1")) + " -ShowErrorDialog";
    } else if (args.length === 2) {
        options += quotePath(files.BuildPath(root, "tools\\temporary-save\\Copy-TemporaryItem.ps1")) +
            " -LiteralPath " + quotePath(args.Item(0)) + " -FolderPath " + quotePath(args.Item(1)) +
            " -Open -ShowErrorDialog";
    } else {
        throw new Error("Invalid Win Tools arguments.");
    }
    // ShellExecute accepts the arguments as-is, including percent signs in paths.
    new ActiveXObject("Shell.Application").ShellExecute(powershell, options, root, "open", 0);
} catch (error) {
    shell.Popup(error.message, 0, "Win Tools", 16);
    WScript.Quit(1);
}
