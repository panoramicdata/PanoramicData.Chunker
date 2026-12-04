using AwesomeAssertions;
using PanoramicData.Chunker.Configuration;
using PanoramicData.Chunker.Infrastructure;
using PanoramicData.Chunker.Interfaces;
using PanoramicData.Chunker.Models;
using PanoramicData.Chunker.Tests.Utilities;

namespace PanoramicData.Chunker.Tests.Unit.Chunkers;

/// <summary>
/// One chunker instance serves many documents at once: through a shared factory, the static
/// <see cref="DocumentChunker"/>, or a caller's own field. Each result must hold only its own document's text.
/// </summary>
public class ConcurrentChunkingTests
{
	private const int Documents = 16;

	private const int Rounds = 4;

	public static TheoryData<DocumentType> AllTypes()
	{
		var data = new TheoryData<DocumentType>();
		foreach (var type in MarkedDocuments.Types)
		{
			data.Add(type);
		}

		return data;
	}

	[Theory]
	[MemberData(nameof(AllTypes))]
	public async Task ChunkAsync_ShouldReturnTheDocumentsText_WhenEachDocumentIsChunkedAlone(DocumentType type)
	{
		var chunker = new ChunkerFactory().GetChunker(type);
		var cancellationToken = TestContext.Current.CancellationToken;
		var options = new ChunkingOptions { ValidateChunks = false, IncludeQualityMetrics = false, ExtractImages = false };

		for (var index = 0; index < 3; index++)
		{
			await using var stream = new MemoryStream(MarkedDocuments.Create(type, Marker(index)));
			var result = await chunker.ChunkAsync(stream, options, cancellationToken);
			AssertEachHoldsOnlyItsOwnText([(Marker(index), result)]);
		}
	}

	[Theory]
	[MemberData(nameof(AllTypes))]
	public async Task ChunkAsync_ShouldReturnEachDocumentsOwnText_WhenOneInstanceChunksManyDocumentsAtOnce(DocumentType type)
	{
		var chunker = new ChunkerFactory().GetChunker(type);

		for (var round = 0; round < Rounds; round++)
		{
			var results = await ChunkAllAsync(type, (stream, options, cancellationToken) => chunker.ChunkAsync(stream, options, cancellationToken));
			AssertEachHoldsOnlyItsOwnText(results);
		}
	}

	[Theory]
	[MemberData(nameof(AllTypes))]
	public async Task DocumentChunkerChunkAsync_ShouldReturnEachDocumentsOwnText_WhenCalledForManyDocumentsAtOnce(DocumentType type)
	{
		for (var round = 0; round < Rounds; round++)
		{
			var results = await ChunkAllAsync(type, (stream, options, cancellationToken) => DocumentChunker.ChunkAsync(stream, type, options, cancellationToken));
			AssertEachHoldsOnlyItsOwnText(results);
		}
	}

	private static async Task<List<(string Marker, ChunkingResult Result)>> ChunkAllAsync(
		DocumentType type,
		Func<Stream, ChunkingOptions, CancellationToken, Task<ChunkingResult>> chunk)
	{
		var cancellationToken = TestContext.Current.CancellationToken;
		var markers = Enumerable.Range(0, Documents).Select(Marker).ToList();
		var documents = markers.Select(marker => (Marker: marker, Bytes: MarkedDocuments.Create(type, marker))).ToList();
		var tasks = documents.Select(document => Task.Run(async () =>
		{
			await using var stream = new MemoryStream(document.Bytes);
			var options = new ChunkingOptions { ValidateChunks = false, IncludeQualityMetrics = false, ExtractImages = false };
			return (document.Marker, Result: await chunk(stream, options, cancellationToken));
		}, cancellationToken));
		return [.. await Task.WhenAll(tasks)];
	}

	private static void AssertEachHoldsOnlyItsOwnText(List<(string Marker, ChunkingResult Result)> results)
	{
		var markers = results.Select(r => r.Marker).ToList();
		foreach (var (marker, result) in results)
		{
			ChunkAssert.Succeeded(result);
			var text = MarkedDocuments.TextOf(result);
			_ = text.Should().Contain(marker, "each document's own text must be in its result");
			_ = markers.Where(other => other != marker && text.Contains(other, StringComparison.Ordinal)).Should()
				.BeEmpty("no other document's text may appear in the result for {0}", marker);
			_ = result.Chunks.Select(chunk => chunk.SequenceNumber).Order().Should()
				.Equal(Enumerable.Range(0, result.Chunks.Count), "each result numbers its own chunks from 0 for {0}", marker);
		}
	}

	// Equal length, so no marker is part of another.
	private static string Marker(int index) => $"mark{(char)('a' + (index / 26))}{(char)('a' + (index % 26))}word";
}
