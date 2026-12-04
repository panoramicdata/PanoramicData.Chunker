using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Presentation;
using System.Text;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;

namespace PanoramicData.Chunker.Chunkers.Pptx;

public partial class PptxDocumentChunker
{
	private PptxTitleChunk? CreateTitleChunk(ChunkingContext context, P.Shape shape, int slideNumber, Guid slideId, bool isSubtitle)
	{
		var text = GetShapeText(shape);
		if (string.IsNullOrWhiteSpace(text))
		{
			return null;
		}

		var kind = isSubtitle ? "subtitle" : "title";

		return new PptxTitleChunk
		{
			Content = text,
			SlideNumber = slideNumber,
			IsSubtitle = isSubtitle,
			PlaceholderType = GetPlaceholderType(shape),
			HasFormatting = HasFormatting(shape),
			ParentId = slideId,
			SequenceNumber = context.SequenceNumber++,
			SpecificType = kind,
			Metadata = CreateMetadata(slideNumber, $"slide{slideNumber}/{kind}", kind, $"slide{slideNumber}"),
			Annotations = ExtractAnnotations(shape),
			QualityMetrics = CalculateQualityMetrics(text)
		};
	}

	private PptxContentChunk CreateContentChunk(ChunkingContext context, P.Shape shape, string text, int slideNumber, Guid slideId, string? placeholderType) => new()
	{
		Content = text,
		SlideNumber = slideNumber,
		SourceType = placeholderType ?? "textBox",
		PlaceholderType = placeholderType,
		HasFormatting = HasFormatting(shape),
		ShapeName = shape.NonVisualShapeProperties?.NonVisualDrawingProperties?.Name?.Value,
		ParentId = slideId,
		SequenceNumber = context.SequenceNumber++,
		SpecificType = "content",
		Metadata = CreateMetadata(slideNumber, $"slide{slideNumber}/content", "content", $"slide{slideNumber}"),
		Annotations = ExtractAnnotations(shape),
		QualityMetrics = CalculateQualityMetrics(text)
	};

	private PptxNotesChunk? ExtractNotesChunk(ChunkingContext context, NotesSlidePart notesSlidePart, int slideNumber, Guid slideId)
	{
		var commonSlideData = notesSlidePart.NotesSlide?.CommonSlideData;
		if (commonSlideData == null)
		{
			return null;
		}

		var notesContent = string.Join(Environment.NewLine, GetNotesTexts(commonSlideData)).Trim();
		return string.IsNullOrWhiteSpace(notesContent) ? null : CreateNotesChunk(context, notesContent, slideNumber, slideId);
	}

	// The slide image placeholder carries no text
	private static IEnumerable<string> GetNotesTexts(CommonSlideData commonSlideData)
		=> (commonSlideData.ShapeTree?.Elements<P.Shape>() ?? [])
			.Where(shape => GetPlaceholderType(shape) != "sldImg")
			.Select(GetShapeText)
			.Where(text => !string.IsNullOrWhiteSpace(text));
	private static void ExtractImagesFromSlide(ChunkingContext context, Slide slide, int slideNumber, Guid slideId)
	{
		var pictures = slide.Descendants<P.Picture>()
			.Where(picture => picture.Descendants<A.Blip>().FirstOrDefault()?.Embed?.Value != null);

		foreach (var _ in pictures)
		{
			context.Chunks.Add(CreateImageChunk(context, "image", slideNumber, slideId, null));
		}

		foreach (var _ in slide.Descendants<P.GraphicFrame>().Where(IsChartFrame))
		{
			var chunk = CreateImageChunk(context, "chart", slideNumber, slideId, "chart");
			chunk.IsChart = true;
			context.Chunks.Add(chunk);
		}
	}

	private static bool IsChartFrame(P.GraphicFrame frame)
		=> frame.Descendants<A.GraphicData>().FirstOrDefault()?.Uri?.Value?.Contains("chart") == true;

	private static PptxImageChunk CreateImageChunk(ChunkingContext context, string visualType, int slideNumber, Guid slideId, string? chartType)
	{
		var metadata = CreateMetadata(slideNumber, $"slide{slideNumber}/{visualType}", visualType, $"slide{slideNumber}");
		metadata.HasImage = true;

		return new PptxImageChunk
		{
			SlideNumber = slideNumber,
			VisualType = visualType,
			IsChart = visualType == "chart",
			ChartType = chartType,
			Position = null,
			ParentId = slideId,
			SequenceNumber = context.SequenceNumber++,
			SpecificType = visualType,
			MimeType = "image/unknown",
			BinaryReference = Guid.NewGuid().ToString(),
			Metadata = metadata
		};
	}

	private static string GetShapeText(P.Shape shape)
	{
		var textBody = shape.TextBody;
		if (textBody == null)
		{
			return string.Empty;
		}

		var sb = new StringBuilder();
		foreach (var paragraph in textBody.Elements<A.Paragraph>())
		{
			_ = sb.Append(GetRunsText(paragraph)).AppendLine();
		}

		return WhitespaceRegex().Replace(sb.ToString(), " ").Trim();
	}

	// Runs and fields in order; a soft line break becomes a space so the words either side stay apart.
	private static string GetRunsText(A.Paragraph paragraph)
		=> string.Concat(paragraph.ChildElements.Select(element => element switch
		{
			A.Run run => run.Text?.Text,
			A.Field field => field.Text?.Text,
			A.Break => " ",
			_ => null
		}).Where(text => !string.IsNullOrEmpty(text)));

	private static string? GetPlaceholderType(P.Shape shape)
		=> shape.NonVisualShapeProperties?
			.ApplicationNonVisualDrawingProperties?
			.PlaceholderShape?
			.Type?.Value.ToString();
}
