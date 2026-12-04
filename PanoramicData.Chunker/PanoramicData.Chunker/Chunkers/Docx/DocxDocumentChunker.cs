using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.Extensions.Logging;
using PanoramicData.Chunker.Configuration;
using PanoramicData.Chunker.Interfaces;
using PanoramicData.Chunker.Models;
using PanoramicData.Chunker.Utilities;
using DocType = PanoramicData.Chunker.Configuration.DocumentType;

namespace PanoramicData.Chunker.Chunkers.Docx;

/// <summary>
/// Chunks DOCX documents by extracting paragraphs, headings, lists, tables, and images.
/// Uses OpenXML SDK for robust DOCX parsing and document structure analysis.
/// </summary>
/// <remarks>
/// Initializes a new instance of the <see cref="DocxDocumentChunker"/> class.
/// </remarks>
/// <param name="tokenCounter">Token counter for calculating chunk sizes.</param>
/// <param name="logger">Optional logger for diagnostic information.</param>
public partial class DocxDocumentChunker(ITokenCounter tokenCounter, ILogger<DocxDocumentChunker>? logger = null) : IDocumentChunker
{
	private readonly ITokenCounter _tokenCounter = tokenCounter ?? throw new ArgumentNullException(nameof(tokenCounter));

	/// <inheritdoc/>
	public DocType SupportedType => DocType.Docx;

	/// <inheritdoc/>
	public Task<bool> CanHandleAsync(Stream documentStream, CancellationToken cancellationToken)
		=> OpenXmlStreamSupport.IsZipThatOpensAsync(documentStream, CanOpenDocument, cancellationToken);

	/// <inheritdoc/>
	public Task<ChunkingResult> ChunkAsync(
		Stream documentStream,
		ChunkingOptions options,
		CancellationToken cancellationToken)
	{
		var context = new ChunkingContext();
		return ChunkRunner.RunAsync("DOCX", documentStream, options, context.Chunks, logger, () => ExtractDocxAsync(context, documentStream, cancellationToken));
	}

	private static bool CanOpenDocument(Stream documentStream)
		=> OpenXmlStreamSupport.Opens(documentStream, stream => WordprocessingDocument.Open(stream, false), doc => doc.MainDocumentPart != null);

	private async Task ExtractDocxAsync(ChunkingContext context, Stream documentStream, CancellationToken cancellationToken)
	{
		try
		{
			var memoryStream = await OpenXmlStreamSupport.CopyToSeekableAsync(documentStream, cancellationToken);

			var body = OpenBody(context, memoryStream);
			logger?.LogInformation("Opened DOCX document with {ElementCount} body elements", body.ChildElements.Count);

			ExtractChunks(context, body);
		}
		finally
		{
			context.Document?.Dispose();
		}
	}

	private static Body OpenBody(ChunkingContext context, MemoryStream memoryStream)
	{
		context.Document = WordprocessingDocument.Open(memoryStream, false);
		context.MainPart = context.Document.MainDocumentPart;

		return context.MainPart?.Document?.Body
			?? throw new InvalidOperationException("Invalid DOCX document: missing body");
	}

	private static ChunkMetadata CreateMetadata(string hierarchy, params string[] tags) => ChunkFactory.CreateMetadata("DOCX", hierarchy, tags);

	private void ExtractChunks(ChunkingContext context, Body body)
	{
		Guid? currentSectionId = null;
		var currentDepth = 0;

		foreach (var element in body.ChildElements)
		{
			ChunkerBase? chunk = element switch
			{
				Paragraph paragraph => ProcessParagraph(context, paragraph, currentSectionId, currentDepth),
				Table table => ProcessTable(context, table, currentSectionId),
				_ => null
			};

			if (chunk == null)
			{
				continue;
			}

			context.Chunks.Add(chunk);

			if (chunk is DocxSectionChunk section)
			{
				currentSectionId = section.Id;
				currentDepth = section.HeadingLevel;
			}
		}
	}

	private ChunkerBase? ProcessParagraph(ChunkingContext context, Paragraph paragraph, Guid? parentId, int parentDepth)
	{
		var text = GetParagraphText(paragraph);
		if (string.IsNullOrWhiteSpace(text))
		{
			return null;
		}

		var styleName = GetParagraphStyleName(paragraph);

		var headingLevel = GetHeadingLevel(styleName);
		if (headingLevel.HasValue)
		{
			return CreateSectionChunk(context, paragraph, text, styleName, headingLevel.Value, parentId, parentDepth);
		}

		var numberingInfo = GetNumberingInfo(context, paragraph);
		if (numberingInfo != null)
		{
			return CreateListItemChunk(context, paragraph, text, styleName, numberingInfo, parentId);
		}

		return IsCodeParagraph(paragraph, styleName)
			? CreateCodeBlockChunk(context, paragraph, text, styleName, parentId)
			: CreateParagraphChunk(context, paragraph, text, styleName, parentId);
	}

	private DocxSectionChunk CreateSectionChunk(
		ChunkingContext context,
		Paragraph paragraph,
		string text,
		string? styleName,
		int headingLevel,
		Guid? parentId,
		int parentDepth)
	{
		var numberingInfo = GetNumberingInfo(context, paragraph);

		return new DocxSectionChunk
		{
			Content = text,
			HeadingLevel = headingLevel,
			StyleName = styleName,
			HasNumbering = numberingInfo != null,
			NumberingText = numberingInfo?.NumberingText,
			ParentId = AdjustParentForHeading(context, parentId, headingLevel, parentDepth),
			SequenceNumber = context.SequenceNumber++,
			SpecificType = $"Heading{headingLevel}",
			Metadata = CreateMetadata($"h{headingLevel}", $"heading{headingLevel}", "section"),
			QualityMetrics = CalculateQualityMetrics(text)
		};
	}

	private DocxParagraphChunk CreateParagraphChunk(ChunkingContext context, Paragraph paragraph, string text, string? styleName, Guid? parentId) => new()
	{
		Content = text,
		StyleName = styleName,
		Alignment = GetParagraphAlignment(paragraph),
		IndentationLevel = GetIndentationLevel(paragraph),
		HasFormatting = HasFormatting(paragraph),
		ParentId = parentId,
		SequenceNumber = context.SequenceNumber++,
		SpecificType = "paragraph",
		Metadata = CreateMetadata("paragraph", "paragraph"),
		Annotations = ExtractAnnotations(paragraph),
		QualityMetrics = CalculateQualityMetrics(text)
	};

	private DocxListItemChunk CreateListItemChunk(
		ChunkingContext context,
		Paragraph paragraph,
		string text,
		string? styleName,
		NumberingInfo numberingInfo,
		Guid? parentId) => new()
		{
			Content = text,
			StyleName = styleName,
			IsNumbered = numberingInfo.IsNumbered,
			ListLevel = numberingInfo.Level,
			NumberingText = numberingInfo.NumberingText,
			NumberingFormat = numberingInfo.Format,
			ParentId = parentId,
			SequenceNumber = context.SequenceNumber++,
			SpecificType = "listItem",
			Metadata = CreateMetadata("listItem", "list", numberingInfo.IsNumbered ? "numbered" : "bullet"),
			Annotations = ExtractAnnotations(paragraph),
			QualityMetrics = CalculateQualityMetrics(text)
		};

	private DocxCodeBlockChunk CreateCodeBlockChunk(ChunkingContext context, Paragraph paragraph, string text, string? styleName, Guid? parentId) => new()
	{
		Content = text,
		StyleName = styleName,
		IsMonospace = IsMonospaceParagraph(paragraph),
		Language = null,
		HasSyntaxHighlighting = false,
		ParentId = parentId,
		SequenceNumber = context.SequenceNumber++,
		SpecificType = "codeBlock",
		Metadata = CreateMetadata("code", "code", "preformatted"),
		QualityMetrics = CalculateQualityMetrics(text)
	};

	private static Guid? AdjustParentForHeading(ChunkingContext context, Guid? currentParentId, int headingLevel, int currentDepth)
	{
		if (headingLevel > currentDepth)
		{
			return currentParentId;
		}

		// A top-level heading has no parent; otherwise use the nearest higher-level heading
		return headingLevel == 1
			? null
			: context.Chunks.OfType<DocxSectionChunk>().LastOrDefault(s => s.HeadingLevel < headingLevel)?.Id;
	}

	private ChunkQualityMetrics CalculateQualityMetrics(string text) => ChunkFactory.CreateQualityMetrics(_tokenCounter, text, ChunkFactory.CountSpaceSeparatedWords(text));

	/// <summary>
	/// Per-run state for one <see cref="ChunkAsync"/> call, so one instance can chunk several documents at once.
	/// </summary>
	private sealed class ChunkingContext
	{
		public List<ChunkerBase> Chunks { get; } = [];

		public int SequenceNumber { get; set; }

		public WordprocessingDocument? Document { get; set; }

		public MainDocumentPart? MainPart { get; set; }
	}
}
