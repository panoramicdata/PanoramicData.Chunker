using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.Logging;
using PanoramicData.Chunker.Configuration;
using PanoramicData.Chunker.Interfaces;
using PanoramicData.Chunker.Models;
using PanoramicData.Chunker.Utilities;
using System.Text;

namespace PanoramicData.Chunker.Chunkers.Html;

/// <summary>
/// Chunks HTML documents by extracting semantic elements, headings, paragraphs, lists, tables, code blocks, and images.
/// Uses AngleSharp for robust HTML parsing and DOM manipulation.
/// </summary>
/// <remarks>
/// Initializes a new instance of the <see cref="HtmlDocumentChunker"/> class.
/// </remarks>
/// <param name="tokenCounter">Token counter for calculating chunk sizes.</param>
/// <param name="logger">Optional logger for diagnostic information.</param>
public partial class HtmlDocumentChunker(ITokenCounter tokenCounter, ILogger<HtmlDocumentChunker>? logger = null) : IDocumentChunker
{
	private static readonly string[] HtmlMarkers = ["<!doctype html", "<html", "<head>", "<body>", "<div", "<p>"];

	private readonly ITokenCounter _tokenCounter = tokenCounter ?? throw new ArgumentNullException(nameof(tokenCounter));

	/// <inheritdoc/>
	public DocumentType SupportedType => DocumentType.Html;

	/// <inheritdoc/>
	public async Task<bool> CanHandleAsync(Stream documentStream, CancellationToken cancellationToken)
	{
		// Read first 512 bytes to detect HTML
		var header = await ChunkFactory.PeekAsync(documentStream, 512, cancellationToken);
		if (header.Length == 0)
		{
			return false;
		}

		var content = Encoding.UTF8.GetString(header).ToLowerInvariant();
		return HtmlMarkers.Any(content.Contains);
	}

	/// <inheritdoc/>
	public Task<ChunkingResult> ChunkAsync(
		Stream documentStream,
		ChunkingOptions options,
		CancellationToken cancellationToken)
	{
		var context = new ChunkingContext();
		return ChunkRunner.RunAsync("HTML", documentStream, options, context.Chunks, logger, () => ExtractHtmlAsync(context, documentStream, cancellationToken));
	}

	private async Task ExtractHtmlAsync(ChunkingContext context, Stream documentStream, CancellationToken cancellationToken)
	{
		// A parser per run: AngleSharp does not document HtmlParser as safe to share between threads.
		var document = await new HtmlParser().ParseDocumentAsync(documentStream, cancellationToken);
		logger?.LogInformation("Parsed HTML document with {ElementCount} elements", document.All.Length);

		ExtractChunks(context, document);
	}

	private void ExtractChunks(ChunkingContext context, IHtmlDocument document)
	{
		foreach (var element in document.QuerySelectorAll("script, style").ToList())
		{
			element.Remove();
		}

		// Prefer <main>; <article> is not used because there may be several
		var mainContent = document.QuerySelector("main") ?? document.Body;
		if (mainContent == null)
		{
			logger?.LogWarning("No main content area found in HTML document");
			return;
		}

		ProcessElement(context, mainContent, parentId: null);
	}

	private void ProcessElement(ChunkingContext context, IElement element, Guid? parentId)
	{
		var tagName = element.TagName.ToLowerInvariant();

		if (IsStructuralElement(tagName))
		{
			ProcessStructuralElement(context, element, tagName, parentId);
		}
		else if (tagName == "li")
		{
			ProcessListItem(context, element, parentId);
		}
		else if (IsContentElement(tagName))
		{
			AddChunk(context, CreateContentChunk(context, element, parentId));
		}
		else if (tagName == "table")
		{
			AddChunk(context, CreateTableChunk(context, element, parentId));
		}
		else if (tagName == "img")
		{
			AddChunk(context, CreateImageChunk(context, element, parentId));
		}
		else
		{
			ProcessChildren(context, element, parentId);
		}
	}

	private void ProcessChildren(ChunkingContext context, IElement element, Guid? parentId)
	{
		foreach (var child in element.Children)
		{
			ProcessElement(context, child, parentId);
		}
	}

	private void ProcessStructuralElement(ChunkingContext context, IElement element, string tagName, Guid? parentId)
	{
		var headingLevel = GetHeadingLevel(tagName);
		var actualParentId = headingLevel.HasValue ? ResolveHeadingParent(context, headingLevel.Value) : parentId;

		var structuralChunk = CreateStructuralChunk(context, element, actualParentId);
		context.Chunks.Add(structuralChunk);

		if (headingLevel.HasValue)
		{
			context.HeadingStack.Push((headingLevel.Value, structuralChunk.Id));
		}

		ProcessChildren(context, element, structuralChunk.Id);
	}

	// Pops headings at the same or a deeper level; the heading left on top is the parent
	private static Guid? ResolveHeadingParent(ChunkingContext context, int headingLevel)
	{
		while (context.HeadingStack.Count > 0 && context.HeadingStack.Peek().level >= headingLevel)
		{
			_ = context.HeadingStack.Pop();
		}

		return context.HeadingStack.Count > 0 ? context.HeadingStack.Peek().id : null;
	}

	private void ProcessListItem(ChunkingContext context, IElement element, Guid? parentId)
	{
		var contentChunk = CreateContentChunk(context, element, parentId);
		if (contentChunk == null)
		{
			return;
		}

		context.Chunks.Add(contentChunk);

		// Nested lists share the parent of the list item that contains them
		var nestedItems = element.Children
			.Where(c => c.TagName.ToLowerInvariant() is "ul" or "ol")
			.SelectMany(list => list.Children);

		foreach (var listItem in nestedItems)
		{
			ProcessElement(context, listItem, parentId);
		}
	}

	private static void AddChunk(ChunkingContext context, ChunkerBase? chunk)
	{
		if (chunk != null)
		{
			context.Chunks.Add(chunk);
		}
	}

	private static bool IsStructuralElement(string tagName)
		=> tagName is "article" or "section" or "main" or "aside" or "header" or "footer" or "nav"
			or "h1" or "h2" or "h3" or "h4" or "h5" or "h6";

	private static bool IsContentElement(string tagName)
		=> tagName is "p" or "blockquote" or "pre" or "li" or "div";

	private static int? GetHeadingLevel(string tagName)
		=> tagName switch
		{
			"h1" => 1,
			"h2" => 2,
			"h3" => 3,
			"h4" => 4,
			"h5" => 5,
			"h6" => 6,
			_ => null
		};

	private static ChunkMetadata CreateMetadata(string hierarchy, params string[] tags) => ChunkFactory.CreateMetadata("HTML", hierarchy, tags);

	private ChunkQualityMetrics CalculateQualityMetrics(string text) => ChunkFactory.CreateQualityMetrics(_tokenCounter, text, ChunkFactory.CountSpaceSeparatedWords(text));

	/// <summary>
	/// Per-run state for one <see cref="ChunkAsync"/> call, so one instance can chunk several documents at once.
	/// </summary>
	private sealed class ChunkingContext
	{
		public List<ChunkerBase> Chunks { get; } = [];

		public Stack<(int level, Guid id)> HeadingStack { get; } = new();

		public int SequenceNumber { get; set; }
	}
}
