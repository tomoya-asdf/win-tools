using System.Text;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using PdfDocument = Windows.Data.Pdf.PdfDocument;
using PdfPageRenderOptions = Windows.Data.Pdf.PdfPageRenderOptions;

enum PdfReadMode { Auto, Text, Ocr }

static class DocumentOcr
{
    internal static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".gif"];
    internal const int MaxTextLength = 2_000_000;

    static OcrEngine CreateEngine()
    {
        var preferred = OcrEngine.TryCreateFromUserProfileLanguages();
        if (preferred != null) return preferred;
        foreach (var language in OcrEngine.AvailableRecognizerLanguages)
            if (OcrEngine.TryCreateFromLanguage(language) is { } engine) return engine;
        throw new InvalidOperationException("認識に使える Windows の OCR 言語がありません。Windows の言語オプションで OCR を追加してください。");
    }

    static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    internal static IEnumerable<(string Location, string Text)> Read(string path, string extension, Action<string> onOcrError, PdfReadMode mode = PdfReadMode.Auto)
    {
        if (extension == ".pdf") return mode == PdfReadMode.Ocr ? ReadPdfOcr(path,onOcrError) : ReadPdf(path, onOcrError,mode);
        if (ImageExtensions.Contains(extension)) return ReadImage(path, extension);
        throw new NotSupportedException("対応する PDF または画像を選択してください。");
    }

    static IEnumerable<(string, string)> ReadPdf(string path, Action<string> onOcrError, PdfReadMode mode)
    {
        using var stream = Open(path);
        using var textPdf = UglyToad.PdfPig.PdfDocument.Open(stream);
        using var imageStream = Open(path);
        using var randomAccess = imageStream.AsRandomAccessStream();
        PdfDocument? imagePdf = null;
        OcrEngine? engine = null;
        bool rendererUnavailable = false;
        foreach (var page in textPdf.GetPages())
        {
            var text = ContentOrderTextExtractor.GetText(page);
            if (mode == PdfReadMode.Auto && string.IsNullOrWhiteSpace(text) && !rendererUnavailable)
            {
                try
                {
                    engine ??= CreateEngine();
                    imagePdf ??= PdfDocument.LoadFromStreamAsync(randomAccess).AsTask().GetAwaiter().GetResult();
                    text = ReadPdfPage(imagePdf, engine, (uint)(page.Number - 1)).GetAwaiter().GetResult();
                }
                catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException or
                    UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
                {
                    rendererUnavailable = imagePdf == null;
                    onOcrError($"Page {page.Number}　{e.Message}");
                }
            }
            yield return ($"Page {page.Number}", text);
        }
    }

    static IEnumerable<(string,string)> ReadPdfOcr(string path, Action<string> onOcrError)
    {
        using var stream=Open(path);
        using var randomAccess=stream.AsRandomAccessStream();
        var pdf=PdfDocument.LoadFromStreamAsync(randomAccess).AsTask().GetAwaiter().GetResult();
        var engine=CreateEngine();
        for(uint i=0;i<pdf.PageCount;i++)
        {
            string text="";
            try { text=ReadPdfPage(pdf,engine,i).GetAwaiter().GetResult(); }
            catch(Exception ex) when(ex is IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            { onOcrError($"Page {i+1}　{ex.Message}"); }
            yield return ($"Page {i+1}",text);
        }
    }

    static async Task<string> ReadPdfPage(PdfDocument pdf, OcrEngine engine, uint index)
    {
        using var page = pdf.GetPage(index);
        using var bitmap = new InMemoryRandomAccessStream();
        double width = page.Size.Width;
        double height = page.Size.Height;
        double scale = Math.Min(3.0, OcrEngine.MaxImageDimension / Math.Max(width, height));
        var options = new PdfPageRenderOptions
        {
            DestinationWidth = Math.Max(1u, (uint)(width * scale)),
            DestinationHeight = Math.Max(1u, (uint)(height * scale))
        };
        await page.RenderToStreamAsync(bitmap, options);
        bitmap.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(bitmap);
        return await Recognize(await decoder.GetFrameAsync(0), engine);
    }

    static IEnumerable<(string, string)> ReadImage(string path, string extension)
    {
        var engine = CreateEngine();
        using var stream = Open(path);
        using var randomAccess = stream.AsRandomAccessStream();
        var decoder = BitmapDecoder.CreateAsync(randomAccess).AsTask().GetAwaiter().GetResult();
        uint count = extension is ".tif" or ".tiff" ? decoder.FrameCount : 1;
        for (uint i = 0; i < count; i++)
        {
            var frame = decoder.GetFrameAsync(i).AsTask().GetAwaiter().GetResult();
            yield return (count > 1 ? $"Page {i + 1}" : "Image", Recognize(frame, engine).GetAwaiter().GetResult());
        }
    }

    static async Task<string> Recognize(BitmapFrame frame, OcrEngine engine)
    {
        uint width = frame.PixelWidth;
        uint height = frame.PixelHeight;
        double scale = Math.Min(1.0, (double)OcrEngine.MaxImageDimension / Math.Max(width, height));
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1u, (uint)(width * scale)),
            ScaledHeight = Math.Max(1u, (uint)(height * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant
        };
        using var bitmap = await frame.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
            transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        var result = await engine.RecognizeAsync(bitmap);
        return string.Join(Environment.NewLine, result.Lines.Select(line => line.Text));
    }

    internal static string ToText(string path, Action<string> onOcrError, PdfReadMode mode = PdfReadMode.Auto)
    {
        var output = new StringBuilder();
        foreach (var (location, text) in Read(path, Path.GetExtension(path).ToLowerInvariant(), onOcrError, mode))
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            if (output.Length > 0) output.AppendLine().AppendLine();
            if (location != "Image") output.Append('[').Append(location).AppendLine("]");
            int count = Math.Min(text.Length, MaxTextLength - output.Length);
            if (count > 0) output.Append(text, 0, count);
            if (count < text.Length || output.Length >= MaxTextLength)
            {
                output.AppendLine().AppendLine("（テキストの上限に達しました）");
                break;
            }
        }
        return output.ToString();
    }
}
