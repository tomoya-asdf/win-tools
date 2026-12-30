using System.Text;
using System.Text.Json;

namespace WinTools;
static class CLIEntry
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented=true, Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    static void Help(string? id=null)
    {
        Console.WriteLine("Win Tools CLI "+typeof(CLIEntry).Assembly.GetName().Version!.ToString(3));
        foreach(var s in CommandRegistry.All.Where(x=>id==null||x.Id==id))
            Console.WriteLine($"  wintools-cli {s.Usage} — {s.Description}");
        Console.WriteLine("Options: --help --version --json --output <file> --limit <1-1000> --offset <0-100000>; -- ends options.");
    }
    static async Task<int> Main(string[] args)
    {
        Console.InputEncoding=Encoding.UTF8;Console.OutputEncoding=new UTF8Encoding(false);
        using var cts=new CancellationTokenSource();
        Console.CancelKeyPress+=(_,e)=>{e.Cancel=true;cts.Cancel();};
        try
        {
            if(args.Length==0||args is ["--help"] or ["-h"]){Help();return 0;}
            if(args is ["--version"]){Console.WriteLine(typeof(CLIEntry).Assembly.GetName().Version!.ToString(3));return 0;}
            var spec=CommandLine.Match(args);
            if(args.Skip(spec.Id.Split(' ').Length).ToArray() is ["--help"] or ["-h"]){Help(spec.Id);return 0;}
            var parsed=CommandLine.Parse(args,spec);
            var result=await CommandRegistry.Execute(parsed.Spec.Id,parsed.Args,false,cts.Token);
            string? output=parsed.Output;bool json=parsed.Json;
            string serialized=JsonSerializer.Serialize(result,Json);
            if(output!=null){File.WriteAllText(output,serialized,new UTF8Encoding(false));}
            else if(json)Console.WriteLine(serialized);
            else
            {
                using var doc=JsonDocument.Parse(serialized);
                if(doc.RootElement.TryGetProperty("rows",out var rows))
                {
                    foreach(var row in rows.EnumerateArray())Console.WriteLine(JsonSerializer.Serialize(row));
                    if(doc.RootElement.TryGetProperty("nextOffset",out var next)&&next.ValueKind!=JsonValueKind.Null)
                        Console.Error.WriteLine("Next offset: "+next);
                }
                else Console.WriteLine(serialized);
            }
            return 0;
        }
        catch(OperationCanceledException){Console.Error.WriteLine("Cancelled.");return 130;}
        catch(Exception e) when(e is ArgumentException or FormatException or OverflowException){Console.Error.WriteLine(e.Message);return 2;}
        catch(UnauthorizedAccessException e){Console.Error.WriteLine(e.Message);return 3;}
        catch(Exception e){Console.Error.WriteLine(e.Message);return 1;}
    }
}
