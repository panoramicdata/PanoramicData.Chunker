using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using PanoramicData.Chunker.Models;
using PanoramicData.Chunker.Utilities;

namespace PanoramicData.Chunker.Chunkers.Xlsx;

public partial class XlsxDocumentChunker
{
	private static ChunkMetadata CreateMetadata(string sheetName, string hierarchy, params string[] tags) => new()
	{
		DocumentType = "XLSX",
		SourceId = string.Empty,
		Hierarchy = hierarchy,
		Tags = [.. tags],
		SheetName = sheetName,
		CreatedAt = DateTimeOffset.UtcNow
	};

	private void ExtractWorksheetChunks(ChunkingContext context, WorksheetPart worksheetPart, Sheet sheet, int sheetIndex)
	{
		var rows = worksheetPart.Worksheet?.GetFirstChild<SheetData>()?.Elements<Row>().ToList();
		if (rows is not { Count: > 0 })
		{
			return;
		}

		var sheetName = sheet.Name?.Value ?? $"Sheet{sheetIndex + 1}";
		var worksheetChunk = CreateWorksheetChunk(context, rows, sheet, sheetName, sheetIndex);
		context.Chunks.Add(worksheetChunk);

		if (ShouldTreatAsTable(context, rows))
		{
			ExtractTableChunks(context, rows, sheetName, worksheetChunk.Id);
		}
		else
		{
			ExtractRowChunks(context, rows, sheetName, worksheetChunk.Id);
		}

		ExtractFormulaChunks(context, rows, sheetName, worksheetChunk.Id);
	}

	private static XlsxWorksheetChunk CreateWorksheetChunk(ChunkingContext context, List<Row> rows, Sheet sheet, string sheetName, int sheetIndex)
	{
		var firstRowIndex = rows.First().RowIndex?.Value ?? 1;
		var lastRowIndex = rows.Last().RowIndex?.Value ?? (uint)rows.Count;
		var maxColumns = rows.SelectMany(r => r.Elements<Cell>()).Select(c => GetColumnIndex(c.CellReference?.Value ?? "A1")).Max();

		return new XlsxWorksheetChunk
		{
			SheetName = sheetName,
			SheetIndex = sheetIndex,
			RowCount = rows.Count,
			ColumnCount = maxColumns,
			IsHidden = sheet.State?.Value == SheetStateValues.Hidden,
			UsedRange = $"A{firstRowIndex}:{GetLastColumnReference(rows)}{lastRowIndex}",
			ParentId = null,
			SequenceNumber = context.SequenceNumber++,
			SpecificType = "worksheet",
			Metadata = CreateMetadata(sheetName, sheetName, "worksheet", sheetName),
			QualityMetrics = new ChunkQualityMetrics
			{
				TokenCount = 0,
				CharacterCount = 0,
				WordCount = 0,
				SemanticCompleteness = 1.0
			}
		};
	}

	private static bool ShouldTreatAsTable(ChunkingContext context, List<Row> rows)
	{
		if (rows.Count < 2)
		{
			return false;
		}

		var firstRowCells = rows[0].Elements<Cell>().ToList();
		if (firstRowCells.Count == 0)
		{
			return false;
		}

		// Mostly text values in the first row suggests headers
		var textCount = firstRowCells
			.Select(cell => GetCellValue(context, cell))
			.Count(value => !string.IsNullOrWhiteSpace(value) && !double.TryParse(value, out _));

		return textCount >= firstRowCells.Count * 0.6;
	}

	private void ExtractTableChunks(ChunkingContext context, List<Row> rows, string sheetName, Guid worksheetId)
	{
		if (rows.Count < 2)
		{
			return;
		}

		var headerRow = rows[0];
		var headers = ReadRowValues(context, headerRow);
		var tableData = rows.Skip(1).Select(row => PadRow(ReadRowValues(context, row), headers.Count)).ToList();
		var serializedTable = MarkdownTableSerializer.Serialize(headers, tableData);

		var firstCellRef = headerRow.Elements<Cell>().FirstOrDefault()?.CellReference?.Value ?? "A1";
		var lastCellRef = rows.Last().Elements<Cell>().LastOrDefault()?.CellReference?.Value ?? $"A{rows.Count}";

		var tableChunk = new XlsxTableChunk
		{
			Content = serializedTable,
			SheetName = sheetName,
			Range = $"{firstCellRef}:{lastCellRef}",
			IsFormattedTable = false,
			ParentId = worksheetId,
			SequenceNumber = context.SequenceNumber++,
			SpecificType = "table",
			SerializedTable = serializedTable,
			SerializationFormat = TableSerializationFormat.Markdown,
			TableInfo = TableChunkSupport.CreateInfo(headers, tableData, headers.Count, true, false),
			Metadata = CreateMetadata(sheetName, $"{sheetName}/table", "table", sheetName)
		};

		tableChunk.QualityMetrics = CalculateQualityMetrics(TableChunkSupport.GetAllText(headers, tableData));

		context.Chunks.Add(tableChunk);
	}

	private static List<string> ReadRowValues(ChunkingContext context, Row row)
		=> [.. row.Elements<Cell>().Select(cell => GetCellValue(context, cell) ?? string.Empty)];

	private static List<string> PadRow(List<string> rowData, int columnCount)
	{
		while (rowData.Count < columnCount)
		{
			rowData.Add(string.Empty);
		}

		return rowData;
	}
}
