using System.IO.Compression;
using System.Text.RegularExpressions;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Geometry;
using UglyToad.PdfPig.Graphics;
using UglyToad.PdfPig.Graphics.Operations;
using UglyToad.PdfPig.Outline.Destinations;
using UglyToad.PdfPig.Parser;
using UglyToad.PdfPig.PdfFonts;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace BreakingB.Ai;

/// <summary>
/// Reads a page anyone may have written with a bound on the work, not only on the bytes (SEC-06): a small file can
/// unfold into gigabytes. Each document is measured before it is read in full, and one that goes past a limit is
/// refused as too large.
/// </summary>
internal static partial class PageReader
{
    /// <summary>Tags in a web page: a fee schedule of 20,000 rows of five cells has about this many.</summary>
    public const int MostTags = 250_000;

    /// <summary>Pages in a PDF.</summary>
    public const int MostPages = 500;

    /// <summary>Drawing instructions on one page of a PDF, or letters.</summary>
    public const int MostSteps = 300_000;

    /// <summary>What one page of a PDF, and what the whole of it, may unpack to.</summary>
    public const int MostPageBytes = 4 * 1024 * 1024;
    public const int MostDocumentBytes = 64 * 1024 * 1024;

    // Inline styling takes no part in the text or its rows, and a parser repeats it for every block it spans, so a few
    // hundred such tags can multiply a page. A space stands in for each, so no new tag forms from what is left.
    [GeneratedRegex(@"</?(?:b|big|code|em|font|i|nobr|s|small|strike|strong|tt|u)(?=[\s/>])[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Styling();

    public static IHtmlDocument Html(string markup)
    {
        if (markup.AsSpan().Count('<') > MostTags)
        {
            throw TooLarge();
        }

        return new HtmlParser().ParseDocument(Styling().Replace(markup, " "));
    }

    /// <summary>The text of a PDF, page by page; stops when the time is up.</summary>
    public static string Pdf(byte[] bytes, CancellationToken cancellationToken)
    {
        var limits = new Limits(cancellationToken);
        try
        {
            using var pdf = PdfDocument.Open(bytes, new ParsingOptions { FilterProvider = limits });
            if (pdf.NumberOfPages > MostPages)
            {
                throw TooLarge();
            }

            pdf.AddPageFactory<Measured, Measure>();
            var text = new List<string>();
            for (var number = 1; number <= pdf.NumberOfPages; number++)
            {
                limits.StartPage();
                pdf.GetPage<Measured>(number);
                limits.StartPage();
                text.Add(ContentOrderTextExtractor.GetText(pdf.GetPage(number)));
            }

            return string.Join('\n', text);
        }
        catch (Exception e) when (e is not (OperationCanceledException or FetchException))
        {
            // The library may wrap what a limit threw.
            cancellationToken.ThrowIfCancellationRequested();
            throw limits.Passed ? TooLarge() : new FetchException(FetchFailure.WrongContent, "The PDF could not be read.");
        }
    }

    private static FetchException TooLarge() => new(FetchFailure.TooLarge, "The page is too large to check.");

    /// <summary>What one document has used of its limits. It unpacks every stream, so it counts what each one gives.</summary>
    private sealed class Limits(CancellationToken cancellationToken) : IFilterProvider
    {
        private long _document;
        private long _page;
        private int _steps;
        private bool _inPage;

        public bool Passed { get; private set; }

        public void StartPage()
        {
            cancellationToken.ThrowIfCancellationRequested();
            (_page, _steps, _inPage) = (0, 0, true);
        }

        public void Step(int steps = 1)
        {
            _steps += steps;
            Require(_steps <= MostSteps);
            cancellationToken.ThrowIfCancellationRequested();
        }

        public void Unpacked(long length)
        {
            _document += length;
            _page += length;
            // Opening the document unpacks its lists of objects, which belong to no page.
            Require((!_inPage || _page <= MostPageBytes) && _document <= MostDocumentBytes);
        }

        public void Require(bool within)
        {
            if (!within)
            {
                Passed = true;
                throw TooLarge();
            }
        }

        public IReadOnlyList<IFilter> GetFilters(DictionaryToken dictionary) => Wrap(DefaultFilterProvider.Instance.GetFilters(dictionary));

        public IReadOnlyList<IFilter> GetNamedFilters(IReadOnlyList<NameToken> names) => Wrap(DefaultFilterProvider.Instance.GetNamedFilters(names));

        public IReadOnlyList<IFilter> GetAllFilters() => Wrap(DefaultFilterProvider.Instance.GetAllFilters());

        private IReadOnlyList<IFilter> Wrap(IReadOnlyList<IFilter> filters) => [.. filters.Select(f => new Counted(f, this))];
    }

    private sealed class Counted(IFilter filter, Limits limits) : IFilter
    {
        // The most these two older forms of packing can grow by would pass the page's limit from about this size.
        private const int MostRepeated = 32 * 1024;

        public bool IsSupported => filter.IsSupported;

        public Memory<byte> Decode(Memory<byte> input, DictionaryToken streamDictionary, IFilterProvider filterProvider, int filterIndex)
        {
            if (filter is FlateFilter)
            {
                limits.Require(Inflated(input) <= MostPageBytes);
            }
            else if (filter is LzwFilter or RunLengthFilter)
            {
                limits.Require(input.Length <= MostRepeated);
            }

            var output = filter.Decode(input, streamDictionary, filterProvider, filterIndex);
            limits.Unpacked(output.Length);
            return output;
        }

        // Counted without being kept, and no further than the limit.
        private static long Inflated(Memory<byte> input)
        {
            var buffer = new byte[64 * 1024];
            long total = 0;
            try
            {
                using var stream = new ZLibStream(new MemoryStream(input.ToArray()), CompressionMode.Decompress);
                while (total <= MostPageBytes && stream.Read(buffer) is > 0 and var read)
                {
                    total += read;
                }
            }
            catch (InvalidDataException)
            {
                // A damaged stream: the library's own reading says what it can still use.
            }

            return total;
        }
    }

    private sealed record Measured;

    /// <summary>Goes through a page's drawing instructions as reading it would, keeping nothing.</summary>
    private sealed class Measure(
        IPdfTokenScanner scanner, IResourceStore resources, ILookupFilterProvider filters, IPageContentParser parser, ParsingOptions options)
        : BasePageFactory<Measured>(scanner, resources, filters, parser, options), IPageFactory<Measured>
    {
        private readonly Limits _limits = (Limits)options.FilterProvider!;

        Measured IPageFactory<Measured>.Create(int number, DictionaryToken dictionary, PageTreeMembers members, NamedDestinations destinations)
        {
            // A page's content may be a list naming the same stream many times over, and an unpacked one passes no filter.
            var contents = Resolved(dictionary.Data.GetValueOrDefault(NameToken.Contents.Data));
            IEnumerable<IToken?> parts = contents is ArrayToken list ? list.Data.Select(Resolved) : [contents];
            var length = 0L;
            foreach (var part in parts)
            {
                length += part is StreamToken stream ? stream.Data.Length : 0;
                _limits.Require(length <= MostPageBytes);
            }

            return Create(number, dictionary, members, destinations);
        }

        private IToken? Resolved(IToken? token) => token is IndirectReferenceToken reference ? PdfScanner.Get(reference.Data)?.Data : token;

        protected override Measured ProcessPage(
            int pageNumber, DictionaryToken dictionary, NamedDestinations namedDestinations, MediaBox mediaBox, CropBox cropBox, UserSpaceUnit userSpaceUnit,
            PageRotationDegrees rotation, TransformationMatrix initialMatrix, IReadOnlyList<IGraphicsStateOperation> operations) =>
            new Steps(_limits, pageNumber, ResourceStore, PdfScanner, PageContentParser, FilterProvider, cropBox, userSpaceUnit, rotation, initialMatrix, ParsingOptions).Process(pageNumber, operations);
    }

    private sealed class Steps(
        Limits limits, int pageNumber, IResourceStore resources, IPdfTokenScanner scanner, IPageContentParser parser, ILookupFilterProvider filters,
        CropBox cropBox, UserSpaceUnit unit, PageRotationDegrees rotation, TransformationMatrix matrix, ParsingOptions options)
        : BaseStreamProcessor<Measured>(pageNumber, resources, scanner, parser, filters, cropBox, unit, rotation, matrix, options)
    {
        public override Measured Process(int pageNumberCurrent, IReadOnlyList<IGraphicsStateOperation> operations)
        {
            ProcessOperations(operations);
            return new Measured();
        }

        // Also what a form on the page draws, each time it is drawn.
        protected override void ProcessOperations(IReadOnlyList<IGraphicsStateOperation> operations)
        {
            limits.Step(operations.Count);
            base.ProcessOperations(operations);
        }

        protected override void ProcessFormXObject(StreamToken formStream, NameToken xObjectName)
        {
            limits.Step();
            base.ProcessFormXObject(formStream, xObjectName);
        }

        public override void RenderGlyph(
            IFont font, CurrentGraphicsState currentState, double fontSize, double pointSize, int code, string unicode, long currentOffset,
            in TransformationMatrix renderingMatrix, in TransformationMatrix textMatrix, in TransformationMatrix transformationMatrix, CharacterBoundingBox characterBoundingBox) =>
            limits.Step();

        protected override void RenderXObjectImage(XObjectContentRecord xObjectContentRecord)
        {
        }

        protected override void RenderInlineImage(InlineImage inlineImage)
        {
        }

        protected override void ClipToRectangle(PdfRectangle rectangle, FillingRule clippingRule)
        {
        }

        public override void BeginSubpath()
        {
        }

        public override PdfPoint? CloseSubpath() => null;

        public override void StrokePath(bool close)
        {
        }

        public override void FillPath(FillingRule fillingRule, bool close)
        {
        }

        public override void FillStrokePath(FillingRule fillingRule, bool close)
        {
        }

        public override void MoveTo(double x, double y)
        {
        }

        public override void BezierCurveTo(double x2, double y2, double x3, double y3)
        {
        }

        public override void BezierCurveTo(double x1, double y1, double x2, double y2, double x3, double y3)
        {
        }

        public override void LineTo(double x, double y)
        {
        }

        public override void Rectangle(double x, double y, double width, double height)
        {
        }

        public override void EndPath()
        {
        }

        public override void ClosePath()
        {
        }

        public override void ModifyClippingIntersect(FillingRule clippingRule)
        {
        }

        public override void BeginMarkedContent(NameToken name, NameToken? propertyDictionaryName, DictionaryToken? properties)
        {
        }

        public override void EndMarkedContent()
        {
        }

        public override void PaintShading(NameToken shadingName)
        {
        }
    }
}
