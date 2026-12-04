using AwesomeAssertions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Presentation;
using PanoramicData.Chunker.Chunkers.Pptx;
using PanoramicData.Chunker.Configuration;
using PanoramicData.Chunker.Infrastructure;
using PanoramicData.Chunker.Tests.Utilities;

namespace PanoramicData.Chunker.Tests.Unit.Chunkers;

/// <summary>
/// Text in the places real decks put it: grouped shapes, soft line breaks, tables and speaker notes.
/// </summary>
public class PptxContentCoverageTests
{
	private const string Namespaces = "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\"";

	private const string GroupProperties = "<p:nvGrpSpPr><p:cNvPr id=\"1\" name=\"\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/>";

	[Fact]
	public async Task ChunkAsync_ShouldExtractText_WhenItIsInsideAGroupShape()
	{
		var text = await TextOfSlideAsync(
			Shape(2, "Title", "<p:ph type=\"title\"/>", Paragraph("Grouped slide")) +
			$"<p:grpSp><p:nvGrpSpPr><p:cNvPr id=\"3\" name=\"Group\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/>{Shape(4, "Inner", string.Empty, Paragraph("Heron inside a group"))}</p:grpSp>");

		_ = text.Should().Contain("Heron inside a group");
	}

	[Fact]
	public async Task ChunkAsync_ShouldKeepWordsApart_WhenAParagraphHasALineBreak()
	{
		var text = await TextOfSlideAsync(Shape(2, "Body", "<p:ph type=\"body\"/>", "<a:p><a:r><a:t>first line</a:t></a:r><a:br/><a:r><a:t>second line</a:t></a:r></a:p>"));

		_ = text.Should().Contain("first line second line").And.NotContain("linesecond");
	}

	[Fact]
	public async Task ChunkAsync_ShouldExtractCellText_WhenTheSlideHasATable()
	{
		var table = "<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id=\"5\" name=\"Table\"/><p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr><p:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"100\" cy=\"100\"/></p:xfrm>" +
			"<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/table\"><a:tbl><a:tblGrid><a:gridCol w=\"50\"/><a:gridCol w=\"50\"/></a:tblGrid>" +
			$"<a:tr h=\"10\">{Cell("Control")}{Cell("Owner")}</a:tr><a:tr h=\"10\">{Cell("Pelican review")}{Cell("Operations")}</a:tr></a:tbl></a:graphicData></a:graphic></p:graphicFrame>";

		var text = await TextOfSlideAsync(table);

		_ = text.Should().Contain("Pelican review").And.Contain("Operations");
	}

	[Fact]
	public async Task ChunkAsync_ShouldExtractSpeakerNotes_WhenTheSlideHasNotes()
	{
		var text = await TextOfSlideAsync(Shape(2, "Title", "<p:ph type=\"title\"/>", Paragraph("Noted slide")), notes: "Mention the cormorant figures");

		_ = text.Should().Contain("Mention the cormorant figures");
	}

	[Fact]
	public async Task ChunkAsync_ShouldExtractNodeText_WhenTheSlideHasSmartArt()
	{
		var frame = "<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id=\"6\" name=\"Diagram\"/><p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr><p:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"100\" cy=\"100\"/></p:xfrm>" +
			"<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/diagram\">" +
			$"<dgm:relIds xmlns:dgm=\"{DiagramNamespace}\" r:dm=\"{DiagramDataId}\" r:lo=\"\" r:qs=\"\" r:cs=\"\"/></a:graphicData></a:graphic></p:graphicFrame>";
		var data = $"<dgm:dataModel xmlns:dgm=\"{DiagramNamespace}\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><dgm:ptLst>" +
			"<dgm:pt modelId=\"0\" type=\"doc\"><dgm:t><a:bodyPr/><a:p><a:r><a:t>Document point</a:t></a:r></a:p></dgm:t></dgm:pt>" +
			$"<dgm:pt modelId=\"1\">{DiagramText("Plan the kittiwake survey")}</dgm:pt>" +
			"<dgm:pt modelId=\"2\" type=\"parTrans\" cxnId=\"9\"><dgm:t><a:bodyPr/><a:p><a:r><a:t>Connector point</a:t></a:r></a:p></dgm:t></dgm:pt>" +
			$"<dgm:pt modelId=\"3\">{DiagramText("Count the nests")}</dgm:pt>" +
			"</dgm:ptLst><dgm:cxnLst/></dgm:dataModel>";

		var text = await TextOfSlideAsync(frame, diagramData: data);

		_ = text.Should().Contain("Plan the kittiwake survey").And.Contain("Count the nests").And.NotContain("Document point").And.NotContain("Connector point");
		_ = text.IndexOf("Plan the kittiwake survey", StringComparison.Ordinal).Should().BeLessThan(text.IndexOf("Count the nests", StringComparison.Ordinal));
	}

	private const string DiagramNamespace = "http://schemas.openxmlformats.org/drawingml/2006/diagram";

	private const string DiagramDataId = "rIdDiagramData1";

	private static string DiagramText(string text) => $"<dgm:prSet/><dgm:spPr/><dgm:t><a:bodyPr/><a:lstStyle/><a:p><a:r><a:t>{text}</a:t></a:r></a:p></dgm:t>";

	private static async Task<string> TextOfSlideAsync(string shapes, string? notes = null, string? diagramData = null)
	{
		await using var stream = new MemoryStream(Deck(shapes, notes, diagramData));
		var result = await new PptxDocumentChunker(new CharacterBasedTokenCounter()).ChunkAsync(
			stream, new ChunkingOptions { ValidateChunks = false, IncludeQualityMetrics = false, ExtractImages = false }, TestContext.Current.CancellationToken);
		ChunkAssert.Succeeded(result);
		return MarkedDocuments.TextOf(result);
	}

	private static byte[] Deck(string shapes, string? notes, string? diagramData)
	{
		using var stream = new MemoryStream();
		using (var document = PresentationDocument.Create(stream, PresentationDocumentType.Presentation))
		{
			var presentationPart = document.AddPresentationPart();
			presentationPart.Presentation = new Presentation(new SlideIdList());
			var slidePart = presentationPart.AddNewPart<SlidePart>();
			if (diagramData is not null)
			{
				var dataPart = slidePart.AddNewPart<DiagramDataPart>(DiagramDataId);
				dataPart.DataModelRoot = new DocumentFormat.OpenXml.Drawing.Diagrams.DataModelRoot(diagramData);
			}

			slidePart.Slide = new Slide($"<p:sld {Namespaces}><p:cSld><p:spTree>{GroupProperties}{shapes}</p:spTree></p:cSld></p:sld>");
			if (notes is not null)
			{
				var notesPart = slidePart.AddNewPart<NotesSlidePart>();
				notesPart.NotesSlide = new NotesSlide($"<p:notes {Namespaces}><p:cSld><p:spTree>{GroupProperties}{Shape(2, "Notes", "<p:ph type=\"body\" idx=\"1\"/>", Paragraph(notes))}</p:spTree></p:cSld></p:notes>");
			}

			presentationPart.Presentation.SlideIdList!.Append(new SlideId { Id = 256, RelationshipId = presentationPart.GetIdOfPart(slidePart) });
			presentationPart.Presentation.Save();
		}

		return stream.ToArray();
	}

	private static string Shape(int id, string name, string placeholder, string paragraphs)
		=> $"<p:sp><p:nvSpPr><p:cNvPr id=\"{id}\" name=\"{name}\"/><p:cNvSpPr/><p:nvPr>{placeholder}</p:nvPr></p:nvSpPr><p:spPr/><p:txBody><a:bodyPr/><a:lstStyle/>{paragraphs}</p:txBody></p:sp>";

	private static string Paragraph(string text) => $"<a:p><a:r><a:t>{text}</a:t></a:r></a:p>";

	private static string Cell(string text) => $"<a:tc><a:txBody><a:bodyPr/><a:lstStyle/>{Paragraph(text)}</a:txBody><a:tcPr/></a:tc>";
}
