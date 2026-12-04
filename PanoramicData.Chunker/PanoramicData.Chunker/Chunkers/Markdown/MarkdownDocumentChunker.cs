using Markdig;
using Markdig.Syntax;
using PanoramicData.Chunker.Configuration;
using PanoramicData.Chunker.Interfaces;
using PanoramicData.Chunker.Models;
using PanoramicData.Chunker.Utilities;

namespace PanoramicData.Chunker.Chunkers.Markdown;

/// <summary>
/// Markdown document chunker using Markdig parser.
/// Implements hierarchical chunking based on header structure.
/// </summary>
/// <remarks>
/// Initializes a new instance of the <see cref="MarkdownDocumentChunker"/> class.
/// </remarks>
/// <param name="tokenCounter">Token counter for calculating chunk sizes.</param>
public partial class MarkdownDocumentChunker(ITokenCounter tokenCounter) : IDocumentChunker
{
	private static readonly string[] MarkdownMarkers = ["```", "- ", "* ", "1. ", "](", "**", "__"];

	private readonly ITokenCounter _tokenCounter = tokenCounter ?? throw new ArgumentNullException(nameof(tokenCounter));

	/// <summary>
	/// Gets the supported document type.
	/// </summary>
	public DocumentType SupportedType => DocumentType.Markdown;

	/// <summary>
	/// Validates if the stream contains a valid Markdown document.
	/// </summary>
	public async Task<bool> CanHandleAsync(Stream documentStream, CancellationToken cancellationToken)
	{
		if (documentStream == null || !documentStream.CanRead)
		{
			return false;
		}

		var header = await ChunkFactory.PeekAsync(documentStream, 1024, cancellationToken);

		return header.Length != 0 && HasMarkdownMarkers(System.Text.Encoding.UTF8.GetString(header));
	}

	/// <summary>
	/// Chunks a Markdown document from a stream.
	/// </summary>
	public async Task<ChunkingResult> ChunkAsync(
		Stream documentStream,
		ChunkingOptions options,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(documentStream);
		ArgumentNullException.ThrowIfNull(options);

		var startTime = DateTime.UtcNow;
		var context = new ChunkingContext(options, cancellationToken);

		using var reader = new StreamReader(documentStream);
		var markdownContent = await reader.ReadToEndAsync(cancellationToken);

		var pipeline = new MarkdownPipelineBuilder()
			.UseAdvancedExtensions()
			.Build();

		var document = Markdig.Markdown.Parse(markdownContent, pipeline);

		ProcessDocument(document, markdownContent, context);

		HierarchyBuilder.BuildHierarchy(context.Chunks);

		var finalChunks = options.MaxTokens > 0
			? SplitOversizedChunks(context)
			: context.Chunks;

		return ChunkResultHelper.CreateSuccess(finalChunks, startTime, options);
	}

	private static bool HasMarkdownMarkers(string sample)
		=> sample.Contains('#') || MarkdownMarkers.Any(marker => sample.Contains(marker, StringComparison.Ordinal));

	private void ProcessDocument(
		MarkdownDocument document,
		string markdownContent,
		ChunkingContext context)
	{
		var headerStack = new Stack<(int Level, Guid Id)>();

		foreach (var block in document)
		{
			context.CancellationToken.ThrowIfCancellationRequested();
			ProcessBlock(block, markdownContent, context, headerStack);
		}
	}

	private void ProcessBlock(
		Block block,
		string markdownContent,
		ChunkingContext context,
		Stack<(int Level, Guid Id)> headerStack)
	{
		if (block is HeadingBlock heading)
		{
			ProcessHeading(heading, context, headerStack);
			return;
		}

		ProcessContentBlock(block, markdownContent, context, CurrentParentId(headerStack));
	}

	private static Guid? CurrentParentId(Stack<(int Level, Guid Id)> headerStack)
		=> headerStack.Count > 0 ? headerStack.Peek().Id : null;

	private void ProcessContentBlock(
		Block block,
		string markdownContent,
		ChunkingContext context,
		Guid? parentId)
	{
		if (block is ParagraphBlock paragraph)
		{
			ProcessParagraph(paragraph, markdownContent, context, parentId);
		}
		else if (block is ListBlock list)
		{
			ProcessList(list, context, parentId);
		}
		else if (block is CodeBlock codeBlock)
		{
			ProcessCodeBlock(codeBlock, context, parentId);
		}
		else if (block is QuoteBlock quoteBlock)
		{
			ProcessQuoteBlock(quoteBlock, context, parentId);
		}
		else if (block is Markdig.Extensions.Tables.Table table)
		{
			ProcessTable(table, context, parentId);
		}
	}

	/// <summary>
	/// Per-run state for one <see cref="ChunkAsync"/> call, so one instance can chunk several documents at once.
	/// </summary>
	private sealed class ChunkingContext(ChunkingOptions options, CancellationToken cancellationToken)
	{
		public ChunkingOptions Options { get; } = options;

		public CancellationToken CancellationToken { get; } = cancellationToken;

		public List<ChunkerBase> Chunks { get; } = [];

		public int SequenceNumber { get; set; }
	}
}