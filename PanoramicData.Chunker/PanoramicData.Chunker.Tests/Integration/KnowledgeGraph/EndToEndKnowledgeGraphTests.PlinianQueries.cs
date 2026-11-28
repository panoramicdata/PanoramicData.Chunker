using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using PanoramicData.Chunker.Chunkers.Html;
using PanoramicData.Chunker.Configuration;
using PanoramicData.Chunker.Infrastructure;
using PanoramicData.Chunker.Interfaces.KnowledgeGraph;
using PanoramicData.Chunker.KnowledgeGraph.Extractors;
using PanoramicData.Chunker.Models.KnowledgeGraph;

namespace PanoramicData.Chunker.Tests.Integration.KnowledgeGraph;

public partial class EndToEndKnowledgeGraphTests
{
	private async Task<List<Entity>> QueryPlinianEntitiesAsync(ICypherQueryExecutor cypherExecutor, IGraphStore graphStore, Graph graph)
	{
		// Cypher Query 1: Find entities related to "Plinian"
		_output.WriteLine("Cypher Query: MATCH (e:Entity) WHERE toLower(e.Name) CONTAINS 'plinian' RETURN e");
		var plinianCypherQuery = @"
			MATCH (e:Entity)
			WHERE toLower(e.Name) CONTAINS 'plinian'
			RETURN e
		";

		List<Entity> plinianEntities;
		try
		{
			var plinianResults = await cypherExecutor.ExecuteQueryAsync<Entity>(
				plinianCypherQuery,
				null,
				_cancellationToken
			);
			plinianEntities = [.. plinianResults];

			_output.WriteLine($"✅ Cypher query executed successfully");
			_output.WriteLine($"Found {plinianEntities.Count} entities related to 'Plinian' using Cypher:");
		}
		catch (Exception ex)
		{
			_output.WriteLine($"⚠️  Cypher query not available (Apache AGE not installed): {ex.Message}");
			_output.WriteLine("Falling back to in-memory graph query...");

			// Fallback to in-memory query
			plinianEntities = await FallbackEntitiesByNameAsync(graphStore, graph, "plinian");

			_output.WriteLine($"Found {plinianEntities.Count} entities related to 'Plinian' using fallback:");
		}

		foreach (var entity in plinianEntities.Take(10))
		{
			_output.WriteLine($"  - {entity.Name} (Type: {entity.Type}, Confidence: {entity.Confidence:F2})");

			// Check sources for context
			if (entity.Sources.Count > 0)
			{
				var firstSource = entity.Sources.First();
				_output.WriteLine($"    Context: {firstSource.Context}");
			}
		}
		_output.WriteLine("");

		return plinianEntities;
	}

	private async Task QueryPlinianRelationshipsAsync(ICypherQueryExecutor cypherExecutor, IGraphStore graphStore, Graph graph, List<Entity> plinianEntities)
	{
		// Cypher Query 2: Find relationships involving Plinian entities
		if (plinianEntities.Count > 0)
		{
			var plinianEntity = plinianEntities.First();
			_output.WriteLine($"Cypher Query: MATCH (e:Entity {{Id: '{plinianEntity.Id}'}})-[r:Relationship]-(other:Entity) RETURN e, r, other LIMIT 10");

			try
			{
				var relationshipPattern = $"(e:Entity {{Id: '{plinianEntity.Id}'}})-[r:Relationship]-(other:Entity)";
				var cypherMatch = await cypherExecutor.ExecutePatternMatchAsync(
					relationshipPattern,
					null,
					_cancellationToken
				);

				_output.WriteLine($"✅ Cypher pattern match executed successfully");
				_output.WriteLine($"Found {cypherMatch.Relationships.Count} relationships involving '{plinianEntity.Name}':");

				foreach (var rel in cypherMatch.Relationships.Take(10))
				{
					var fromEntity = cypherMatch.Entities.FirstOrDefault(e => e.Id == rel.FromEntityId);
					var toEntity = cypherMatch.Entities.FirstOrDefault(e => e.Id == rel.ToEntityId);

					if (fromEntity != null && toEntity != null)
					{
						_output.WriteLine($"  - {fromEntity.Name} --[{rel.Confidence:F2}]--> {toEntity.Name} (confidence: {rel.Confidence:F2})");
					}
				}
			}
			catch (Exception ex)
			{
				_output.WriteLine($"⚠️  Cypher pattern match not available: {ex.Message}");
				_output.WriteLine("Falling back to in-memory relationship traversal...");

				await LogRelationshipFallbackAsync(graphStore, graph, plinianEntity);
			}
			_output.WriteLine("");
		}
	}

	private async Task LogRelationshipFallbackAsync(IGraphStore graphStore, Graph graph, Entity plinianEntity)
	{
		var loadedGraph = await graphStore.LoadGraphAsync(graph.Id, _cancellationToken);
		var plinianRelationships = loadedGraph!.GetRelationships(plinianEntity.Id, includeIncoming: true);

		_output.WriteLine($"Found {plinianRelationships.Count} relationships using fallback:");
		foreach (var rel in plinianRelationships.Take(10))
		{
			var fromEntity = loadedGraph.GetEntity(rel.FromEntityId);
			var toEntity = loadedGraph.GetEntity(rel.ToEntityId);

			if (fromEntity != null && toEntity != null)
			{
				_output.WriteLine($"  - {fromEntity.Name} --[{rel.Type}]--> {toEntity.Name} (confidence: {rel.Confidence:F2})");
			}
		}
	}

	private async Task QueryDarwinEntitiesAsync(ICypherQueryExecutor cypherExecutor, IGraphStore graphStore, Graph graph)
	{
		// Cypher Query 3: Find Darwin entities
		_output.WriteLine("Cypher Query: MATCH (e:Entity) WHERE toLower(e.Name) CONTAINS 'darwin' RETURN e LIMIT 5");
		try
		{
			var darwinCypherQuery = @"
				MATCH (e:Entity)
				WHERE toLower(e.Name) CONTAINS 'darwin'
				RETURN e
				LIMIT 5
			";

			var darwinResults = await cypherExecutor.ExecuteQueryAsync<Entity>(
				darwinCypherQuery,
				null,
				_cancellationToken
			);
			var darwinEntities = darwinResults.ToList();

			_output.WriteLine($"✅ Cypher query executed successfully");
			_output.WriteLine($"Found {darwinEntities.Count} entities related to 'Darwin':");
			foreach (var entity in darwinEntities)
			{
				_output.WriteLine($"  - {entity.Name} (Type: {entity.Type}, Confidence: {entity.Confidence:F2})");
			}
		}
		catch (Exception ex)
		{
			_output.WriteLine($"⚠️  Cypher query not available: {ex.Message}");
			_output.WriteLine("Falling back to in-memory query...");

			var darwinEntities = (await FallbackEntitiesByNameAsync(graphStore, graph, "darwin")).Take(5).ToList();

			_output.WriteLine($"Found {darwinEntities.Count} entities related to 'Darwin' using fallback:");
			foreach (var entity in darwinEntities)
			{
				_output.WriteLine($"  - {entity.Name} (Type: {entity.Type}, Confidence: {entity.Confidence:F2})");
			}
		}
		_output.WriteLine("");
	}

	private async Task<List<Entity>> FallbackEntitiesByNameAsync(IGraphStore graphStore, Graph graph, string name)
	{
		var loadedGraph = await graphStore.LoadGraphAsync(graph.Id, _cancellationToken);
		loadedGraph.Should().NotBeNull();

		return [.. loadedGraph!.GetEntitiesByName(name)
			.Concat(loadedGraph.Entities.Where(e => e.Name.Contains(name, StringComparison.OrdinalIgnoreCase)))
			.DistinctBy(e => e.Id)];
	}
}
