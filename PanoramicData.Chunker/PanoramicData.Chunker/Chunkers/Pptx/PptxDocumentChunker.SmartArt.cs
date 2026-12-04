using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using Dgm = DocumentFormat.OpenXml.Drawing.Diagrams;
using P = DocumentFormat.OpenXml.Presentation;

namespace PanoramicData.Chunker.Chunkers.Pptx;

public partial class PptxDocumentChunker
{
	private const string DiagramUri = "http://schemas.openxmlformats.org/drawingml/2006/diagram";

	// SmartArt keeps its text in a separate diagram data part that the slide's graphic frame points at.
	private void ExtractSmartArtChunks(ChunkingContext context, SlidePart slidePart, P.Slide slide, int slideNumber, Guid slideId)
	{
		foreach (var frame in slide.Descendants<P.GraphicFrame>())
		{
			var text = GetSmartArtText(slidePart, frame);
			if (!string.IsNullOrWhiteSpace(text))
			{
				AddChunk(context, CreateSmartArtChunk(context, frame, text, slideNumber, slideId));
			}
		}
	}

	private static string GetSmartArtText(SlidePart slidePart, P.GraphicFrame frame)
	{
		var points = FindDiagramData(slidePart, frame)?.DataModelRoot?.PointList?.Elements<Dgm.Point>() ?? [];
		return string.Join(Environment.NewLine, points.Where(IsContentNode).Select(GetNodeText).Where(text => !string.IsNullOrWhiteSpace(text)));
	}

	private static DiagramDataPart? FindDiagramData(SlidePart slidePart, P.GraphicFrame frame)
	{
		var graphicData = frame.Descendants<A.GraphicData>().FirstOrDefault();
		if (graphicData?.Uri?.Value != DiagramUri)
		{
			return null;
		}

		var dataPartId = graphicData.Descendants<Dgm.RelationshipIds>().FirstOrDefault()?.DataPart?.Value;
		return dataPartId is not null && slidePart.TryGetPartById(dataPartId, out var part) ? part as DiagramDataPart : null;
	}

	// Content nodes have no type, or "node"; connectors and the document and presentation points hold no reader-facing text.
	private static bool IsContentNode(Dgm.Point point) => point.Type is null || point.Type.Value == Dgm.PointValues.Node;

	private static string GetNodeText(Dgm.Point point)
		=> point.TextBody is null
			? string.Empty
			: WhitespaceRegex().Replace(string.Join(' ', point.TextBody.Elements<A.Paragraph>().Select(GetRunsText)), " ").Trim();

	private PptxContentChunk CreateSmartArtChunk(ChunkingContext context, P.GraphicFrame frame, string text, int slideNumber, Guid slideId) => new()
	{
		Content = text,
		SlideNumber = slideNumber,
		SourceType = "smartart",
		ShapeName = frame.NonVisualGraphicFrameProperties?.NonVisualDrawingProperties?.Name?.Value,
		ParentId = slideId,
		SequenceNumber = context.SequenceNumber++,
		SpecificType = "smartart",
		Metadata = CreateMetadata(slideNumber, $"slide{slideNumber}/smartart", "smartart", $"slide{slideNumber}"),
		QualityMetrics = CalculateQualityMetrics(text)
	};
}
