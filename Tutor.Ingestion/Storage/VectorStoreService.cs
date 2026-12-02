using System.Text.Json;
using Tutor.Ingestion.Embedding;



namespace Tutor.Ingestion.Storage;

/// <summary>
/// Service for storing and searching content chunks with embeddings.
/// Uses JSON file storage for simplicity.
/// Supports LSH-based candidate generation and combined similarity scoring.
/// </summary>
public sealed class VectorStoreService : IVectorStore
{
    private const string ChunksFileName = "content_chunks.json";
    private readonly LSHService lshService;
    private readonly SimHashService simHashService;
    private List<ContentChunk>? cachedChunks;

    // Singleton shared by every circuit and the background queue: every read and write of
    // cachedChunks goes through this gate so a search never enumerates the list while an
    // upload mutates it, and two saves never write the file at once.
    private readonly SemaphoreSlim gate = new(1, 1);

    // Default LSH threshold for candidate generation (max Hamming distance)
    private const int DefaultLshThreshold = 64;

    // Scoring weights for combined similarity
    private const float CosineWeight = 0.70f;
    private const float SemanticWeight = 0.20f;
    private const float LexicalWeight = 0.10f;

    /// <summary>
    /// Gets the current chunks file path (from the injected <see cref="IIngestionPaths"/>).
    /// </summary>
    private string ChunksFilePath => Path.Combine(paths.GetVectorStoreDirectory(), ChunksFileName);

    private readonly IIngestionPaths paths;

    public VectorStoreService(LSHService lshService, SimHashService simHashService, IIngestionPaths? paths = null)
    {
        this.paths = paths ?? new DefaultIngestionPaths();
        this.lshService = lshService;
        this.simHashService = simHashService;
        IngestionLog.Debug($"VectorStoreService initialized at: {ChunksFilePath}");
    }

    /// <summary>
    /// Store chunks for a resource (replaces any existing chunks for that resource).
    /// </summary>
    public async Task StoreChunksAsync(string resourceId, string curriculumId, List<ContentChunk> chunks)
    {
        IngestionLog.Info($"VectorStore: Storing {chunks.Count} chunks for resource {resourceId}");
        await gate.WaitAsync();
        try
        {
            var allChunks = await LoadChunksAsync();
        
            // Remove existing chunks for this resource
            var removed = allChunks.RemoveAll(c => c.ResourceId == resourceId);
            if (removed > 0)
                IngestionLog.Debug($"VectorStore: Removed {removed} existing chunks for resource {resourceId}");
        
            // Add new chunks
            allChunks.AddRange(chunks);
        
            await SaveChunksAsync(allChunks);
            IngestionLog.Debug($"VectorStore: Total chunks now: {allChunks.Count}");
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Remove all chunks for a specific resource.
    /// </summary>
    public async Task RemoveChunksForResourceAsync(string resourceId)
    {
        IngestionLog.Debug($"VectorStore: Removing chunks for resource {resourceId}");
        await gate.WaitAsync();
        try
        {
            var allChunks = await LoadChunksAsync();
            var removed = allChunks.RemoveAll(c => c.ResourceId == resourceId);
            IngestionLog.Info($"VectorStore: Removed {removed} chunks for resource {resourceId}");
            await SaveChunksAsync(allChunks);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Remove all chunks for a specific curriculum.
    /// </summary>
    public async Task RemoveChunksForCurriculumAsync(string curriculumId)
    {
        IngestionLog.Debug($"VectorStore: Removing chunks for curriculum {curriculumId}");
        await gate.WaitAsync();
        try
        {
            var allChunks = await LoadChunksAsync();
            var removed = allChunks.RemoveAll(c => c.CurriculumId == curriculumId);
            IngestionLog.Info($"VectorStore: Removed {removed} chunks for curriculum {curriculumId}");
            await SaveChunksAsync(allChunks);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Search for the most relevant chunks given a query embedding.
    /// Uses cosine similarity only (for backward compatibility when signatures are not available).
    /// </summary>
    public async Task<List<ContentChunk>> SearchAsync(
        float[] queryEmbedding, 
        string curriculumId, 
        int topK = 5,
        float minSimilarity = 0.3f)
    {
        IngestionLog.Debug($"VectorStore: Searching curriculum {curriculumId} (topK={topK})");
        var allChunks = await SnapshotChunksAsync();
        
        // Filter to curriculum and calculate similarities
        var results = allChunks
            .Where(c => c.CurriculumId == curriculumId && c.Embedding.Length > 0)
            .Select(c => new { Chunk = c, Similarity = EmbeddingMath.CosineSimilarity(queryEmbedding, c.Embedding) })
            .Where(x => x.Similarity >= minSimilarity)
            .OrderByDescending(x => x.Similarity)
            .Take(topK)
            .Select(x => x.Chunk)
            .ToList();
        
        IngestionLog.Debug($"VectorStore: Found {results.Count} matching chunks");

        return results;
    }

    /// <summary>
    /// Search using a text query with combined similarity scoring.
    /// Uses LSH for candidate generation and combines cosine, semantic, and lexical similarity.
    /// </summary>
    public async Task<List<ContentChunk>> SearchAsync(
        string query,
        string curriculumId,
        IEmbeddingProvider embeddingService,
        int topK = 5,
        float minSimilarity = 0.3f,
        CancellationToken ct = default)
    {
        return await SearchAsync(query, curriculumId, embeddingService, topK, minSimilarity, DefaultLshThreshold, ct);
    }

    /// <summary>
    /// Search using a text query with combined similarity scoring and configurable LSH threshold.
    /// </summary>
    /// <param name="query">The search query text.</param>
    /// <param name="curriculumId">The curriculum to search within.</param>
    /// <param name="embeddingService">Service to generate query embedding.</param>
    /// <param name="topK">Maximum number of results to return.</param>
    /// <param name="minSimilarity">Minimum cosine similarity threshold.</param>
    /// <param name="lshThreshold">Maximum LSH Hamming distance for candidate selection.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>List of most relevant content chunks.</returns>
    public async Task<List<ContentChunk>> SearchAsync(
        string query,
        string curriculumId,
        IEmbeddingProvider embeddingService,
        int topK,
        float minSimilarity,
        int lshThreshold,
        CancellationToken ct = default)
    {
        // Get query embedding
        var queryEmbedding = await embeddingService.GetEmbeddingAsync(query, ct);
        if (queryEmbedding.Length == 0)
            return [];

        // Compute query signatures
        var querySemanticSig = lshService.GetSignature(queryEmbedding);
        var queryLexicalSig = simHashService.GetSignature64(query);

        var allChunks = await SnapshotChunksAsync();

        // Filter to curriculum with valid embeddings
        var candidateChunks = allChunks
            .Where(c => c.CurriculumId == curriculumId && c.Embedding.Length > 0)
            .ToList();

        if (candidateChunks.Count == 0)
            return [];

        // Check if any chunks have semantic signatures for LSH filtering
        var chunksWithSignatures = candidateChunks
            .Where(c => c.SemanticSignature != null && c.SemanticSignature.Length > 0)
            .ToList();

        List<ContentChunk> candidates;

        if (chunksWithSignatures.Count > 0 && querySemanticSig.Length > 0)
        {
            // LSH candidate generation: filter by Hamming distance
            candidates = chunksWithSignatures
                .Where(c => LSHService.HammingDistance(querySemanticSig, c.SemanticSignature) <= lshThreshold)
                .ToList();

            // If no candidates pass LSH filter, fall back to all chunks with signatures
            if (candidates.Count == 0)
            {
                candidates = chunksWithSignatures;
            }
        }
        else
        {
            // No signatures available, use all candidate chunks (fallback to cosine-only)
            candidates = candidateChunks;
        }

        // Score and rank candidates
        var scoredResults = candidates
            .Select(c => new
            {
                Chunk = c,
                Cosine = EmbeddingMath.CosineSimilarity(queryEmbedding, c.Embedding),
                SemanticHamming = c.SemanticSignature != null && c.SemanticSignature.Length > 0
                    ? LSHService.HammingDistance(querySemanticSig, c.SemanticSignature)
                    : lshService.BitCount, // Max distance if no signature
                LexicalHamming = SimHashService.HammingDistance(queryLexicalSig, c.LexicalSignature)
            })
            .Where(x => x.Cosine >= minSimilarity) // Enforce minimum cosine similarity
            .Select(x => new
            {
                x.Chunk,
                x.Cosine,
                SemanticScore = 1.0f - ((float)x.SemanticHamming / lshService.BitCount),
                LexicalScore = 1.0f - ((float)x.LexicalHamming / SimHashService.BitCount),
            })
            .Select(x => new
            {
                x.Chunk,
                CombinedScore = (CosineWeight * x.Cosine) + (SemanticWeight * x.SemanticScore) + (LexicalWeight * x.LexicalScore)
            })
            .OrderByDescending(x => x.CombinedScore)
            .Take(topK)
            .Select(x => x.Chunk)
            .ToList();

        return scoredResults;
    }

    /// <summary>
    /// Get all chunks for a specific resource.
    /// </summary>
    public async Task<List<ContentChunk>> GetChunksForResourceAsync(string resourceId)
    {
        var allChunks = await SnapshotChunksAsync();
        return [.. allChunks.Where(c => c.ResourceId == resourceId).OrderBy(c => c.ChunkIndex)];
    }

    /// <summary>
    /// Check if a resource has been chunked and embedded.
    /// </summary>
    public async Task<bool> HasChunksForResourceAsync(string resourceId)
    {
        var allChunks = await SnapshotChunksAsync();
        return allChunks.Any(c => c.ResourceId == resourceId);
    }

    /// <summary>
    /// Get statistics about stored chunks.
    /// </summary>
    public async Task<(int TotalChunks, int ResourceCount, int CurriculumCount)> GetStatsAsync()
    {
        var allChunks = await SnapshotChunksAsync();
        return (
            allChunks.Count,
            allChunks.Select(c => c.ResourceId).Distinct().Count(),
            allChunks.Select(c => c.CurriculumId).Distinct().Count()
        );
    }

    /// <summary>A private copy of the chunk list, taken under the gate, safe to enumerate.</summary>
    private async Task<List<ContentChunk>> SnapshotChunksAsync()
    {
        await gate.WaitAsync();
        try
        {
            return [.. await LoadChunksAsync()];
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<List<ContentChunk>> LoadChunksAsync()
    {
        if (cachedChunks != null)
            return cachedChunks;

        try
        {
            if (File.Exists(ChunksFilePath))
            {
                var json = await File.ReadAllTextAsync(ChunksFilePath);
                cachedChunks = JsonSerializer.Deserialize<List<ContentChunk>>(json) ?? [];
            }
            else
            {
                cachedChunks = [];
            }
        }
        catch (Exception ex)
        {
            // Keep the unreadable file aside so the next save does not destroy it.
            try
            {
                var backup = $"{ChunksFilePath}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}";
                File.Copy(ChunksFilePath, backup, overwrite: true);
                IngestionLog.Error($"VectorStore: unreadable chunks file kept as {backup} - {ex.Message}", ex);
            }
            catch { }
            cachedChunks = [];
        }

        return cachedChunks;
    }

    private async Task SaveChunksAsync(List<ContentChunk> chunks)
    {
        try
        {
            var json = JsonSerializer.Serialize(chunks, new JsonSerializerOptions { WriteIndented = false });
            var tempPath = ChunksFilePath + ".tmp";
            await File.WriteAllTextAsync(tempPath, json);
            File.Move(tempPath, ChunksFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            IngestionLog.Error($"VectorStore: failed to persist chunks to {ChunksFilePath} - {ex.Message}", ex);
            throw;
        }

        // Only reflect the new state in the cache once it is actually on disk, so a failed
        // write leaves cachedChunks matching the file instead of silently running ahead of it.
        cachedChunks = chunks;
    }

    /// <summary>
    /// Clear all stored chunks (for debugging/reset).
    /// </summary>
    public async Task ClearAllAsync()
    {
        await gate.WaitAsync();
        try
        {
            cachedChunks = [];
            if (File.Exists(ChunksFilePath))
            {
                File.Delete(ChunksFilePath);
            }
        }
        catch { }
        finally
        {
            gate.Release();
        }
    }
}
