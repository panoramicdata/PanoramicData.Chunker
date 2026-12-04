using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Presentation;
using PanoramicData.Chunker.Configuration;
using PanoramicData.Chunker.Interfaces;
using PanoramicData.Chunker.Models;
using PanoramicData.Chunker.Utilities;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;

namespace PanoramicData.Chunker.Chunkers.Pptx;

public partial class PptxDocumentChunker
{
	private void ExtractSlideChunks(ChunkingContext context, SlidePart slidePart, int slideNumber)
	{
		var slide = slidePart.Slide;
		if (slide?.CommonSlideData == null)
		{
			return;
		}

		var shapeTree = slide.CommonSlideData.ShapeTree;
		// Descendants, not Elements: shapes inside a group shape carry text too.
		var shapes = (shapeTree?.Descendants<P.Shape>() ?? []).ToList();
		var titleShape = shapes.FirstOrDefault(s => IsTitlePlaceholder(GetPlaceholderType(s)));
		var slideTitle = titleShape == null ? null : GetShapeText(titleShape);

		var slideChunk = CreateSlideChunk(context, slidePart, slide, shapes.Count, slideTitle, slideNumber);
		context.Chunks.Add(slideChunk);

		if (titleShape != null && !string.IsNullOrWhiteSpace(slideTitle))
		{
			AddChunk(context, CreateTitleChunk(context, titleShape, slideNumber, slideChunk.Id, false));
		}

		foreach (var shape in shapes)
		{
			ExtractShapeChunk(context, shape, slideNumber, slideChunk.Id);
		}

		ExtractSlideAttachments(context, slidePart, slide, slideNumber, slideChunk.Id);
	}

	private void ExtractSlideAttachments(ChunkingContext context, SlidePart slidePart, Slide slide, int slideNumber, Guid slideId)
	{
		foreach (var table in slide.CommonSlideData?.ShapeTree?.Descendants<A.Table>() ?? [])
		{
			AddChunk(context, CreateTableChunk(context, table, slideNumber, slideId));
		}

		ExtractSmartArtChunks(context, slidePart, slide, slideNumber, slideId);

		if (slidePart.NotesSlidePart != null)
		{
			AddChunk(context, ExtractNotesChunk(context, slidePart.NotesSlidePart, slideNumber, slideId));
		}

		ExtractImagesFromSlide(context, slide, slideNumber, slideId);
	}

	private static PptxSlideChunk CreateSlideChunk(ChunkingContext context, SlidePart slidePart, Slide slide, int shapeCount, string? slideTitle, int slideNumber) => new()
	{
		SlideNumber = slideNumber,
		Title = slideTitle,
		LayoutName = slidePart.SlideLayoutPart?.SlideLayout?.CommonSlideData?.Name?.Value,
		HasNotes = slidePart.NotesSlidePart != null,
		ShapeCount = shapeCount,
		HasAnimations = slide.Timing != null,
		HasTransitions = slide.Transition != null,
		ParentId = null,
		SequenceNumber = context.SequenceNumber++,
		SpecificType = "slide",
		Metadata = CreateMetadata(slideNumber, $"slide{slideNumber}", "slide", $"slide{slideNumber}")
	};

	private void ExtractShapeChunk(ChunkingContext context, P.Shape shape, int slideNumber, Guid slideId)
	{
		var placeholderType = GetPlaceholderType(shape);

		// The title was already processed
		if (IsTitlePlaceholder(placeholderType))
		{
			return;
		}

		if (placeholderType == "subTitle")
		{
			AddChunk(context, CreateTitleChunk(context, shape, slideNumber, slideId, true));
			return;
		}

		var text = GetShapeText(shape);
		if (!string.IsNullOrWhiteSpace(text))
		{
			AddChunk(context, CreateContentChunk(context, shape, text, slideNumber, slideId, placeholderType));
		}
	}

	private static bool IsTitlePlaceholder(string? placeholderType) => placeholderType is "title" or "ctrTitle";

	private ChunkQualityMetrics CalculateQualityMetrics(string text) => ChunkFactory.CreateQualityMetrics(_tokenCounter, text, ChunkFactory.CountSpaceSeparatedWords(text));
}
