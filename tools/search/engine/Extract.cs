using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
static class Extract {
 public static readonly string[] TextExt=".txt .log .csv .tsv .json .xml .md .html .htm .c .cpp .h .hpp .py .ps1 .psm1 .hex .dbc .a2l .ini .yaml .yml .js .ts .sql .bat .java .cs".Split(' ');
 public static readonly string[] OfficeExt=".xlsx .xlsm .docx .docm .pptx .pptm .vsdx .vsdm".Split(' ');
 static readonly Encoding Utf8 = new UTF8Encoding(false,true);
 static string DecodeText(FileStream stream)
 {
  // Decode the opened snapshot directly, without a second full-size copy.
  var bytes = GC.AllocateUninitializedArray<byte>(checked((int)stream.Length));
  stream.ReadExactly(bytes);
  try
  {
   if (bytes.Length >= 2 && bytes[0]==255 && bytes[1]==254) return Encoding.Unicode.GetString(bytes);
   if (bytes.Length >= 2 && bytes[0]==254 && bytes[1]==255) return Encoding.BigEndianUnicode.GetString(bytes);
   return Utf8.GetString(bytes);
  }
  catch (DecoderFallbackException)
  {
   return Encoding.GetEncoding(932,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback).GetString(bytes);
  }
 }
 static bool Is(XElement e,string n)=>e.Name.LocalName==n;
 static string Text(XElement e)=>string.Concat(e.Descendants().Where(x=>Is(x,"t")||Is(x,"Text")).Select(x=>x.Value));
 static XDocument Xml(ZipArchiveEntry e){if(e.Length>32*1024*1024)throw new InvalidDataException("XML too large");using var s=e.Open();using var r=XmlReader.Create(s,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=32*1024*1024});return XDocument.Load(r);}
 public static IEnumerable<(string,string)> Read(string path,string ext,Action<string> onOcrError){
 if(ext==".pdf"||DocumentOcr.ImageExtensions.Contains(ext)){foreach(var portion in DocumentOcr.Read(path,ext,onOcrError))yield return portion;yield break;}
 using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
 if(TextExt.Contains(ext)){
 string text=DecodeText(stream);
 if(text.Contains('\0'))throw new InvalidDataException("Binary text");using var reader=new StringReader(text.TrimStart('\uFEFF'));string? line;int n=0;while((line=reader.ReadLine())!=null){n++;if(!string.IsNullOrWhiteSpace(line))yield return ($"Line {n}",line);}yield break;}
 if(!OfficeExt.Contains(ext))yield break;using var z=new ZipArchive(stream,ZipArchiveMode.Read);if(z.Entries.Sum(x=>x.Length)>256L*1024*1024)throw new InvalidDataException("Expanded file too large");
 if(ext is ".xlsx" or ".xlsm"){var shared=z.GetEntry("xl/sharedStrings.xml") is { } sh?Xml(sh).Descendants().Where(x=>Is(x,"si")).Select(Text).ToArray():[];var sheetNames=new Dictionary<string,string>();if(z.GetEntry("xl/workbook.xml") is {} wb&&z.GetEntry("xl/_rels/workbook.xml.rels") is {} rel){var targets=Xml(rel).Descendants().Where(x=>Is(x,"Relationship")).ToDictionary(x=>(string?)x.Attribute("Id")??"",x=>(string?)x.Attribute("Target")??"");foreach(var s in Xml(wb).Descendants().Where(x=>Is(x,"sheet"))){var id=s.Attributes().FirstOrDefault(x=>x.Name.LocalName=="id")?.Value;if(id!=null&&targets.TryGetValue(id,out var target)){var name=target.StartsWith('/')?target.TrimStart('/'):"xl/"+target;sheetNames[name]=(string?)s.Attribute("name")??name;}}}foreach(var e in z.Entries.Where(x=>Regex.IsMatch(x.FullName,@"^xl/worksheets/sheet\d+\.xml$"))){foreach(var c in Xml(e).Descendants().Where(x=>Is(x,"c"))){string v=c.Elements().FirstOrDefault(x=>Is(x,"v"))?.Value??"";if((string?)c.Attribute("t")=="s"&&int.TryParse(v,out int idx)&&idx>=0&&idx<shared.Length)v=shared[idx];else if((string?)c.Attribute("t")=="inlineStr")v=Text(c);var formula=c.Elements().FirstOrDefault(x=>Is(x,"f"))?.Value??"";yield return ($"{sheetNames.GetValueOrDefault(e.FullName,Path.GetFileNameWithoutExtension(e.Name))} {(string?)c.Attribute("r")}",v+" "+formula);}}}
 else if(ext is ".docx" or ".docm"){foreach(var e in z.Entries.Where(x=>Regex.IsMatch(x.FullName,@"^word/(document|header\d+|footer\d+|footnotes|endnotes)\.xml$"))){int n=0;foreach(var p in Xml(e).Descendants().Where(x=>Is(x,"p")))yield return ($"{e.Name} paragraph {++n}",Text(p));}}
 else if(ext is ".pptx" or ".pptm"){foreach(var e in z.Entries.Where(x=>Regex.IsMatch(x.FullName,@"^ppt/slides/slide\d+\.xml$")))yield return (e.Name,Text(Xml(e).Root!));}
 else {foreach(var e in z.Entries.Where(x=>Regex.IsMatch(x.FullName,@"^visio/pages/page\d+\.xml$"))){foreach(var shape in Xml(e).Descendants().Where(x=>Is(x,"Shape")))yield return ($"{e.Name} shape {(string?)shape.Attribute("ID")}",string.Join(" ",shape.Elements().Where(x=>Is(x,"Text")).Select(x=>x.Value)));}}
 }
}
