namespace WinTools;

// Read-only postconditions, independent of COM and IPC (mockable in smoke tests).
sealed class DesktopVerification(Func<Guid[]> list, Func<Guid> current, Func<Guid, string> name)
{
    internal bool Matches<T>(string[] args, T result) => args[0] switch
    {
        "create" => result is Guid id && id != Guid.Empty && list().Contains(id),
        "remove" => !list().Contains(Guid.Parse(args[1])),
        "switch" => current() == Guid.Parse(args[1]),
        "rename" => StringComparer.Ordinal.Equals(name(Guid.Parse(args[1])), args[2]),
        "reorder" => Array.IndexOf(list(), Guid.Parse(args[1])) == int.Parse(args[2]),
        _ => false
    };
    internal static bool Smoke()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var missing = Guid.NewGuid();
        var verification = new DesktopVerification(() => [a, b], () => a, _ => "duplicate");
        return verification.Matches(["create"], b) && !verification.Matches(["create"], missing) &&
            verification.Matches(["remove", missing.ToString()], true) && !verification.Matches(["remove", a.ToString()], true) &&
            verification.Matches(["switch", a.ToString()], true) && !verification.Matches(["switch", b.ToString()], true) &&
            verification.Matches(["rename", b.ToString(), "duplicate"], true) && !verification.Matches(["rename", b.ToString(), "different"], true) &&
            verification.Matches(["reorder", b.ToString(), "1"], true) && !verification.Matches(["reorder", b.ToString(), "0"], true);
    }
}
