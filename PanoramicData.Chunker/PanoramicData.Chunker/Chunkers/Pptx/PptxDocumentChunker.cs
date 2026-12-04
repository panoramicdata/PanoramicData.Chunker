using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Presentation;
using Microsoft.Extensions.Logging;
using PanoramicData.Chunker.Configuration;
using PanoramicData.Chunker.Interfaces;
using PanoramicData.Chunker.Models;
using PanoramicData.Chunker.Utilities;
using DocType = PanoramicData.Chunker.Configuration.DocumentType;

namespace PanoramicData.Chunker.Chunkers.Pptx;

/// <summary>
/// Chunks PPTX documents by extracting slides, titles, content, notes, tables, and images.
/// Uses OpenXML SDK for robust PPTX parsing and presentation structure analysis.
/// </summary>
/// <remarks>
/// Initializes a new instance of the <see cref="PptxDocumentChunker"/> class.
/// </remarks>
/// <param name="tokenCounter">Token counter for calculating chunk sizes.</param>
/// <param name="logger">Optional logger for diagnostic information.</param>
public partial class PptxDocumentChunker(ITokenCounter tokenCounter, ILogger<PptxDocumentChunker>? logger = null) : IDocumentChunker
{
	private readonly ITokenCounter _tokenCounter = tokenCounter ?? throw new ArgumentNullException(nameof(tokenCounter));

	/// <inheritdoc/>
	public DocType SupportedType => DocType.Pptx;

	/// <inheritdoc/>
	public Task<bool> CanHandleAsync(Stream documentStream, CancellationToken cancellationToken)
		=> OpenXmlStreamSupport.IsZipThatOpensAsync(documentStream, CanOpenPresentation, cancellationToken);

	/// <inheritdoc/>
	public Task<ChunkingResult> ChunkAsync(
		Stream documentStream,
		ChunkingOptions options,
		CancellationToken cancellationToken)
	{
		var context = new ChunkingContext();
		return ChunkRunner.RunAsync("PPTX", documentStream, options, context.Chunks, logger, () => ExtractPptxAsync(context, documentStream, cancellationToken));
	}

	private static bool CanOpenPresentation(Stream documentStream)
		=> OpenXmlStreamSupport.Opens(documentStream, stream => PresentationDocument.Open(stream, false), doc => doc.PresentationPart != null);

	private async Task ExtractPptxAsync(ChunkingContext context, Stream documentStream, CancellationToken cancellationToken)
	{
		try
		{
			var memoryStream = await OpenXmlStreamSupport.CopyToSeekableAsync(documentStream, cancellationToken);

			var slideIds = OpenSlideIds(context, memoryStream);
			logger?.LogInformation("Opened PPTX document with {SlideCount} slides", slideIds.Count);

			var slideNumber = 1;
			foreach (var slideId in slideIds)
			{
				var slidePart = (SlidePart)context.PresentationPart!.GetPartById(slideId.RelationshipId!);
				ExtractSlideChunks(context, slidePart, slideNumber++);
			}
		}
		finally
		{
			context.Document?.Dispose();
		}
	}

	private static List<SlideId> OpenSlideIds(ChunkingContext context, MemoryStream memoryStream)
	{
		context.Document = PresentationDocument.Open(memoryStream, false);
		context.PresentationPart = context.Document.PresentationPart;

		return context.PresentationPart?.Presentation == null
			? throw new InvalidOperationException("Invalid PPTX document: missing presentation part")
			: context.PresentationPart.Presentation.SlideIdList?.ChildElements.OfType<SlideId>().ToList() ?? [];
	}

	private static ChunkMetadata CreateMetadata(int slideNumber, string hierarchy, params string[] tags) => new()
	{
		DocumentType = "PPTX",
		SourceId = string.Empty,
		Hierarchy = hierarchy,
		Tags = [.. tags],
		PageNumber = slideNumber,
		CreatedAt = DateTimeOffset.UtcNow
	};

	private static void AddChunk(ChunkingContext context, ChunkerBase? chunk)
	{
		if (chunk != null)
		{
			context.Chunks.Add(chunk);
		}
	}

	/// <summary>
	/// Per-run state for one <see cref="ChunkAsync"/> call, so one instance can chunk several documents at once.
	/// </summary>
	private sealed class ChunkingContext
	{
		public List<ChunkerBase> Chunks { get; } = [];

		public int SequenceNumber { get; set; }

		public PresentationDocument? Document { get; set; }

		public PresentationPart? PresentationPart { get; set; }
	}
}
