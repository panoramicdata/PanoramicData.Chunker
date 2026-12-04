using Microsoft.Extensions.Logging;
using PanoramicData.Chunker.Configuration;
using PanoramicData.Chunker.Interfaces;
using PanoramicData.Chunker.Models;
using PanoramicData.Chunker.Utilities;
using UglyToad.PdfPig;
using DocType = PanoramicData.Chunker.Configuration.DocumentType;

namespace PanoramicData.Chunker.Chunkers.Pdf;

/// <summary>
/// Chunks PDF documents by extracting text from pages and identifying paragraphs.
/// </summary>
/// <remarks>
/// Initializes a new instance of the <see cref="PdfDocumentChunker"/> class.
/// </remarks>
/// <param name="tokenCounter">Token counter for calculating chunk sizes.</param>
/// <param name="logger">Optional logger for diagnostic information.</param>
public partial class PdfDocumentChunker(ITokenCounter tokenCounter, ILogger<PdfDocumentChunker>? logger = null) : IDocumentChunker
{
	private static readonly byte[] PdfSignature = [0x25, 0x50, 0x44, 0x46, 0x2D];

	private readonly ITokenCounter _tokenCounter = tokenCounter ?? throw new ArgumentNullException(nameof(tokenCounter));

	/// <inheritdoc/>
	public DocType SupportedType => DocType.Pdf;

	/// <inheritdoc/>
	public async Task<bool> CanHandleAsync(Stream documentStream, CancellationToken cancellationToken)
	{
		var header = await ChunkFactory.PeekAsync(documentStream, PdfSignature.Length, cancellationToken);

		// PDF files start with %PDF-
		return header.AsSpan().SequenceEqual(PdfSignature);
	}

	/// <inheritdoc/>
	public async Task<ChunkingResult> ChunkAsync(
		Stream documentStream,
		ChunkingOptions options,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(documentStream);
		ArgumentNullException.ThrowIfNull(options);

		var startTime = DateTime.UtcNow;
		var context = new ChunkingContext();

		try
		{
			var workingStream = await GetSeekableStreamAsync(documentStream, cancellationToken);
			using var pdf = PdfDocument.Open(workingStream);

			if (pdf.NumberOfPages == 0)
			{
				logger?.LogInformation("Empty PDF document");
				return ChunkFactory.CreateEmptyResult(startTime);
			}

			logger?.LogInformation("Processing PDF with {PageCount} pages", pdf.NumberOfPages);
			ExtractDocument(context, pdf);

			HierarchyBuilder.BuildHierarchy(context.Chunks);
			logger?.LogInformation("Extracted {ChunkCount} chunks from PDF ({PageCount} pages)", context.Chunks.Count, pdf.NumberOfPages);

			return ChunkResultHelper.CreateSuccess(context.Chunks, startTime, options);
		}
		catch (Exception ex)
		{
			logger?.LogError(ex, "Error chunking PDF document");
			return ChunkResultHelper.CreateFailure("PDF", ex);
		}
	}

	// PdfPig requires a seekable stream
	private static async Task<Stream> GetSeekableStreamAsync(Stream documentStream, CancellationToken cancellationToken)
	{
		if (documentStream.CanSeek)
		{
			return documentStream;
		}

		var memoryStream = new MemoryStream();
		await documentStream.CopyToAsync(memoryStream, cancellationToken);
		memoryStream.Position = 0;
		return memoryStream;
	}

	private void ExtractDocument(ChunkingContext context, PdfDocument pdf)
	{
		var documentChunk = CreateDocumentChunk(context, pdf);
		context.Chunks.Add(documentChunk);

		for (var pageNumber = 1; pageNumber <= pdf.NumberOfPages; pageNumber++)
		{
			var page = pdf.GetPage(pageNumber);

			var pageChunk = CreatePageChunk(context, page, documentChunk.Id);
			context.Chunks.Add(pageChunk);
			context.Chunks.AddRange(ExtractParagraphsFromPage(context, page, pageChunk.Id));
		}
	}

	/// <summary>
	/// Per-run state for one <see cref="ChunkAsync"/> call, so one instance can chunk several documents at once.
	/// </summary>
	private sealed class ChunkingContext
	{
		public List<ChunkerBase> Chunks { get; } = [];

		public int SequenceNumber { get; set; }
	}
}
