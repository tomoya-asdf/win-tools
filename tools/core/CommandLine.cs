using System.Runtime.InteropServices;

namespace WinTools;
internal sealed record ParsedCommand(CommandSpec Spec, CommandArgs Args, bool Json, string? Output);
internal static class CommandLine
{
    static readonly (CommandSpec Spec,string[] Words)[] Commands = CommandRegistry.All
        .OrderByDescending(x=>x.Id.Length).Select(x=>(x,x.Id.Split(' '))).ToArray();
    internal static CommandSpec Match(string[] args)
    {
        foreach (var (spec,words) in Commands)
            if (args.Length >= words.Length && args.AsSpan(0,words.Length).SequenceEqual(words,StringComparer.OrdinalIgnoreCase))
                return spec;
        throw new ArgumentException("Unknown command. Use --help.");
    }

    internal static ParsedCommand Parse(string[] args, CommandSpec? matched = null)
    {
        var spec=matched ?? Match(args);
        var rest=args.Skip(spec.Id.Split(' ').Length).ToArray();
        var vals=new List<string>();string? path=null,output=null;int limit=100,offset=0;bool hash=false,regex=false,json=false,literal=false;string? backend=null;
        var seen=new HashSet<string>();
        for(int i=0;i<rest.Length;i++)
        {
            var arg=rest[i];
            if(literal){vals.Add(arg);continue;}
            if(arg=="--"){literal=true;continue;}
            if(!arg.StartsWith("--")){vals.Add(arg);continue;}
            if(!seen.Add(arg))throw new ArgumentException("Duplicate option: "+arg);
            string Value()=>++i<rest.Length?rest[i]:throw new ArgumentException("Missing option value.");
            switch(arg)
            {
                case "--path":path=Value();break;
                case "--output":output=Value();break;
                case "--limit":limit=int.Parse(Value(),System.Globalization.CultureInfo.InvariantCulture);break;
                case "--offset":offset=int.Parse(Value(),System.Globalization.CultureInfo.InvariantCulture);break;
                case "--json":json=true;break;
                case "--hash":hash=true;break;
                case "--regex":regex=true;break;
                case "--backend":backend=Value();break;
                default:throw new ArgumentException("Unknown option: "+arg);
            }
        }
        return new(spec,new(vals.ToArray(),path,limit,offset,hash,regex,backend),json,output);
    }
    // Windows command-line quoting, not a shell parser. No shell is invoked.
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr CommandLineToArgvW(string commandLine,out int argc);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr ptr);
    internal static string[] Split(string command)
    {
        var ptr=CommandLineToArgvW("wintools-cli "+command,out int count);
        if(ptr==IntPtr.Zero)throw new ArgumentException("Invalid command line.");
        try{return Enumerable.Range(1,count-1).Select(i=>Marshal.PtrToStringUni(Marshal.ReadIntPtr(ptr,i*IntPtr.Size))!).ToArray();}
        finally{LocalFree(ptr);}
    }
}
