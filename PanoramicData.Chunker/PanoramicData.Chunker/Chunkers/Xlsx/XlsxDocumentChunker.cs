using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.Extensions.Logging;
using PanoramicData.Chunker.Configuration;
using PanoramicData.Chunker.Interfaces;
using PanoramicData.Chunker.Models;
using PanoramicData.Chunker.Utilities;
using DocType = PanoramicData.Chunker.Configuration.DocumentType;

namespace PanoramicData.Chunker.Chunkers.Xlsx;

/// <summary>
/// Chunks XLSX documents by extracting worksheets, tables, rows, formulas, and charts.
/// Uses OpenXML SDK for robust Excel parsing and spreadsheet structure analysis.
/// </summary>
/// <remarks>
/// Initializes a new instance of the <see cref="XlsxDocumentChunker"/> class.
/// </remarks>
/// <param name="tokenCounter">Token counter for calculating chunk sizes.</param>
/// <param name="logger">Optional logger for diagnostic information.</param>
public partial class XlsxDocumentChunker(ITokenCounter tokenCounter, ILogger<XlsxDocumentChunker>? logger = null) : IDocumentChunker
{
	private readonly ITokenCounter _tokenCounter = tokenCounter ?? throw new ArgumentNullException(nameof(tokenCounter));

	/// <inheritdoc/>
	public DocType SupportedType => DocType.Xlsx;

	/// <inheritdoc/>
	public Task<bool> CanHandleAsync(Stream documentStream, CancellationToken cancellationToken)
		=> OpenXmlStreamSupport.IsZipThatOpensAsync(documentStream, CanOpenWorkbook, cancellationToken);

	/// <inheritdoc/>
	public Task<ChunkingResult> ChunkAsync(
		Stream documentStream,
		ChunkingOptions options,
		CancellationToken cancellationToken)
	{
		var context = new ChunkingContext();
		return ChunkRunner.RunAsync("XLSX", documentStream, options, context.Chunks, logger, () => ExtractXlsxAsync(context, documentStream, cancellationToken));
	}

	private static bool CanOpenWorkbook(Stream documentStream)
		=> OpenXmlStreamSupport.Opens(documentStream, stream => SpreadsheetDocument.Open(stream, false), doc => doc.WorkbookPart != null);

	private async Task ExtractXlsxAsync(ChunkingContext context, Stream documentStream, CancellationToken cancellationToken)
	{
		try
		{
			var memoryStream = await OpenXmlStreamSupport.CopyToSeekableAsync(documentStream, cancellationToken);

			var sheets = OpenWorkbook(context, memoryStream);
			logger?.LogInformation("Opened XLSX document with {SheetCount} worksheets", sheets.Count);

			ExtractSheets(context, sheets);
		}
		finally
		{
			context.Document?.Dispose();
		}
	}

	private static List<Sheet> OpenWorkbook(ChunkingContext context, MemoryStream memoryStream)
	{
		context.Document = SpreadsheetDocument.Open(memoryStream, false);
		context.WorkbookPart = context.Document.WorkbookPart;
		context.SharedStringTable = context.WorkbookPart?.SharedStringTablePart;

		return context.WorkbookPart?.Workbook == null
			? throw new InvalidOperationException("Invalid XLSX document: missing workbook part")
			: context.WorkbookPart.Workbook.Sheets?.Elements<Sheet>().ToList() ?? [];
	}

	private void ExtractSheets(ChunkingContext context, List<Sheet> sheets)
	{
		var sheetIndex = 0;
		foreach (var sheet in sheets.Where(s => s.Id?.Value != null))
		{
			var worksheetPart = (WorksheetPart)context.WorkbookPart!.GetPartById(sheet.Id!.Value!);
			ExtractWorksheetChunks(context, worksheetPart, sheet, sheetIndex++);
		}
	}

	/// <summary>
	/// Per-run state for one <see cref="ChunkAsync"/> call, so one instance can chunk several documents at once.
	/// </summary>
	private sealed class ChunkingContext
	{
		public List<ChunkerBase> Chunks { get; } = [];

		public int SequenceNumber { get; set; }

		public SpreadsheetDocument? Document { get; set; }

		public WorkbookPart? WorkbookPart { get; set; }

		public SharedStringTablePart? SharedStringTable { get; set; }
	}
}
