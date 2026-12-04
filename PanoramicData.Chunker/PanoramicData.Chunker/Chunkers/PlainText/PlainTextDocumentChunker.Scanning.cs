using PanoramicData.Chunker.Models;

namespace PanoramicData.Chunker.Chunkers.PlainText;

public partial class PlainTextDocumentChunker
{
	/// <summary>
	/// Per-run state for one <see cref="ChunkAsync"/> call, so one instance can chunk several documents at once.
	/// </summary>
	private sealed class ChunkingContext
	{
		public List<ChunkerBase> Chunks { get; } = [];

		public Stack<(int Level, Guid Id)> Headers { get; } = new();

		public int Index { get; set; }

		public string? PreviousLine { get; set; }

		public ChunkerBase? PreviousChunk { get; set; }

		public int SequenceNumber { get; set; }

		public Guid? CurrentParentId => Headers.Count > 0 ? Headers.Peek().Id : null;
	}

	private List<ChunkerBase> ProcessLines(ChunkingContext context, string[] lines)
	{
		while (context.Index < lines.Length)
		{
			var line = lines[context.Index];

			if (string.IsNullOrWhiteSpace(line))
			{
				context.PreviousLine = line;
				context.Index++;
				continue;
			}

			if (TryAddHeading(lines, line, context) || TryAddListItem(line, context) || TryAddCodeBlock(lines, line, context))
			{
				continue;
			}

			TryAddParagraph(lines, context);
		}

		return context.Chunks;
	}

	private bool TryAddHeading(string[] lines, string line, ChunkingContext context)
	{
		var index = context.Index;
		var heading = DetectHeading(lines, ref index, context.PreviousLine, context.PreviousChunk);
		context.Index = index;
		if (heading == null)
		{
			return false;
		}

		while (context.Headers.Count > 0 && context.Headers.Peek().Level >= heading.HeadingLevel)
		{
			_ = context.Headers.Pop();
		}

		heading.ParentId = context.CurrentParentId;
		heading.Depth = context.Headers.Count;
		heading.SequenceNumber = context.SequenceNumber++;

		context.Headers.Push((heading.HeadingLevel, heading.Id));
		context.Chunks.Add(heading);
		context.PreviousLine = line;
		context.PreviousChunk = heading;
		return true;
	}

	private bool TryAddListItem(string line, ChunkingContext context)
	{
		var listItem = DetectListItem(line, context.PreviousLine, context.PreviousChunk);
		if (listItem == null)
		{
			return false;
		}

		AddContent(listItem, listItem.Content, context);
		context.PreviousLine = line;
		context.Index++;
		return true;
	}

	private bool TryAddCodeBlock(string[] lines, string line, ChunkingContext context)
	{
		var index = context.Index;
		var codeBlock = DetectCodeBlock(lines, ref index);
		context.Index = index;
		if (codeBlock == null)
		{
			return false;
		}

		AddContent(codeBlock, codeBlock.Content, context);
		context.PreviousLine = line;
		return true;
	}

	private void TryAddParagraph(string[] lines, ChunkingContext context)
	{
		var index = context.Index;
		var paragraph = DetectParagraph(lines, ref index);
		context.Index = index;
		if (paragraph == null)
		{
			return;
		}

		AddContent(paragraph, paragraph.Content, context);
		context.PreviousLine = index > 0 ? lines[index - 1] : null;
	}

	private void AddContent(ContentChunk chunk, string text, ChunkingContext context)
	{
		chunk.ParentId = context.CurrentParentId;
		chunk.Depth = context.Headers.Count + 1;
		chunk.SequenceNumber = context.SequenceNumber++;
		PopulateQualityMetrics(chunk, text);
		context.Chunks.Add(chunk);
		context.PreviousChunk = chunk;
	}
}
