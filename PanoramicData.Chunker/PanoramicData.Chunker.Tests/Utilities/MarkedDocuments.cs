using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Presentation;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Wordprocessing;
using PanoramicData.Chunker.Configuration;
using PanoramicData.Chunker.Models;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using A = DocumentFormat.OpenXml.Drawing;
using W = DocumentFormat.OpenXml.Wordprocessing;
using X = DocumentFormat.OpenXml.Spreadsheet;
using DocumentType = PanoramicData.Chunker.Configuration.DocumentType;

namespace PanoramicData.Chunker.Tests.Utilities;

/// <summary>
/// Small in-memory documents of every supported type, each carrying one marker word, so a test can tell
/// whose text ended up in which result.
/// </summary>
internal static class MarkedDocuments
{
	public static readonly DocumentType[] Types =
	[
		DocumentType.Markdown, DocumentType.Html, DocumentType.PlainText, DocumentType.Csv,
		DocumentType.Docx, DocumentType.Pptx, DocumentType.Xlsx, DocumentType.Pdf
	];

	public static byte[] Create(DocumentType type, string marker) => type switch
	{
		DocumentType.Markdown => Utf8($"# Heading {marker}\n\nThe {marker} paragraph has several words in it.\n\n## Second {marker}\n\nMore {marker} text follows here.\n"),
		DocumentType.Html => Utf8($"<html><body><h1>Heading {marker}</h1><p>The {marker} paragraph has several words in it.</p><h2>Second {marker}</h2><p>More {marker} text.</p></body></html>"),
		DocumentType.PlainText => Utf8($"HEADING {marker}\n\nThe {marker} paragraph has several words in it.\n\nMore {marker} text follows here.\n"),
		DocumentType.Csv => Utf8($"Name,Note\n{marker},first {marker} row\nOther,second {marker} row\n"),
		DocumentType.Docx => Docx(marker),
		DocumentType.Pptx => Pptx(marker),
		DocumentType.Xlsx => Xlsx(marker),
		DocumentType.Pdf => Pdf(marker),
		_ => throw new ArgumentOutOfRangeException(nameof(type), type, "No marked document for this type.")
	};

	/// <summary>Every piece of text a result holds, joined.</summary>
	public static string TextOf(ChunkingResult result)
		=> string.Join('\n', result.Chunks.Select(chunk => chunk switch
		{
			TableChunk table => $"{table.Content}\n{table.SerializedTable}",
			ContentChunk content => content.Content,
			StructuralChunk structural => structural.Summary ?? string.Empty,
			_ => string.Empty
		}));

	private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

	private static byte[] Docx(string marker)
	{
		using var stream = new MemoryStream();
		using (var document = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
		{
			var mainPart = document.AddMainDocumentPart();
			mainPart.Document = new W.Document(new Body(
				new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = "Heading1" }), new W.Run(new W.Text($"Heading {marker}"))),
				new Paragraph(new W.Run(new W.Text($"The {marker} paragraph has several words in it."))),
				new Paragraph(new W.Run(new W.Text($"More {marker} text follows here.")))));
			mainPart.Document.Save();
		}

		return stream.ToArray();
	}

	private static byte[] Pptx(string marker)
	{
		using var stream = new MemoryStream();
		using (var document = PresentationDocument.Create(stream, PresentationDocumentType.Presentation))
		{
			var presentationPart = document.AddPresentationPart();
			presentationPart.Presentation = new DocumentFormat.OpenXml.Presentation.Presentation();
			var slideIds = presentationPart.Presentation.AppendChild(new SlideIdList());
			for (uint number = 1; number <= 2; number++)
			{
				var slidePart = presentationPart.AddNewPart<SlidePart>();
				slidePart.Slide = new Slide(new CommonSlideData(new ShapeTree(
					new NonVisualGroupShapeProperties(
						new NonVisualDrawingProperties { Id = 1, Name = string.Empty },
						new NonVisualGroupShapeDrawingProperties(),
						new ApplicationNonVisualDrawingProperties()),
					new GroupShapeProperties(),
					Shape(2, $"Slide {number} {marker}", PlaceholderValues.Title),
					Shape(3, $"The {marker} body text on slide {number}.", PlaceholderValues.Body))));
				slidePart.Slide.Save();
				slideIds.Append(new SlideId { Id = 255 + number, RelationshipId = presentationPart.GetIdOfPart(slidePart) });
			}

			presentationPart.Presentation.Save();
		}

		return stream.ToArray();
	}

	private static DocumentFormat.OpenXml.Presentation.Shape Shape(uint id, string text, PlaceholderValues placeholder) => new(
		new NonVisualShapeProperties(
			new NonVisualDrawingProperties { Id = id, Name = $"Shape {id}" },
			new NonVisualShapeDrawingProperties(),
			new ApplicationNonVisualDrawingProperties(new PlaceholderShape { Type = placeholder })),
		new DocumentFormat.OpenXml.Presentation.ShapeProperties(),
		new DocumentFormat.OpenXml.Presentation.TextBody(new A.BodyProperties(), new A.ListStyle(), new A.Paragraph(new A.Run(new A.Text(text)))));

	private static byte[] Xlsx(string marker)
	{
		using var stream = new MemoryStream();
		using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
		{
			var workbookPart = document.AddWorkbookPart();
			workbookPart.Workbook = new Workbook();
			var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
			worksheetPart.Worksheet = new Worksheet(new SheetData(
				Row(1, "Name", "Note"),
				Row(2, marker, $"first {marker} row"),
				Row(3, "Other", $"second {marker} row")));
			var sheets = workbookPart.Workbook.AppendChild(new Sheets());
			sheets.Append(new Sheet { Id = workbookPart.GetIdOfPart(worksheetPart), SheetId = 1, Name = $"Sheet {marker}" });
			workbookPart.Workbook.Save();
		}

		return stream.ToArray();
	}

	private static X.Row Row(uint index, params string[] values)
		=> new(values.Select((value, column) => new Cell
		{
			CellReference = $"{(char)('A' + column)}{index}",
			DataType = CellValues.InlineString,
			InlineString = new InlineString(new X.Text(value))
		})) { RowIndex = index };

	private static byte[] Pdf(string marker)
	{
		QuestPDF.Settings.License = LicenseType.Community;
		return QuestPDF.Fluent.Document.Create(container => container.Page(page =>
		{
			page.Margin(20);
			page.Content().Column(column =>
			{
				_ = column.Item().Text($"Heading {marker}").FontSize(20);
				_ = column.Item().Text($"The {marker} paragraph has several words in it.");
				_ = column.Item().Text($"More {marker} text follows here.");
			});
		})).GeneratePdf();
	}
}
