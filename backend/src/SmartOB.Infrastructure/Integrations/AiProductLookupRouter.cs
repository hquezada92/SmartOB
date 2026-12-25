using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartOB.SharedKernel.Integrations;

namespace SmartOB.Infrastructure.Integrations;

public sealed class AiIntegrationOptions
{
    public const string SectionName = "AiIntegrations";

    public bool EnableSimulatorFallback { get; set; }
    public bool EnableGeminiGoogleSearch { get; set; } = true;
    public int HttpTimeoutSeconds { get; set; } = 60;
    public int ItemLookupCooldownSeconds { get; set; } = 60;

    // Winning V7 defaults (Phase 1 benchmark: 96.3 composite score, 100% precision/URL/price, 4x faster than baseline)
    public AiLookupPipelineMode PipelineMode { get; set; } = AiLookupPipelineMode.VisionSpecParallelStores;
    public string GeminiThinkingLevel { get; set; } = "LOW";
    public string GeminiExtractThinkingLevel { get; set; } = "MINIMAL";
    public string? ExtractionModelOverride { get; set; }
    public bool ForceTwoStepExtraction { get; set; } = true;
    public bool EnableCompactLineParser { get; set; } = true;
    public int MaxOutputTokens { get; set; } = 1536;
    public int MaxImageDimensionPx { get; set; } = 1024;
    public int ImageJpegQuality { get; set; } = 80;
    public int MaxParallelStores { get; set; } = 3;
    public bool EnableLivePriceVerification { get; set; } = true;
    public bool EnableGeminiUrlContext { get; set; }
}

public sealed record GroundedWebSource(string Url, string Title);

public sealed partial class AiProductLookupRouter : IAiProductLookupClient, IAiProviderHealthClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly string[] BlockedAssetExtensions =
    [
        ".jpg", ".jpeg", ".png", ".webp", ".gif", ".svg", ".avif", ".bmp", ".ico", ".tiff", ".css", ".js", ".pdf",
    ];

    private static readonly string[] BlockedAssetPathSegments =
    [
        "/images/", "/img/", "/thumbnails/", "/static/images/", "/media/catalog/product/",
    ];

    private static readonly string[] DeadRedirectTokens =
    [
        "/404", "not-found", "notfound", "/error", "page-not-found",
    ];

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly AiIntegrationOptions _options;
    private readonly ILogger<AiProductLookupRouter> _logger;

    public AiProductLookupRouter(
        IHttpClientFactory httpClientFactory,
        IOptions<AiIntegrationOptions> options,
        ILogger<AiProductLookupRouter> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<AiProviderHealthResult> CheckHealthAsync(
        ActiveAiProviderSnapshot provider,
        CancellationToken cancellationToken = default)
    {
        if (provider.ProviderKind == AiProviderKind.Simulated)
        {
            return new AiProviderHealthResult(
                IsHealthy: true,
                Status: "Healthy",
                RemainingCredits: 100.00m,
                CreditsCurrency: "USD",
                Message: "Simulated AI provider ready for development and testing.");
        }

        try
        {
            using var client = _httpClientFactory.CreateClient("AiProviders");
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.HttpTimeoutSeconds, 5, 120));

            if (provider.ProviderKind == AiProviderKind.Gemini)
            {
                var baseUrl = (provider.BaseUrl ?? "https://generativelanguage.googleapis.com").TrimEnd('/');
                var url = $"{baseUrl}/v1beta/models/{Uri.EscapeDataString(provider.ModelName)}";
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Add("x-goog-api-key", provider.ApiKey);
                using var res = await client.SendAsync(req, cancellationToken);
                if (res.IsSuccessStatusCode)
                {
                    return new AiProviderHealthResult(true, "Healthy", null, null, "Gemini API reachable with Google Search grounding enabled.");
                }

                var errBody = await res.Content.ReadAsStringAsync(cancellationToken);
                var errMsg = ExtractProviderErrorMessage(errBody);
                return new AiProviderHealthResult(false, "Error", null, null, $"Gemini HTTP {(int)res.StatusCode}: {errMsg ?? "Model not found or access denied."}");
            }

            var apiBase = (provider.BaseUrl ?? "https://api.openai.com").TrimEnd('/');
            using var modelsReq = new HttpRequestMessage(HttpMethod.Get, $"{apiBase}/v1/models");
            modelsReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", provider.ApiKey);
            using var modelsRes = await client.SendAsync(modelsReq, cancellationToken);

            if (!modelsRes.IsSuccessStatusCode)
            {
                return new AiProviderHealthResult(false, "Error", null, null, $"{provider.ProviderKind} returned HTTP {(int)modelsRes.StatusCode}.");
            }

            decimal? credits = null;
            string? currency = null;
            try
            {
                using var creditReq = new HttpRequestMessage(HttpMethod.Get, $"{apiBase}/v1/dashboard/billing/credit_grants");
                creditReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", provider.ApiKey);
                using var creditRes = await client.SendAsync(creditReq, cancellationToken);
                if (creditRes.IsSuccessStatusCode)
                {
                    using var doc = await JsonDocument.ParseAsync(
                        await creditRes.Content.ReadAsStreamAsync(cancellationToken),
                        cancellationToken: cancellationToken);
                    if (doc.RootElement.TryGetProperty("total_available", out var avail) && avail.TryGetDecimal(out var dec))
                    {
                        credits = dec;
                        currency = "USD";
                    }
                }
            }
            catch
            {
                // Credit endpoint is optional across OpenAI-compatible providers.
            }

            return new AiProviderHealthResult(true, "Healthy", credits, currency, $"{provider.ProviderKind} API reachable.");
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Health check failed for AI provider {ProviderId} ({Kind})", provider.Id, provider.ProviderKind);
            return new AiProviderHealthResult(false, "Error", null, null, "Provider unreachable.");
        }
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(
        ActiveAiProviderSnapshot provider,
        CancellationToken cancellationToken = default)
    {
        if (provider.ProviderKind == AiProviderKind.Simulated)
        {
            return ["smartob-sim-v1"];
        }

        try
        {
            using var client = _httpClientFactory.CreateClient("AiProviders");
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.HttpTimeoutSeconds, 10, 60));

            if (provider.ProviderKind == AiProviderKind.Gemini)
            {
                var baseUrl = (provider.BaseUrl ?? "https://generativelanguage.googleapis.com").TrimEnd('/');
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/v1beta/models?pageSize=100");
                req.Headers.Add("x-goog-api-key", provider.ApiKey);
                using var res = await client.SendAsync(req, cancellationToken);
                if (!res.IsSuccessStatusCode)
                {
                    return Array.Empty<string>();
                }

                using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                if (!doc.RootElement.TryGetProperty("models", out var modelsProp))
                {
                    return Array.Empty<string>();
                }

                var result = new List<string>();
                foreach (var m in modelsProp.EnumerateArray())
                {
                    var supportsGenerate = m.TryGetProperty("supportedGenerationMethods", out var methods)
                        && methods.EnumerateArray().Any(x => string.Equals(x.GetString(), "generateContent", StringComparison.OrdinalIgnoreCase));
                    if (!supportsGenerate)
                    {
                        continue;
                    }

                    var rawName = m.TryGetProperty("name", out var n) ? n.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(rawName))
                    {
                        result.Add(rawName.StartsWith("models/", StringComparison.OrdinalIgnoreCase) ? rawName["models/".Length..] : rawName);
                    }
                }

                return result;
            }

            var apiBase = (provider.BaseUrl ?? "https://api.openai.com").TrimEnd('/');
            using var openAiReq = new HttpRequestMessage(HttpMethod.Get, $"{apiBase}/v1/models");
            openAiReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", provider.ApiKey);
            using var openAiRes = await client.SendAsync(openAiReq, cancellationToken);
            if (!openAiRes.IsSuccessStatusCode)
            {
                return Array.Empty<string>();
            }

            using var openAiDoc = await JsonDocument.ParseAsync(await openAiRes.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            if (!openAiDoc.RootElement.TryGetProperty("data", out var dataProp))
            {
                return Array.Empty<string>();
            }

            return dataProp.EnumerateArray()
                .Select(x => x.TryGetProperty("id", out var id) ? id.GetString() : null)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Cast<string>()
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Failed to list models for AI provider {ProviderId}", provider.Id);
            return Array.Empty<string>();
        }
    }

    public async Task<AiProductLookupResult> LookupAsync(
        AiProductLookupRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.OrderedStores.Count == 0)
        {
            return new AiProductLookupResult(false, Array.Empty<AiProductMatchCandidate>(), "No enabled stores configured for the selected country.");
        }

        if (request.Provider.ProviderKind == AiProviderKind.Simulated)
        {
            return BuildDeterministicSimulation(request);
        }

        try
        {
            if (request.Provider.ProviderKind == AiProviderKind.Gemini && _options.EnableGeminiGoogleSearch)
            {
                return await LookupGeminiOrchestratedAsync(request, cancellationToken);
            }

            var prompt = BuildMultiStorePrompt(request);
            string rawResponse;
            IReadOnlyList<GroundedWebSource> groundedSources = Array.Empty<GroundedWebSource>();

            if (request.Provider.ProviderKind == AiProviderKind.Gemini)
            {
                (rawResponse, groundedSources) = await CallGeminiAsync(request, prompt, cancellationToken);
            }
            else if (request.Provider.ProviderKind is AiProviderKind.OpenAi or AiProviderKind.OpenCode)
            {
                rawResponse = await CallOpenAiCompatibleAsync(request, prompt, cancellationToken);
            }
            else
            {
                throw new InvalidOperationException($"Unsupported AI provider kind {request.Provider.ProviderKind}");
            }

            var extractedJson = ExtractJsonObject(rawResponse);
            var parsed = ParseMultiStoreMatches(extractedJson, request, groundedSources);
            if (parsed.Count > 0)
            {
                return new AiProductLookupResult(true, parsed);
            }

            return new AiProductLookupResult(false, Array.Empty<AiProductMatchCandidate>(), "AI provider returned no matching store products.");
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Live AI lookup failed for provider {ProviderId} ({Kind})", request.Provider.Id, request.Provider.ProviderKind);
            if (_options.EnableSimulatorFallback)
            {
                return BuildDeterministicSimulation(request);
            }

            var message = ex is OperationCanceledException
                ? "AI provider request timed out while searching stores. Please try again."
                : $"AI provider lookup failed ({ex.Message}).";
            return new AiProductLookupResult(false, Array.Empty<AiProductMatchCandidate>(), message);
        }
    }

    private sealed class LookupMetricsCollector
    {
        private long _visionMs;
        private long _searchMs;
        private long _extractMs;
        private long _verifyMs;
        private int _promptTokens;
        private int _thoughtTokens;
        private int _outputTokens;
        private int _groundedChunks;
        private int _storesSearched;
        private int _livePriceVerified;
        private readonly ConcurrentQueue<string> _queries = new();

        public int ImageBytesSent { get; set; }

        public void AddVisionMs(long ms) => Interlocked.Add(ref _visionMs, ms);
        public void AddSearchMs(long ms) => Interlocked.Add(ref _searchMs, ms);
        public void AddExtractMs(long ms) => Interlocked.Add(ref _extractMs, ms);
        public void AddVerifyMs(long ms) => Interlocked.Add(ref _verifyMs, ms);
        public void AddTokens(GeminiTokenUsage usage)
        {
            Interlocked.Add(ref _promptTokens, usage.PromptTokens);
            Interlocked.Add(ref _thoughtTokens, usage.ThoughtTokens);
            Interlocked.Add(ref _outputTokens, usage.OutputTokens);
        }

        public void AddGroundedChunks(int count) => Interlocked.Add(ref _groundedChunks, count);
        public void IncrementStoresSearched() => Interlocked.Increment(ref _storesSearched);
        public void IncrementLivePriceVerified() => Interlocked.Increment(ref _livePriceVerified);
        public void AddQueries(IEnumerable<string> queries)
        {
            foreach (var q in queries)
            {
                _queries.Enqueue(q);
            }
        }

        public AiLookupDiagnostics Build(string mode, string model, long totalMs)
        {
            var queryList = _queries.ToArray();
            return new AiLookupDiagnostics(
                PipelineMode: mode,
                ModelName: model,
                VisionMs: Interlocked.Read(ref _visionMs),
                SearchMs: Interlocked.Read(ref _searchMs),
                ExtractMs: Interlocked.Read(ref _extractMs),
                VerifyMs: Interlocked.Read(ref _verifyMs),
                TotalMs: totalMs,
                PromptTokens: Volatile.Read(ref _promptTokens),
                ThoughtTokens: Volatile.Read(ref _thoughtTokens),
                OutputTokens: Volatile.Read(ref _outputTokens),
                SearchQueriesCount: queryList.Length,
                GroundedChunksCount: Volatile.Read(ref _groundedChunks),
                StoresSearchedCount: Volatile.Read(ref _storesSearched),
                LivePriceVerifiedCount: Volatile.Read(ref _livePriceVerified),
                ImageBytesSent: ImageBytesSent,
                SearchQueries: queryList);
        }
    }

    private sealed record GeminiTokenUsage(int PromptTokens, int ThoughtTokens, int OutputTokens);

    private sealed record LiveVerificationResult(bool IsValid, LiveProductPageMetadata? Metadata);

    private async Task<AiProductLookupResult> LookupGeminiOrchestratedAsync(
        AiProductLookupRequest request,
        CancellationToken cancellationToken)
    {
        var totalSw = Stopwatch.StartNew();
        var metrics = new LookupMetricsCollector();
        var mode = _options.PipelineMode;

        // Preprocess image once for modern pipelines (V2-V8); keep raw bytes for V0/V1 baseline parity
        var effectiveRequest = request;
        if (mode is not (AiLookupPipelineMode.LegacyTwoStepSequential or AiLookupPipelineMode.TwoStepTunedThinking)
            && request.PhotoBytes is { Length: > 0 }
            && _options.MaxImageDimensionPx > 0)
        {
            var (preparedBytes, preparedType) = AiImagePreprocessor.PrepareForAi(
                request.PhotoBytes,
                request.PhotoContentType,
                _options.MaxImageDimensionPx,
                _options.ImageJpegQuality);
            effectiveRequest = request with
            {
                PhotoBytes = preparedBytes,
                PhotoContentType = preparedType,
            };
        }

        metrics.ImageBytesSent = effectiveRequest.PhotoBytes?.Length ?? 0;

        AiProductLookupResult result = mode switch
        {
            AiLookupPipelineMode.LegacyTwoStepSequential =>
                await LookupGeminiLegacyOrTunedTwoStepAsync(effectiveRequest, legacyThinkingMatch: true, metrics, cancellationToken),
            AiLookupPipelineMode.TwoStepTunedThinking =>
                await LookupGeminiLegacyOrTunedTwoStepAsync(effectiveRequest, legacyThinkingMatch: false, metrics, cancellationToken),
            AiLookupPipelineMode.SingleCallStructured =>
                await LookupGeminiSingleCallPerStoreAsync(effectiveRequest, metrics, cancellationToken),
            AiLookupPipelineMode.VisionSpecParallelStores =>
                await LookupGeminiVisionSpecParallelAsync(effectiveRequest, metrics, cancellationToken),
            AiLookupPipelineMode.SingleMultiStoreCall =>
                await LookupGeminiSingleMultiStoreAsync(effectiveRequest, metrics, cancellationToken),
            _ => await LookupGeminiVisionSpecParallelAsync(effectiveRequest, metrics, cancellationToken),
        };

        totalSw.Stop();
        var diag = metrics.Build(mode.ToString(), request.Provider.ModelName, totalSw.ElapsedMilliseconds);
        _logger.LogInformation(
            "AI lookup [{Mode}] model={Model} success={Success} matches={Matches} totalMs={TotalMs} (vision={VisionMs} search={SearchMs} extract={ExtractMs} verify={VerifyMs}) tokens=(in={In},thought={Thought},out={Out}) queries={Queries} chunks={Chunks} livePriceVerified={LivePrice} imgBytes={ImgBytes}",
            diag.PipelineMode,
            diag.ModelName,
            result.Success,
            result.Matches.Count,
            diag.TotalMs,
            diag.VisionMs,
            diag.SearchMs,
            diag.ExtractMs,
            diag.VerifyMs,
            diag.PromptTokens,
            diag.ThoughtTokens,
            diag.OutputTokens,
            diag.SearchQueriesCount,
            diag.GroundedChunksCount,
            diag.LivePriceVerifiedCount,
            diag.ImageBytesSent);

        return result with { Diagnostics = diag };
    }

    private async Task<AiProductLookupResult> LookupGeminiLegacyOrTunedTwoStepAsync(
        AiProductLookupRequest request,
        bool legacyThinkingMatch,
        LookupMetricsCollector metrics,
        CancellationToken cancellationToken)
    {
        var orderedStores = request.OrderedStores
            .OrderBy(s => s.LookupPriority)
            .ThenBy(s => s.Name)
            .ToList();

        var verifiedPool = new List<AiProductMatchCandidate>();
        StoreLookupTarget? primaryStoreMatched = null;

        foreach (var store in orderedStores)
        {
            metrics.IncrementStoresSearched();
            string researchText;
            IReadOnlyList<GroundedWebSource> groundedSources;
            IReadOnlyList<string> searchQueries;
            try
            {
                var sw = Stopwatch.StartNew();
                var researchPrompt = BuildSingleStoreResearchPrompt(request, store);
                var searchRes = await CallGeminiGroundedSearchAsync(
                    request,
                    researchPrompt,
                    systemInstruction: null,
                    includePhoto: true,
                    responseSchema: null,
                    temperature: 0.2,
                    legacyThinkingMatch: legacyThinkingMatch,
                    useUrlContext: false,
                    cancellationToken);
                sw.Stop();
                metrics.AddSearchMs(sw.ElapsedMilliseconds);
                metrics.AddTokens(searchRes.Usage);
                metrics.AddQueries(searchRes.SearchQueries);
                metrics.AddGroundedChunks(searchRes.GroundedSources.Count);

                (researchText, groundedSources, searchQueries) = (searchRes.Text, searchRes.GroundedSources, searchRes.SearchQueries);
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(
                    "Priority #{Priority} store {StoreName} timed out during Gemini search; moving to next priority store",
                    store.LookupPriority,
                    store.Name);
                continue;
            }

            var storeDomain = GetRegistrableDomain(store.BaseUrl);
            var storeGrounded = FilterStoreGroundedSources(groundedSources, storeDomain, store.Name);
            var inlineStoreUrls = ExtractUrlsFromText(researchText)
                .Where(u => IsValidProductPageUrl(u) && IsSameStoreBrand(u, storeDomain, store.Name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            LogStep1Summary(store, searchQueries, groundedSources.Count, storeGrounded, inlineStoreUrls, researchText);

            if (string.IsNullOrWhiteSpace(researchText) || (storeGrounded.Count == 0 && inlineStoreUrls.Count == 0))
            {
                continue;
            }

            var allowedUrlPool = storeGrounded
                .Select(g => g.Url)
                .Concat(inlineStoreUrls)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(12)
                .ToList();

            var extractSw = Stopwatch.StartNew();
            var extractionPrompt = BuildStructuredExtractionPrompt(request, store, researchText, allowedUrlPool);
            var (structuredJson, extractUsage) = await CallGeminiStructuredJsonAsync(
                request,
                extractionPrompt,
                systemInstruction: null,
                responseSchema: null,
                legacyThinkingMatch: legacyThinkingMatch,
                cancellationToken);
            extractSw.Stop();
            metrics.AddExtractMs(extractSw.ElapsedMilliseconds);
            metrics.AddTokens(extractUsage);

            var extractedJson = ExtractJsonObject(structuredJson);
            var rawItems = DeserializeMatchItems(extractedJson);

            var verifySw = Stopwatch.StartNew();
            var storeVerified = await VerifyAndBindStoreMatchesAsync(
                rawItems,
                store,
                request.ItemName,
                storeGrounded,
                enableLivePriceExtraction: _options.EnableLivePriceVerification && !legacyThinkingMatch,
                metrics,
                cancellationToken);
            verifySw.Stop();
            metrics.AddVerifyMs(verifySw.ElapsedMilliseconds);

            if (storeVerified.Count > 0)
            {
                primaryStoreMatched ??= store;
                verifiedPool.AddRange(storeVerified);

                if (primaryStoreMatched is not null && verifiedPool.Count >= 3)
                {
                    break;
                }
            }
        }

        if (verifiedPool.Count == 0)
        {
            return new AiProductLookupResult(
                false,
                Array.Empty<AiProductMatchCandidate>(),
                "No verified live product pages were found across any configured stores.");
        }

        var selected = SelectFinalMatches(verifiedPool, request.SecondaryStrategy);
        return new AiProductLookupResult(true, selected);
    }

    private async Task<AiProductLookupResult> LookupGeminiSingleCallPerStoreAsync(
        AiProductLookupRequest request,
        LookupMetricsCollector metrics,
        CancellationToken cancellationToken)
    {
        var orderedStores = request.OrderedStores
            .OrderBy(s => s.LookupPriority)
            .ThenBy(s => s.Name)
            .ToList();

        var verifiedPool = new List<AiProductMatchCandidate>();
        StoreLookupTarget? primaryStoreMatched = null;

        foreach (var store in orderedStores)
        {
            var storeVerified = await SearchSingleStoreOptimizedAsync(
                request,
                store,
                spec: null,
                includePhoto: true,
                metrics,
                cancellationToken);

            if (storeVerified.Count > 0)
            {
                primaryStoreMatched ??= store;
                verifiedPool.AddRange(storeVerified);

                // Only short-circuit if we have a primary store AND enough genuinely matching options for the requested strategy
                var desiredCount = request.SecondaryStrategy == SecondaryMatchStrategy.Both ? 3 : 2;
                if (primaryStoreMatched is not null
                    && verifiedPool.Count >= desiredCount
                    && verifiedPool.All(m => m.ConfidenceScore >= 0.80m))
                {
                    break;
                }
            }
        }

        if (verifiedPool.Count == 0)
        {
            return new AiProductLookupResult(
                false,
                Array.Empty<AiProductMatchCandidate>(),
                "No verified live product pages were found across any configured stores.");
        }

        var selected = SelectFinalMatches(verifiedPool, request.SecondaryStrategy);
        return new AiProductLookupResult(true, selected);
    }

    private async Task<AiProductLookupResult> LookupGeminiVisionSpecParallelAsync(
        AiProductLookupRequest request,
        LookupMetricsCollector metrics,
        CancellationToken cancellationToken)
    {
        var orderedStores = request.OrderedStores
            .OrderBy(s => s.LookupPriority)
            .ThenBy(s => s.Name)
            .ToList();

        // Stage 0: Extract canonical ItemSpecification ONCE (fast, minimal thinking, no search)
        ItemSpecification? spec = null;
        try
        {
            var visionSw = Stopwatch.StartNew();
            var (extractedSpec, visionUsage) = await ExtractItemSpecificationAsync(request, cancellationToken);
            visionSw.Stop();
            metrics.AddVisionMs(visionSw.ElapsedMilliseconds);
            metrics.AddTokens(visionUsage);
            spec = extractedSpec;

            if (spec is not null)
            {
                _logger.LogInformation(
                    "Stage0 ItemSpec ({Ms}ms): local=\"{Local}\" | formFactor=\"{FormFactor}\" | specs=[{Specs}] | disqualifiers=[{Disq}] | queries=[{Queries}]",
                    visionSw.ElapsedMilliseconds,
                    spec.CanonicalNameLocal,
                    spec.RequiredFormFactor,
                    string.Join(", ", spec.CriticalSpecs),
                    string.Join("; ", spec.DisqualifyingSubstitutes),
                    string.Join(" | ", spec.StoreSearchQueries));
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Stage0 ItemSpecification extraction failed; falling back to direct store prompts");
        }

        // Stage 1: Parallel text-only grounded searches across top-N priority stores (bounded concurrency)
        var batchSize = Math.Clamp(_options.MaxParallelStores, 1, 5);
        var verifiedPool = new List<AiProductMatchCandidate>();
        var textOnlyRequest = request with { PhotoBytes = null, PhotoContentType = null };

        for (var offset = 0; offset < orderedStores.Count; offset += batchSize)
        {
            var batch = orderedStores.Skip(offset).Take(batchSize).ToList();
            var batchTasks = batch.Select(store => SearchSingleStoreOptimizedAsync(
                spec is not null ? textOnlyRequest : request,
                store,
                spec,
                includePhoto: spec is null,
                metrics,
                cancellationToken));

            var batchResults = await Task.WhenAll(batchTasks);
            foreach (var storeMatches in batchResults)
            {
                verifiedPool.AddRange(storeMatches);
            }

            if (verifiedPool.Count > 0)
            {
                break;
            }
        }

        if (verifiedPool.Count == 0)
        {
            return new AiProductLookupResult(
                false,
                Array.Empty<AiProductMatchCandidate>(),
                "No verified live product pages were found across any configured stores.");
        }

        var selected = SelectFinalMatches(verifiedPool, request.SecondaryStrategy);
        return new AiProductLookupResult(true, selected);
    }

    private async Task<AiProductLookupResult> LookupGeminiSingleMultiStoreAsync(
        AiProductLookupRequest request,
        LookupMetricsCollector metrics,
        CancellationToken cancellationToken)
    {
        var orderedStores = request.OrderedStores
            .OrderBy(s => s.LookupPriority)
            .ThenBy(s => s.Name)
            .Take(Math.Clamp(_options.MaxParallelStores, 1, 5))
            .ToList();

        foreach (var _ in orderedStores)
        {
            metrics.IncrementStoresSearched();
        }

        var countryName = ResolveCountryName(request.CountryCode);
        var prompt = AiLookupPrompts.BuildMultiStoreGroundedPrompt(
            request,
            orderedStores,
            countryName,
            spec: null,
            GetRegistrableDomain);
        var systemInstruction = AiLookupPrompts.BuildStoreSearchSystemInstruction();
        var schema = AiLookupPrompts.BuildStoreMatchesSchema(requireStoreConfigId: true);

        var searchSw = Stopwatch.StartNew();
        var searchRes = await CallGeminiGroundedSearchAsync(
            request,
            prompt,
            systemInstruction,
            includePhoto: true,
            responseSchema: schema,
            temperature: 0.0,
            legacyThinkingMatch: false,
            useUrlContext: _options.EnableGeminiUrlContext,
            cancellationToken);
        searchSw.Stop();
        metrics.AddSearchMs(searchSw.ElapsedMilliseconds);
        metrics.AddTokens(searchRes.Usage);
        metrics.AddQueries(searchRes.SearchQueries);
        metrics.AddGroundedChunks(searchRes.GroundedSources.Count);

        var rawItems = DeserializeMatchItems(ExtractJsonObject(searchRes.Text));
        var storeById = orderedStores.ToDictionary(s => s.StoreConfigId);

        var verifySw = Stopwatch.StartNew();
        var verifiedPool = new List<AiProductMatchCandidate>();
        foreach (var group in rawItems.GroupBy(i => i.StoreConfigId))
        {
            var store = storeById.TryGetValue(group.Key, out var matchedStore)
                ? matchedStore
                : orderedStores.FirstOrDefault(s =>
                      group.Any(i => !string.IsNullOrWhiteSpace(i.ProductUrl)
                                     && IsSameStoreBrand(i.ProductUrl!, GetRegistrableDomain(s.BaseUrl), s.Name)))
                  ?? orderedStores[0];

            var storeDomain = GetRegistrableDomain(store.BaseUrl);
            var storeGrounded = FilterStoreGroundedSources(searchRes.GroundedSources, storeDomain, store.Name);
            var verified = await VerifyAndBindStoreMatchesAsync(
                group.ToList(),
                store,
                request.ItemName,
                storeGrounded,
                enableLivePriceExtraction: _options.EnableLivePriceVerification,
                metrics,
                cancellationToken);
            verifiedPool.AddRange(verified);
        }

        verifySw.Stop();
        metrics.AddVerifyMs(verifySw.ElapsedMilliseconds);

        if (verifiedPool.Count == 0)
        {
            return new AiProductLookupResult(
                false,
                Array.Empty<AiProductMatchCandidate>(),
                "No verified live product pages were found across any configured stores.");
        }

        return new AiProductLookupResult(true, SelectFinalMatches(verifiedPool, request.SecondaryStrategy));
    }

    private async Task<List<AiProductMatchCandidate>> SearchSingleStoreOptimizedAsync(
        AiProductLookupRequest request,
        StoreLookupTarget store,
        ItemSpecification? spec,
        bool includePhoto,
        LookupMetricsCollector metrics,
        CancellationToken cancellationToken)
    {
        metrics.IncrementStoresSearched();
        var storeDomain = GetRegistrableDomain(store.BaseUrl);
        var countryName = ResolveCountryName(request.CountryCode);
        var systemInstruction = AiLookupPrompts.BuildStoreSearchSystemInstruction();

        IReadOnlyList<AiMatchJsonItem> rawItems = Array.Empty<AiMatchJsonItem>();
        List<GroundedWebSource> storeGrounded;

        if (!_options.ForceTwoStepExtraction)
        {
            // Attempt 1-call grounded structured output (eliminates Step 2 round-trip completely)
            try
            {
                var sw = Stopwatch.StartNew();
                var structuredPrompt = AiLookupPrompts.BuildSingleStoreStructuredPrompt(
                    request,
                    store,
                    storeDomain,
                    countryName,
                    spec);
                var searchRes = await CallGeminiGroundedSearchAsync(
                    request,
                    structuredPrompt,
                    systemInstruction,
                    includePhoto,
                    responseSchema: AiLookupPrompts.BuildStoreMatchesSchema(requireStoreConfigId: false),
                    temperature: 0.0,
                    legacyThinkingMatch: false,
                    useUrlContext: _options.EnableGeminiUrlContext,
                    cancellationToken);
                sw.Stop();
                metrics.AddSearchMs(sw.ElapsedMilliseconds);
                metrics.AddTokens(searchRes.Usage);
                metrics.AddQueries(searchRes.SearchQueries);
                metrics.AddGroundedChunks(searchRes.GroundedSources.Count);

                // Zero-query safety retry: if the model skipped google_search completely (0 queries & 0 grounded chunks),
            // retry once with a short broadened site:{domain} query so transient non-search abstentions don't drop recall.
            if (searchRes.SearchQueries.Count == 0 && searchRes.GroundedSources.Count == 0)
            {
                var shortQuery = spec?.StoreSearchQueries.FirstOrDefault()
                                 ?? spec?.CanonicalNameLocal
                                 ?? request.ItemName;
                var retryPrompt = $"""
                    Use Google Search right now with query: site:{storeDomain} {shortQuery}
                    Find 0 to 3 functionally equivalent products on {storeDomain} ({store.Name}, {countryName}) for "{spec?.CanonicalNameLocal ?? request.ItemName}" (form factor: {spec?.RequiredFormFactor ?? request.ItemName}).
                    Do NOT return wrong categories ({(spec is not null ? string.Join("; ", spec.DisqualifyingSubstitutes) : "accessories")}).
                    If truly none exist on {storeDomain} after searching, reply: NONE_FOUND.
                    Otherwise output one line per product:
                    MATCH: <exact product title> || SKU: <code or N/A> || PRICE: <number> || CURRENCY: USD || PACK: 1 || CATEGORY: <PrimaryPriority|Cheapest|BestQuality> || CONF: <0.50-0.99> || URL: <exact product page url on {storeDomain} or NONE> || REASON: <brief match>
                    """;

                var retrySw = Stopwatch.StartNew();
                searchRes = await CallGeminiGroundedSearchAsync(
                    request,
                    retryPrompt,
                    systemInstruction,
                    includePhoto: false,
                    responseSchema: null,
                    temperature: 0.1,
                    legacyThinkingMatch: false,
                    useUrlContext: _options.EnableGeminiUrlContext,
                    cancellationToken);
                retrySw.Stop();
                metrics.AddSearchMs(retrySw.ElapsedMilliseconds);
                metrics.AddTokens(searchRes.Usage);
                metrics.AddQueries(searchRes.SearchQueries);
                metrics.AddGroundedChunks(searchRes.GroundedSources.Count);
            }

            storeGrounded = FilterStoreGroundedSources(searchRes.GroundedSources, storeDomain, store.Name);
                var inlineUrls = ExtractUrlsFromText(searchRes.Text)
                    .Where(u => IsValidProductPageUrl(u) && IsSameStoreBrand(u, storeDomain, store.Name))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                LogStep1Summary(store, searchRes.SearchQueries, searchRes.GroundedSources.Count, storeGrounded, inlineUrls, searchRes.Text);

                rawItems = DeserializeMatchItems(ExtractJsonObject(searchRes.Text));

                // If single-call succeeded cleanly (either returned valid items or explicitly returned {"matches": []} with 0 grounded items)
                if (rawItems.Count > 0 || (storeGrounded.Count == 0 && inlineUrls.Count == 0))
                {
                    var verifySw = Stopwatch.StartNew();
                    var verified = await VerifyAndBindStoreMatchesAsync(
                        rawItems,
                        store,
                        spec?.CanonicalNameLocal ?? request.ItemName,
                        storeGrounded,
                        enableLivePriceExtraction: _options.EnableLivePriceVerification,
                        metrics,
                        cancellationToken);
                    verifySw.Stop();
                    metrics.AddVerifyMs(verifySw.ElapsedMilliseconds);
                    return verified;
                }

                // If grounded chunks existed but JSON had 0 items, either the store genuinely had no form-factor match
                // (model abstained cleanly!) OR JSON failed to parse. If text was valid JSON {"matches":[]}, respect abstention!
                if (IsExplicitEmptyMatchesJson(searchRes.Text))
                {
                    return new List<AiProductMatchCandidate>();
                }
            }
            catch (HttpRequestException ex) when (ex.Message.Contains("response_mime_type", StringComparison.OrdinalIgnoreCase)
                                                  || ex.Message.Contains("response_schema", StringComparison.OrdinalIgnoreCase)
                                                  || ex.Message.Contains("Tool use with", StringComparison.OrdinalIgnoreCase)
                                                  || ex.Message.Contains("controlled generation", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogInformation(
                    "Model {Model} rejected combined google_search + responseSchema; falling back to concise 2-step extraction for {Store}",
                    request.Provider.ModelName,
                    store.Name);
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning("Priority #{Priority} store {StoreName} timed out during single-call Gemini search", store.LookupPriority, store.Name);
                return new List<AiProductMatchCandidate>();
            }
        }

        // Concise 2-step fallback (also explicitly exercised by V5)
        try
        {
            var sw = Stopwatch.StartNew();
            var researchPrompt = AiLookupPrompts.BuildSingleStoreConciseResearchPrompt(
                request,
                store,
                storeDomain,
                countryName,
                spec);
            var searchRes = await CallGeminiGroundedSearchAsync(
                request,
                researchPrompt,
                systemInstruction,
                includePhoto,
                responseSchema: null,
                temperature: 0.1,
                legacyThinkingMatch: false,
                useUrlContext: _options.EnableGeminiUrlContext,
                cancellationToken);
            sw.Stop();
            metrics.AddSearchMs(sw.ElapsedMilliseconds);
            metrics.AddTokens(searchRes.Usage);
            metrics.AddQueries(searchRes.SearchQueries);
            metrics.AddGroundedChunks(searchRes.GroundedSources.Count);

            // Zero-query safety retry: if the model skipped google_search completely (0 queries & 0 grounded chunks),
            // retry once with a short broadened site:{domain} query so transient non-search abstentions don't drop recall.
            if (searchRes.SearchQueries.Count == 0 && searchRes.GroundedSources.Count == 0)
            {
                var shortQuery = spec?.StoreSearchQueries.FirstOrDefault()
                                 ?? spec?.CanonicalNameLocal
                                 ?? request.ItemName;
                var retryPrompt = $"""
                    Use Google Search right now with query: site:{storeDomain} {shortQuery}
                    Find 0 to 3 functionally equivalent products on {storeDomain} ({store.Name}, {countryName}) for "{spec?.CanonicalNameLocal ?? request.ItemName}" (form factor: {spec?.RequiredFormFactor ?? request.ItemName}).
                    Do NOT return wrong categories ({(spec is not null ? string.Join("; ", spec.DisqualifyingSubstitutes) : "accessories")}).
                    If truly none exist on {storeDomain} after searching, reply: NONE_FOUND.
                    Otherwise output one line per product:
                    MATCH: <exact product title> || SKU: <code or N/A> || PRICE: <number> || CURRENCY: USD || PACK: 1 || CATEGORY: <PrimaryPriority|Cheapest|BestQuality> || CONF: <0.50-0.99> || URL: <exact product page url on {storeDomain} or NONE> || REASON: <brief match>
                    """;

                var retrySw = Stopwatch.StartNew();
                searchRes = await CallGeminiGroundedSearchAsync(
                    request,
                    retryPrompt,
                    systemInstruction,
                    includePhoto: false,
                    responseSchema: null,
                    temperature: 0.1,
                    legacyThinkingMatch: false,
                    useUrlContext: _options.EnableGeminiUrlContext,
                    cancellationToken);
                retrySw.Stop();
                metrics.AddSearchMs(retrySw.ElapsedMilliseconds);
                metrics.AddTokens(searchRes.Usage);
                metrics.AddQueries(searchRes.SearchQueries);
                metrics.AddGroundedChunks(searchRes.GroundedSources.Count);
            }

            storeGrounded = FilterStoreGroundedSources(searchRes.GroundedSources, storeDomain, store.Name);
            var inlineUrls = ExtractUrlsFromText(searchRes.Text)
                .Where(u => IsValidProductPageUrl(u) && IsSameStoreBrand(u, storeDomain, store.Name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            LogStep1Summary(store, searchRes.SearchQueries, searchRes.GroundedSources.Count, storeGrounded, inlineUrls, searchRes.Text);

            if (string.IsNullOrWhiteSpace(searchRes.Text)
                || searchRes.Text.Contains("NONE_FOUND", StringComparison.OrdinalIgnoreCase)
                || (storeGrounded.Count == 0 && inlineUrls.Count == 0))
            {
                return new List<AiProductMatchCandidate>();
            }

            var allowedUrlPool = storeGrounded
                .Select(g => g.Url)
                .Concat(inlineUrls)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(12)
                .ToList();

            // Zero-LLM fast path: parse pipe-delimited MATCH: lines deterministically (0 ms, 0 extra tokens)
            // while retaining 100% of Google Search groundingMetadata.groundingChunks!
            if (_options.EnableCompactLineParser)
            {
                var compactParsed = AiLookupPrompts.TryParseCompactMatchLines(searchRes.Text);
                if (compactParsed.Count > 0)
                {
                    rawItems = compactParsed.Select(c => new AiMatchJsonItem
                    {
                        StoreConfigId = store.StoreConfigId,
                        ProductTitle = c.ProductTitle,
                        ProductSku = c.ProductSku,
                        ProductUrl = c.ProductUrl,
                        Price = c.Price,
                        CurrencyCode = c.CurrencyCode,
                        PackQuantity = c.PackQuantity,
                        FormFactorMatches = true,
                        MatchCategory = c.MatchCategory,
                        ConfidenceScore = c.ConfidenceScore,
                        AiReasoning = c.AiReasoning,
                    }).ToList();
                }
            }

            if (rawItems.Count == 0)
            {
                var extractSw = Stopwatch.StartNew();
                var extractionPrompt = AiLookupPrompts.BuildStrictExtractionPrompt(request, store, searchRes.Text, allowedUrlPool, spec);
                var extractRequest = string.IsNullOrWhiteSpace(_options.ExtractionModelOverride)
                    ? request
                    : request with { Provider = request.Provider with { ModelName = _options.ExtractionModelOverride.Trim() } };

                var (structuredJson, extractUsage) = await CallGeminiStructuredJsonAsync(
                    extractRequest,
                    extractionPrompt,
                    systemInstruction: "You are a strict JSON extractor. Follow the schema and anti-drift rules exactly.",
                    responseSchema: AiLookupPrompts.BuildStoreMatchesSchema(requireStoreConfigId: false),
                    legacyThinkingMatch: false,
                    cancellationToken);
                extractSw.Stop();
                metrics.AddExtractMs(extractSw.ElapsedMilliseconds);
                metrics.AddTokens(extractUsage);

                rawItems = DeserializeMatchItems(ExtractJsonObject(structuredJson));
            }

            var verifySw = Stopwatch.StartNew();
            var verified = await VerifyAndBindStoreMatchesAsync(
                rawItems,
                store,
                spec?.CanonicalNameLocal ?? request.ItemName,
                storeGrounded,
                enableLivePriceExtraction: _options.EnableLivePriceVerification,
                metrics,
                cancellationToken);
            verifySw.Stop();
            metrics.AddVerifyMs(verifySw.ElapsedMilliseconds);
            return verified;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Priority #{Priority} store {StoreName} timed out during 2-step Gemini search", store.LookupPriority, store.Name);
            return new List<AiProductMatchCandidate>();
        }
    }

    private async Task<(ItemSpecification? Spec, GeminiTokenUsage Usage)> ExtractItemSpecificationAsync(
        AiProductLookupRequest request,
        CancellationToken cancellationToken)
    {
        var countryName = ResolveCountryName(request.CountryCode);
        var systemInstruction = AiLookupPrompts.BuildVisionSpecSystemInstruction(request.CountryCode, countryName);
        var userPrompt = AiLookupPrompts.BuildVisionSpecUserPrompt(request, countryName);

        using var client = _httpClientFactory.CreateClient("AiProviders");
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.HttpTimeoutSeconds, 10, 120));

        var baseUrl = (request.Provider.BaseUrl ?? "https://generativelanguage.googleapis.com").TrimEnd('/');
        var url = $"{baseUrl}/v1beta/models/{Uri.EscapeDataString(request.Provider.ModelName)}:generateContent";

        var parts = new List<object> { new { text = userPrompt } };
        if (request.PhotoBytes is { Length: > 0 } && !string.IsNullOrWhiteSpace(request.PhotoContentType))
        {
            parts.Add(new
            {
                inline_data = new
                {
                    mime_type = request.PhotoContentType,
                    data = Convert.ToBase64String(request.PhotoBytes),
                },
            });
        }

        var generationConfig = BuildGeminiGenerationConfig(
            request.Provider.ModelName,
            temperature: 0.0,
            jsonMode: true,
            minimalThinking: true,
            legacyThinkingMatch: false,
            responseSchema: AiLookupPrompts.BuildItemSpecificationSchema(),
            maxOutputTokens: 768);

        var (statusCode, rawBody) = await SendGeminiWithThinkingFallbackAsync(
            client,
            url,
            request.Provider.ApiKey,
            systemInstruction,
            parts,
            tools: null,
            generationConfig,
            fallbackConfig: new Dictionary<string, object>
            {
                ["temperature"] = 0.0,
                ["responseMimeType"] = "application/json",
                ["responseSchema"] = AiLookupPrompts.BuildItemSpecificationSchema(),
                ["maxOutputTokens"] = 768,
            },
            request.Provider.ModelName,
            cancellationToken);

        if ((int)statusCode < 200 || (int)statusCode >= 300)
        {
            var errMsg = ExtractProviderErrorMessage(rawBody);
            throw new HttpRequestException(errMsg is null ? $"Gemini HTTP {(int)statusCode}" : $"Gemini HTTP {(int)statusCode}: {errMsg}");
        }

        using var doc = JsonDocument.Parse(rawBody);
        var usage = ExtractTokenUsage(doc.RootElement);
        if (!doc.RootElement.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
        {
            return (null, usage);
        }

        var text = ExtractCandidateText(candidates[0]);
        var json = ExtractJsonObject(text);
        var spec = JsonSerializer.Deserialize<ItemSpecification>(json, JsonOptions);
        return (spec, usage);
    }

    private static List<GroundedWebSource> FilterStoreGroundedSources(
        IReadOnlyList<GroundedWebSource> groundedSources,
        string storeDomain,
        string storeName) =>
        groundedSources
            .Where(g => IsSameStoreBrand(g.Url, storeDomain, storeName)
                        || IsSameStoreBrand($"https://{g.Title.Trim()}", storeDomain, storeName)
                        || g.Title.Contains(storeDomain, StringComparison.OrdinalIgnoreCase)
                        || (storeName.Length >= 4 && g.Title.Contains(storeName, StringComparison.OrdinalIgnoreCase)))
            .ToList();

    private void LogStep1Summary(
        StoreLookupTarget store,
        IReadOnlyList<string> searchQueries,
        int totalGrounded,
        List<GroundedWebSource> storeGrounded,
        List<string> inlineStoreUrls,
        string researchText)
    {
        var preview = string.IsNullOrWhiteSpace(researchText)
            ? "(empty)"
            : researchText.ReplaceLineEndings(" ").Trim();
        if (preview.Length > 280)
        {
            preview = preview[..280] + "...";
        }

        _logger.LogInformation(
            "Priority #{Priority} store {StoreName}: queries=[{Queries}], totalGrounded={TotalGrounded}, storeGrounded={GroundedCount}, inlineUrls={InlineCount} [{Urls}] | text=\"{Preview}\"",
            store.LookupPriority,
            store.Name,
            string.Join(" | ", searchQueries.Take(4)),
            totalGrounded,
            storeGrounded.Count,
            inlineStoreUrls.Count,
            string.Join(" | ", storeGrounded.Take(5).Select(g => $"{g.Title}=>{g.Url}")),
            preview);
    }

    private static bool IsExplicitEmptyMatchesJson(string rawText)
    {
        var extracted = ExtractJsonObject(rawText);
        if (extracted == "{}")
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(extracted);
            return doc.RootElement.TryGetProperty("matches", out var m)
                   && m.ValueKind == JsonValueKind.Array
                   && m.GetArrayLength() == 0;
        }
        catch
        {
            return false;
        }
    }

    private async Task<List<AiProductMatchCandidate>> VerifyAndBindStoreMatchesAsync(
        IReadOnlyList<AiMatchJsonItem> rawItems,
        StoreLookupTarget store,
        string fallbackTitle,
        IReadOnlyList<GroundedWebSource> storeGrounded,
        bool enableLivePriceExtraction,
        LookupMetricsCollector metrics,
        CancellationToken cancellationToken)
    {
        // Filter out non-positive prices and items explicitly flagged as form-factor mismatches by the model
        var eligible = rawItems
            .Where(i => i.Price > 0 && i.FormFactorMatches != false)
            .Take(5)
            .ToList();

        if (eligible.Count == 0)
        {
            return new List<AiProductMatchCandidate>();
        }

        // Verify candidate URLs concurrently (deduplicating URLs afterward)
        var tasks = eligible.Select(async item =>
        {
            var title = string.IsNullOrWhiteSpace(item.ProductTitle) ? fallbackTitle : item.ProductTitle.Trim();
            var sku = string.IsNullOrWhiteSpace(item.ProductSku) ? "N/A" : item.ProductSku.Trim();
            var localUsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var (resolvedUrl, liveMeta) = await ResolveAndVerifyStoreUrlAsync(
                item.ProductUrl,
                store,
                title,
                sku,
                storeGrounded,
                localUsed,
                enableLivePriceExtraction,
                cancellationToken);

            if (resolvedUrl is null)
            {
                return null;
            }

            var finalPrice = Math.Round(item.Price, 2);
            var finalCurrency = string.IsNullOrWhiteSpace(item.CurrencyCode) ? "USD" : item.CurrencyCode.ToUpperInvariant();
            var finalSku = sku;
            var reasoning = string.IsNullOrWhiteSpace(item.AiReasoning)
                ? $"Verified product page on {store.Name}."
                : item.AiReasoning.Trim();

            if (liveMeta is not null)
            {
                if (liveMeta.Price.HasValue && liveMeta.Price.Value > 0)
                {
                    metrics.IncrementLivePriceVerified();
                    finalPrice = liveMeta.Price.Value;
                    if (!string.IsNullOrWhiteSpace(liveMeta.CurrencyCode))
                    {
                        finalCurrency = liveMeta.CurrencyCode;
                    }
                }

                if (finalSku == "N/A" && !string.IsNullOrWhiteSpace(liveMeta.Sku))
                {
                    finalSku = liveMeta.Sku;
                }

                if (liveMeta.IsInStock == false)
                {
                    reasoning = $"{reasoning} (Out of stock on store page)";
                }
            }

            if (item.PackQuantity is > 1 && !reasoning.Contains("pack", StringComparison.OrdinalIgnoreCase) && !reasoning.Contains("set", StringComparison.OrdinalIgnoreCase))
            {
                reasoning = $"{reasoning} (Pack of {item.PackQuantity.Value})";
            }

            return new AiProductMatchCandidate(
                StoreConfigId: store.StoreConfigId,
                StoreName: store.Name,
                StorePriority: store.LookupPriority,
                ProductTitle: title,
                ProductSku: finalSku,
                ProductUrl: resolvedUrl,
                Price: finalPrice,
                CurrencyCode: finalCurrency,
                MatchCategory: item.MatchCategory is "PrimaryPriority" or "Cheapest" or "BestQuality"
                    ? item.MatchCategory
                    : "PrimaryPriority",
                ConfidenceScore: Math.Clamp(item.ConfidenceScore <= 0 ? 0.85m : item.ConfidenceScore, 0.01m, 1.00m),
                AiReasoning: reasoning);
        });

        var resolvedCandidates = await Task.WhenAll(tasks);

        var verified = new List<AiProductMatchCandidate>();
        var usedUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in resolvedCandidates)
        {
            if (candidate is not null && usedUrls.Add(candidate.ProductUrl))
            {
                verified.Add(candidate);
            }
        }

        return verified;
    }

    private async Task<(string? Url, LiveProductPageMetadata? Metadata)> ResolveAndVerifyStoreUrlAsync(
        string? modelUrl,
        StoreLookupTarget store,
        string productTitle,
        string productSku,
        IReadOnlyList<GroundedWebSource> storeGrounded,
        HashSet<string> usedUrls,
        bool enableLivePriceExtraction,
        CancellationToken cancellationToken)
    {
        var storeDomain = GetRegistrableDomain(store.BaseUrl);
        var groundedSet = storeGrounded
            .Select(g => g.Url)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var skuId = ExtractNumericHint(productSku);

        // 1. If the model returned a valid product page URL on the same store domain whose ID does NOT conflict with the item's SKU, verify it live.
        if (IsValidProductPageUrl(modelUrl)
            && IsSameStoreBrand(modelUrl!, storeDomain, store.Name)
            && LooksLikeProductPage(modelUrl!)
            && !HasConflictingProductId(modelUrl!, productSku))
        {
            var trimmed = modelUrl!.Trim();
            var isGrounded = groundedSet.Contains(trimmed);
            var liveCheck = await VerifyLiveProductPageAsync(trimmed, isGrounded, enableLivePriceExtraction, cancellationToken);
            if (liveCheck.IsValid)
            {
                return (trimmed, liveCheck.Metadata);
            }
        }

        // 2. Bind to a Google-grounded product page on this store that actually matches THIS item.
        var productCandidates = storeGrounded
            .Where(g => !usedUrls.Contains(g.Url)
                        && (LooksLikeProductPage(g.Url) || IsGroundingRedirectUrl(g.Url))
                        && !HasConflictingProductId(g.Url, productSku))
            .Select(g => new
            {
                Source = g,
                SkuMatched = !string.IsNullOrWhiteSpace(skuId) && g.Url.Contains(skuId, StringComparison.OrdinalIgnoreCase),
                TitleOverlap = CountTitleTokenMatches(g.Url, productTitle),
                Score = ScoreProductPageUrl(g.Url, productTitle),
            })
            .Where(x => x.SkuMatched || x.TitleOverlap >= 2)
            .OrderByDescending(x => (x.SkuMatched ? 200 : 0) + (x.TitleOverlap * 15) + x.Score)
            .ToList();

        foreach (var candidate in productCandidates.Take(3))
        {
            if (IsGroundingRedirectUrl(candidate.Source.Url))
            {
                return (candidate.Source.Url, null);
            }

            var liveCheck = await VerifyLiveProductPageAsync(candidate.Source.Url, isGrounded: true, enableLivePriceExtraction, cancellationToken);
            if (liveCheck.IsValid)
            {
                return (candidate.Source.Url, liveCheck.Metadata);
            }
        }

        // 3. If the product has a known numeric SKU, test the store's canonical SKU URL live.
        if (!string.IsNullOrWhiteSpace(skuId))
        {
            var canonicalSkuUrl = BuildCanonicalSkuUrl(store.BaseUrl, skuId);
            if (canonicalSkuUrl is not null && !usedUrls.Contains(canonicalSkuUrl))
            {
                var liveCheck = await VerifyLiveProductPageAsync(canonicalSkuUrl, isGrounded: false, enableLivePriceExtraction, cancellationToken);
                if (liveCheck.IsValid)
                {
                    return (canonicalSkuUrl, liveCheck.Metadata);
                }
            }
        }

        // 4. Never attach another product's URL; fall back to the store's SKU search page ONLY if it resolves live (not 404).
        if (storeGrounded.Count > 0 && !string.IsNullOrWhiteSpace(skuId))
        {
            var skuSearchUrl = BuildStoreSearchUrl(store.BaseUrl, skuId);
            if (!usedUrls.Contains(skuSearchUrl))
            {
                var searchCheck = await VerifyLiveProductPageAsync(skuSearchUrl, isGrounded: false, extractLiveMetadata: false, cancellationToken);
                if (searchCheck.IsValid)
                {
                    return (skuSearchUrl, null);
                }
            }
        }

        return (null, null);
    }

    public static bool HasConflictingProductId(string candidateUrl, string? productSku)
    {
        var skuId = ExtractNumericHint(productSku);
        if (string.IsNullOrWhiteSpace(skuId))
        {
            return false;
        }

        if (!Uri.TryCreate(candidateUrl, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var urlId = ExtractUrlProductId(uri.AbsolutePath);
        if (string.IsNullOrWhiteSpace(urlId))
        {
            return false;
        }

        return !string.Equals(urlId, skuId, StringComparison.OrdinalIgnoreCase);
    }

    public static string? ExtractUrlProductId(string absolutePath)
    {
        if (string.IsNullOrWhiteSpace(absolutePath))
        {
            return null;
        }

        // Prefer dedicated product ID segments (/producto/427961/..., /producto/.../629006, /p/123456)
        // so technical specs like 3000k, 6500k, 1800w, or years in slugs never cause false conflicts.
        var dedicated = UrlProductIdRegex().Match(absolutePath);
        if (dedicated.Success)
        {
            return dedicated.Groups["id"].Value;
        }

        var trailing = TrailingPathIdRegex().Match(absolutePath);
        if (trailing.Success)
        {
            return trailing.Groups["id"].Value;
        }

        return null;
    }

    private static string? BuildCanonicalSkuUrl(string storeBaseUrl, string skuId)
    {
        var trimmed = storeBaseUrl.TrimEnd('/');
        if (trimmed.Contains("freundferreteria.com", StringComparison.OrdinalIgnoreCase))
        {
            return $"{trimmed}/producto/{Uri.EscapeDataString(skuId)}";
        }

        return null;
    }

    private static int CountTitleTokenMatches(string url, string productTitle)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return 0;
        }

        var path = uri.AbsolutePath.ToLowerInvariant();
        var stopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "para", "con", "sin", "del", "las", "los", "una", "uno", "tipo", "luz", "luces",
            "producto", "productos", "item", "with", "from", "and", "the",
        };

        var tokens = productTitle.ToLowerInvariant()
            .Normalize(NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .Aggregate(new StringBuilder(), (sb, c) => sb.Append(c))
            .ToString()
            .Split([' ', '-', '/', ',', '(', ')', '.'], StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 4 && !stopWords.Contains(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8);

        var hits = 0;
        foreach (var token in tokens)
        {
            if (path.Contains(token, StringComparison.Ordinal))
            {
                hits++;
            }
        }

        return hits;
    }

    private async Task<LiveVerificationResult> VerifyLiveProductPageAsync(
        string url,
        bool isGrounded,
        bool extractLiveMetadata,
        CancellationToken cancellationToken)
    {
        if (!IsValidProductPageUrl(url))
        {
            return new LiveVerificationResult(false, null);
        }

        try
        {
            using var client = _httpClientFactory.CreateClient("StoreVerifier");
            client.Timeout = TimeSpan.FromSeconds(5);

            var current = new Uri(url);
            for (var hop = 0; hop < 3; hop++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, current);
                req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
                using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                var status = (int)res.StatusCode;

                if (status is 404 or 410 || status >= 500)
                {
                    return new LiveVerificationResult(false, null);
                }

                if (status is >= 300 and < 400 && res.Headers.Location is { } location)
                {
                    var nextUri = location.IsAbsoluteUri ? location : new Uri(current, location);
                    if (IsDeadRedirectTarget(nextUri))
                    {
                        return new LiveVerificationResult(false, null);
                    }

                    current = nextUri;
                    continue;
                }

                if (status is 403 or 429)
                {
                    // Stores behind Cloudflare WAF return 403 to non-browser HTTP clients;
                    // allow ONLY if Google Search actually grounded this exact URL.
                    return new LiveVerificationResult(isGrounded, null);
                }

                if (status is >= 200 and < 300)
                {
                    var mediaType = res.Content.Headers.ContentType?.MediaType;
                    if (!string.IsNullOrWhiteSpace(mediaType)
                        && mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                    {
                        return new LiveVerificationResult(false, null);
                    }

                    LiveProductPageMetadata? metadata = null;
                    if (extractLiveMetadata
                        && (string.IsNullOrWhiteSpace(mediaType) || mediaType.Contains("html", StringComparison.OrdinalIgnoreCase)))
                    {
                        try
                        {
                            var html = await ReadBoundedHtmlAsync(res.Content, maxBytes: 131_072, cancellationToken);
                            metadata = LivePageMetadataExtractor.Extract(html);
                        }
                        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                        {
                            _logger.LogDebug(ex, "Could not parse live HTML metadata for {Url}", url);
                        }
                    }

                    return new LiveVerificationResult(true, metadata);
                }

                return new LiveVerificationResult(false, null);
            }

            return new LiveVerificationResult(false, null);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Live URL verification timed out for {Url}", url);
            return new LiveVerificationResult(isGrounded, null);
        }
    }

    private static async Task<string> ReadBoundedHtmlAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[Math.Min(maxBytes, 16_384)];
        using var mem = new MemoryStream();
        int read;
        while (mem.Length < maxBytes
               && (read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, maxBytes - mem.Length)), cancellationToken)) > 0)
        {
            mem.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(mem.ToArray());
    }

    public static bool IsDeadRedirectTarget(Uri uri)
    {
        var path = uri.AbsolutePath.TrimEnd('/').ToLowerInvariant();
        if (string.IsNullOrEmpty(path))
        {
            return true; // Redirected back to homepage
        }

        return DeadRedirectTokens.Any(tok => path.Contains(tok, StringComparison.Ordinal));
    }

    public static bool LooksLikeProductPage(string url)
    {
        if (!IsValidProductPageUrl(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var path = uri.AbsolutePath.Trim('/').ToLowerInvariant();
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return false;
        }

        // Reject known non-product sections (articles, promos, category collections, search pages)
        if (segments[0] is "ideas-y-soluciones" or "grupo-productos" or "blog" or "noticias" or "promociones"
            or "tiendas" or "sucursales" or "contacto" or "ayuda" or "politicas" or "terminos")
        {
            return false;
        }

        if (segments.Length == 1 && segments[0] is "productos" or "categoria" or "categorias" or "iluminacion" or "ferreteria" or "buscar" or "busqueda")
        {
            return false;
        }

        return path.Contains("/producto")
               || path.Contains("/product")
               || path.Contains("/p/")
               || path.EndsWith("/p", StringComparison.Ordinal)
               || path.Contains("/item/")
               || ProductIdRegex().IsMatch(path)
               || segments.Length >= 2;
    }

    public static IReadOnlyList<AiProductMatchCandidate> SelectFinalMatches(
        IReadOnlyList<AiProductMatchCandidate> verifiedPool,
        SecondaryMatchStrategy strategy)
    {
        // Deduplicate by both canonical (StoreConfigId, SKU) and ProductUrl so alternate URL paths
        // for the same SKU (e.g. /producto/slug/123456 vs /producto/123456) never appear twice.
        var distinctByUrl = verifiedPool
            .GroupBy(m => m.ProductUrl, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(x => x.StorePriority).ThenByDescending(x => x.ConfidenceScore).First())
            .ToList();

        var distinct = distinctByUrl
            .GroupBy(m =>
            {
                var sku = m.ProductSku?.Trim();
                return !string.IsNullOrWhiteSpace(sku) && !sku.Equals("N/A", StringComparison.OrdinalIgnoreCase)
                    ? $"{m.StoreConfigId:N}:{sku.ToUpperInvariant()}"
                    : m.ProductUrl.ToLowerInvariant();
            }, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(x => x.StorePriority).ThenByDescending(x => x.ConfidenceScore).First())
            .ToList();

        var primary = distinct
            .OrderBy(m => m.StorePriority)
            .ThenByDescending(m => m.ConfidenceScore)
            .First();

        var results = new List<AiProductMatchCandidate>
        {
            primary with { MatchCategory = "PrimaryPriority" },
        };

        var usedUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { primary.ProductUrl };

        if (strategy is SecondaryMatchStrategy.Cheapest or SecondaryMatchStrategy.Both)
        {
            var cheapest = distinct
                .Where(m => !usedUrls.Contains(m.ProductUrl) && m.Price <= primary.Price)
                .OrderBy(m => m.Price)
                .ThenBy(m => m.StorePriority)
                .FirstOrDefault();

            if (cheapest is not null)
            {
                usedUrls.Add(cheapest.ProductUrl);
                results.Add(cheapest with { MatchCategory = "Cheapest" });
            }
        }

        if (strategy is SecondaryMatchStrategy.BestQuality or SecondaryMatchStrategy.Both)
        {
            var bestQuality = distinct
                .Where(m => !usedUrls.Contains(m.ProductUrl)
                            && (string.Equals(m.MatchCategory, "BestQuality", StringComparison.OrdinalIgnoreCase)
                                || m.Price >= primary.Price))
                .OrderByDescending(m => string.Equals(m.MatchCategory, "BestQuality", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenByDescending(m => m.ConfidenceScore)
                .ThenByDescending(m => m.Price)
                .FirstOrDefault();

            if (bestQuality is not null)
            {
                usedUrls.Add(bestQuality.ProductUrl);
                results.Add(bestQuality with { MatchCategory = "BestQuality" });
            }
        }

        return results;
    }

    private sealed record GeminiGroundedSearchResponse(
        string Text,
        IReadOnlyList<GroundedWebSource> GroundedSources,
        IReadOnlyList<string> SearchQueries,
        GeminiTokenUsage Usage);

    private async Task<GeminiGroundedSearchResponse> CallGeminiGroundedSearchAsync(
        AiProductLookupRequest request,
        string prompt,
        string? systemInstruction,
        bool includePhoto,
        object? responseSchema,
        double temperature,
        bool legacyThinkingMatch,
        bool useUrlContext,
        CancellationToken cancellationToken)
    {
        using var client = _httpClientFactory.CreateClient("AiProviders");
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.HttpTimeoutSeconds, 10, 120));

        var baseUrl = (request.Provider.BaseUrl ?? "https://generativelanguage.googleapis.com").TrimEnd('/');
        var url = $"{baseUrl}/v1beta/models/{Uri.EscapeDataString(request.Provider.ModelName)}:generateContent";

        var parts = new List<object> { new { text = prompt } };
        if (includePhoto && request.PhotoBytes is { Length: > 0 } && !string.IsNullOrWhiteSpace(request.PhotoContentType))
        {
            parts.Add(new
            {
                inline_data = new
                {
                    mime_type = request.PhotoContentType,
                    data = Convert.ToBase64String(request.PhotoBytes),
                },
            });
        }

        var tools = new List<object> { new { google_search = new { } } };
        if (useUrlContext)
        {
            tools.Add(new { url_context = new { } });
        }

        var jsonMode = responseSchema is not null;
        var generationConfig = BuildGeminiGenerationConfig(
            request.Provider.ModelName,
            temperature: temperature,
            jsonMode: jsonMode,
            minimalThinking: false,
            legacyThinkingMatch: legacyThinkingMatch,
            responseSchema: responseSchema,
            maxOutputTokens: legacyThinkingMatch ? null : _options.MaxOutputTokens);

        var fallbackConfig = new Dictionary<string, object> { ["temperature"] = temperature };
        if (jsonMode)
        {
            fallbackConfig["responseMimeType"] = "application/json";
            if (responseSchema is not null)
            {
                fallbackConfig["responseSchema"] = responseSchema;
            }
        }

        if (!legacyThinkingMatch && _options.MaxOutputTokens > 0)
        {
            fallbackConfig["maxOutputTokens"] = _options.MaxOutputTokens;
        }

        var (statusCode, rawBody) = await SendGeminiWithThinkingFallbackAsync(
            client,
            url,
            request.Provider.ApiKey,
            systemInstruction,
            parts,
            tools,
            generationConfig,
            fallbackConfig,
            request.Provider.ModelName,
            cancellationToken);

        if ((int)statusCode < 200 || (int)statusCode >= 300)
        {
            var errMsg = ExtractProviderErrorMessage(rawBody);
            throw new HttpRequestException(errMsg is null ? $"Gemini HTTP {(int)statusCode}" : $"Gemini HTTP {(int)statusCode}: {errMsg}");
        }

        using var doc = JsonDocument.Parse(rawBody);
        var usage = ExtractTokenUsage(doc.RootElement);
        if (!doc.RootElement.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
        {
            return new GeminiGroundedSearchResponse(string.Empty, Array.Empty<GroundedWebSource>(), Array.Empty<string>(), usage);
        }

        var firstCandidate = candidates[0];
        var text = ExtractCandidateText(firstCandidate);
        var rawChunks = ExtractRawGroundingChunks(firstCandidate);
        var queries = ExtractWebSearchQueries(firstCandidate);
        var resolvedSources = await ResolveGroundingRedirectsAsync(rawChunks, cancellationToken);
        return new GeminiGroundedSearchResponse(text, resolvedSources, queries, usage);
    }

    private async Task<(string Text, GeminiTokenUsage Usage)> CallGeminiStructuredJsonAsync(
        AiProductLookupRequest request,
        string prompt,
        string? systemInstruction,
        object? responseSchema,
        bool legacyThinkingMatch,
        CancellationToken cancellationToken)
    {
        using var client = _httpClientFactory.CreateClient("AiProviders");
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.HttpTimeoutSeconds, 10, 120));

        var baseUrl = (request.Provider.BaseUrl ?? "https://generativelanguage.googleapis.com").TrimEnd('/');
        var url = $"{baseUrl}/v1beta/models/{Uri.EscapeDataString(request.Provider.ModelName)}:generateContent";

        var generationConfig = BuildGeminiGenerationConfig(
            request.Provider.ModelName,
            temperature: 0.0,
            jsonMode: true,
            minimalThinking: true,
            legacyThinkingMatch: legacyThinkingMatch,
            responseSchema: responseSchema,
            maxOutputTokens: legacyThinkingMatch ? null : _options.MaxOutputTokens);

        var fallbackConfig = new Dictionary<string, object>
        {
            ["responseMimeType"] = "application/json",
            ["temperature"] = 0.0,
        };
        if (responseSchema is not null)
        {
            fallbackConfig["responseSchema"] = responseSchema;
        }

        var (statusCode, rawBody) = await SendGeminiWithThinkingFallbackAsync(
            client,
            url,
            request.Provider.ApiKey,
            systemInstruction,
            parts: new List<object> { new { text = prompt } },
            tools: null,
            generationConfig,
            fallbackConfig,
            request.Provider.ModelName,
            cancellationToken);

        if ((int)statusCode < 200 || (int)statusCode >= 300)
        {
            var errMsg = ExtractProviderErrorMessage(rawBody);
            throw new HttpRequestException(errMsg is null ? $"Gemini HTTP {(int)statusCode}" : $"Gemini HTTP {(int)statusCode}: {errMsg}");
        }

        using var doc = JsonDocument.Parse(rawBody);
        var usage = ExtractTokenUsage(doc.RootElement);
        if (!doc.RootElement.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
        {
            return ("{}", usage);
        }

        return (ExtractCandidateText(candidates[0]), usage);
    }

    private async Task<(HttpStatusCode StatusCode, string RawBody)> SendGeminiWithThinkingFallbackAsync(
        HttpClient client,
        string url,
        string apiKey,
        string? systemInstruction,
        List<object> parts,
        List<object>? tools,
        Dictionary<string, object> generationConfig,
        Dictionary<string, object> fallbackConfig,
        string modelName,
        CancellationToken cancellationToken)
    {
        var payload = BuildGeminiRequestPayload(systemInstruction, parts, tools, generationConfig);
        var (statusCode, rawBody) = await SendGeminiRequestAsync(client, url, apiKey, payload, cancellationToken);

        if (statusCode == HttpStatusCode.BadRequest && rawBody.Contains("thinking", StringComparison.OrdinalIgnoreCase))
        {
            // Some models accept thinkingBudget instead of thinkingLevel (e.g. 2.5 series or custom aliases)
            if (generationConfig.TryGetValue("thinkingConfig", out var tc)
                && tc.ToString()!.Contains("thinkingLevel", StringComparison.OrdinalIgnoreCase))
            {
                var budgetConfig = new Dictionary<string, object>(fallbackConfig)
                {
                    ["thinkingConfig"] = new { thinkingBudget = MapLevelToBudget(_options.GeminiThinkingLevel) },
                };
                var budgetPayload = BuildGeminiRequestPayload(systemInstruction, parts, tools, budgetConfig);
                (statusCode, rawBody) = await SendGeminiRequestAsync(client, url, apiKey, budgetPayload, cancellationToken);
                if (statusCode != HttpStatusCode.BadRequest || !rawBody.Contains("thinking", StringComparison.OrdinalIgnoreCase))
                {
                    return (statusCode, rawBody);
                }
            }

            _logger.LogInformation("Model {Model} rejected thinkingConfig; retrying without thinkingConfig.", modelName);
            var cleanPayload = BuildGeminiRequestPayload(systemInstruction, parts, tools, fallbackConfig);
            (statusCode, rawBody) = await SendGeminiRequestAsync(client, url, apiKey, cleanPayload, cancellationToken);
        }

        return (statusCode, rawBody);
    }

    private static Dictionary<string, object> BuildGeminiRequestPayload(
        string? systemInstruction,
        List<object> parts,
        List<object>? tools,
        Dictionary<string, object> generationConfig)
    {
        var payload = new Dictionary<string, object>
        {
            ["contents"] = new[] { new { role = "user", parts } },
            ["generationConfig"] = generationConfig,
        };

        if (!string.IsNullOrWhiteSpace(systemInstruction))
        {
            payload["systemInstruction"] = new { parts = new[] { new { text = systemInstruction } } };
        }

        if (tools is { Count: > 0 })
        {
            payload["tools"] = tools;
        }

        return payload;
    }

    private static async Task<(HttpStatusCode StatusCode, string RawBody)> SendGeminiRequestAsync(
        HttpClient client,
        string url,
        string apiKey,
        object body,
        CancellationToken cancellationToken)
    {
        using var httpReq = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(body),
        };
        httpReq.Headers.Add("x-goog-api-key", apiKey);

        using var res = await client.SendAsync(httpReq, cancellationToken);
        var rawBody = await res.Content.ReadAsStringAsync(cancellationToken);
        return (res.StatusCode, rawBody);
    }

    private Dictionary<string, object> BuildGeminiGenerationConfig(
        string modelName,
        double temperature,
        bool jsonMode,
        bool minimalThinking,
        bool legacyThinkingMatch,
        object? responseSchema = null,
        int? maxOutputTokens = null)
    {
        var config = new Dictionary<string, object>
        {
            ["temperature"] = temperature,
        };

        if (jsonMode)
        {
            config["responseMimeType"] = "application/json";
            if (responseSchema is not null)
            {
                config["responseSchema"] = responseSchema;
            }
        }

        if (maxOutputTokens is > 0)
        {
            config["maxOutputTokens"] = maxOutputTokens.Value;
        }

        var lower = modelName.ToLowerInvariant();
        if (legacyThinkingMatch)
        {
            if (lower.Contains("gemini-3") || lower.Contains("gemini-4"))
            {
                config["thinkingConfig"] = new { thinkingLevel = "LOW" };
            }
            else if (lower.Contains("gemini-2.5"))
            {
                config["thinkingConfig"] = new { thinkingBudget = minimalThinking ? 0 : 1024 };
            }

            return config;
        }

        var desiredLevel = (minimalThinking ? _options.GeminiExtractThinkingLevel : _options.GeminiThinkingLevel)?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(desiredLevel))
        {
            return config;
        }

        if (lower.Contains("gemini-2.5"))
        {
            config["thinkingConfig"] = new { thinkingBudget = MapLevelToBudget(desiredLevel) };
        }
        else if (!lower.Contains("gemini-1.5") && !lower.Contains("gemini-2.0"))
        {
            // Applies cleanly to gemini-3*, gemini-4*, gemini-helium*, and future thinking models
            config["thinkingConfig"] = new { thinkingLevel = desiredLevel };
        }

        return config;
    }

    private static int MapLevelToBudget(string? level) => (level?.Trim().ToUpperInvariant()) switch
    {
        "MINIMAL" or "NONE" or "OFF" => 0,
        "LOW" => 512,
        "MEDIUM" => 1024,
        "HIGH" => 2048,
        _ => 512,
    };

    private static GeminiTokenUsage ExtractTokenUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usageMetadata", out var meta) || meta.ValueKind != JsonValueKind.Object)
        {
            return new GeminiTokenUsage(0, 0, 0);
        }

        var prompt = meta.TryGetProperty("promptTokenCount", out var p) && p.TryGetInt32(out var pv) ? pv : 0;
        var thoughts = meta.TryGetProperty("thoughtsTokenCount", out var t) && t.TryGetInt32(out var tv) ? tv : 0;
        var output = meta.TryGetProperty("candidatesTokenCount", out var c) && c.TryGetInt32(out var cv) ? cv : 0;
        return new GeminiTokenUsage(prompt, thoughts, output);
    }

    private static string ExtractCandidateText(JsonElement candidate)
    {
        if (!candidate.TryGetProperty("content", out var content)
            || !content.TryGetProperty("parts", out var contentParts)
            || contentParts.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        foreach (var part in contentParts.EnumerateArray())
        {
            if (part.TryGetProperty("thought", out var thoughtProp) && thoughtProp.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            if (part.TryGetProperty("text", out var textProp) && textProp.ValueKind == JsonValueKind.String)
            {
                sb.AppendLine(textProp.GetString());
            }
        }

        return sb.ToString();
    }

    private async Task<(string Text, IReadOnlyList<GroundedWebSource> GroundedSources)> CallGeminiAsync(
        AiProductLookupRequest request,
        string prompt,
        CancellationToken cancellationToken)
    {
        using var client = _httpClientFactory.CreateClient("AiProviders");
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.HttpTimeoutSeconds, 10, 120));

        var baseUrl = (request.Provider.BaseUrl ?? "https://generativelanguage.googleapis.com").TrimEnd('/');
        var url = $"{baseUrl}/v1beta/models/{Uri.EscapeDataString(request.Provider.ModelName)}:generateContent";

        var parts = new List<object> { new { text = prompt } };
        if (request.PhotoBytes is { Length: > 0 } && !string.IsNullOrWhiteSpace(request.PhotoContentType))
        {
            parts.Add(new
            {
                inline_data = new
                {
                    mime_type = request.PhotoContentType,
                    data = Convert.ToBase64String(request.PhotoBytes),
                },
            });
        }

        var (statusCode, rawBody) = await SendGeminiRequestAsync(
            client,
            url,
            request.Provider.ApiKey,
            new
            {
                contents = new[] { new { role = "user", parts } },
                generationConfig = new { responseMimeType = "application/json", temperature = 0.2 },
            },
            cancellationToken);

        if ((int)statusCode < 200 || (int)statusCode >= 300)
        {
            var errMsg = ExtractProviderErrorMessage(rawBody);
            throw new HttpRequestException(errMsg is null ? $"Gemini HTTP {(int)statusCode}" : $"Gemini HTTP {(int)statusCode}: {errMsg}");
        }

        using var doc = JsonDocument.Parse(rawBody);
        if (!doc.RootElement.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
        {
            return ("{}", Array.Empty<GroundedWebSource>());
        }

        var firstCandidate = candidates[0];
        var rawChunks = ExtractRawGroundingChunks(firstCandidate);
        var resolvedSources = await ResolveGroundingRedirectsAsync(rawChunks, cancellationToken);
        return (ExtractCandidateText(firstCandidate), resolvedSources);
    }

    private static List<GroundedWebSource> ExtractRawGroundingChunks(JsonElement candidate)
    {
        var list = new List<GroundedWebSource>();
        if (candidate.TryGetProperty("groundingMetadata", out var meta)
            && meta.TryGetProperty("groundingChunks", out var chunks)
            && chunks.ValueKind == JsonValueKind.Array)
        {
            foreach (var chunk in chunks.EnumerateArray())
            {
                if (!chunk.TryGetProperty("web", out var web))
                {
                    continue;
                }

                var uri = web.TryGetProperty("uri", out var u) ? u.GetString() : null;
                var title = web.TryGetProperty("title", out var t) ? t.GetString() ?? string.Empty : string.Empty;
                if (!string.IsNullOrWhiteSpace(uri))
                {
                    list.Add(new GroundedWebSource(uri, title));
                }
            }
        }

        if (candidate.TryGetProperty("urlContextMetadata", out var urlMeta)
            && urlMeta.TryGetProperty("urlMetadata", out var urlItems)
            && urlItems.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in urlItems.EnumerateArray())
            {
                var retrieved = item.TryGetProperty("retrievedUrl", out var u) ? u.GetString() : null;
                if (!string.IsNullOrWhiteSpace(retrieved))
                {
                    list.Add(new GroundedWebSource(retrieved, retrieved));
                }
            }
        }

        return list;
    }

    private static IReadOnlyList<string> ExtractWebSearchQueries(JsonElement candidate)
    {
        if (!candidate.TryGetProperty("groundingMetadata", out var meta)
            || !meta.TryGetProperty("webSearchQueries", out var queries)
            || queries.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        return queries.EnumerateArray()
            .Where(q => q.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(q.GetString()))
            .Select(q => q.GetString()!)
            .ToArray();
    }

    public static IReadOnlyList<string> ExtractUrlsFromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<string>();
        }

        return UrlInTextRegex().Matches(text)
            .Select(m => m.Value.TrimEnd('.', ',', ';', ')', ']', '"', '\''))
            .Where(u => Uri.TryCreate(u, UriKind.Absolute, out _))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private async Task<IReadOnlyList<GroundedWebSource>> ResolveGroundingRedirectsAsync(
        List<GroundedWebSource> rawChunks,
        CancellationToken cancellationToken)
    {
        if (rawChunks.Count == 0)
        {
            return Array.Empty<GroundedWebSource>();
        }

        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var redirectClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(6) };
        redirectClient.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");

        var tasks = rawChunks.Take(12).Select(async chunk =>
        {
            if (!Uri.TryCreate(chunk.Url, UriKind.Absolute, out var uri))
            {
                return chunk;
            }

            if (!IsGroundingRedirectUrl(chunk.Url))
            {
                return chunk;
            }

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                using var res = await redirectClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if ((int)res.StatusCode is >= 300 and < 400 && res.Headers.Location is { } loc)
                {
                    var resolved = loc.IsAbsoluteUri ? loc.ToString() : new Uri(uri, loc).ToString();
                    return new GroundedWebSource(resolved, chunk.Title);
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "Could not expand grounding redirect for {Title}", chunk.Title);
            }

            return chunk;
        });

        var resolvedList = await Task.WhenAll(tasks);
        return resolvedList
            .Where(s => IsValidProductPageUrl(s.Url) || IsGroundingRedirectUrl(s.Url))
            .DistinctBy(s => s.Url, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool IsGroundingRedirectUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url)
        && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Host.Contains("vertexaisearch.cloud.google.com", StringComparison.OrdinalIgnoreCase);

    private async Task<string> CallOpenAiCompatibleAsync(
        AiProductLookupRequest request,
        string prompt,
        CancellationToken cancellationToken)
    {
        using var client = _httpClientFactory.CreateClient("AiProviders");
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.HttpTimeoutSeconds, 10, 120));

        var baseUrl = (request.Provider.BaseUrl ?? "https://api.openai.com").TrimEnd('/');
        var url = $"{baseUrl}/v1/chat/completions";

        var contentParts = new List<object> { new { type = "text", text = prompt } };
        if (request.PhotoBytes is { Length: > 0 } && !string.IsNullOrWhiteSpace(request.PhotoContentType))
        {
            var dataUri = $"data:{request.PhotoContentType};base64,{Convert.ToBase64String(request.PhotoBytes)}";
            contentParts.Add(new { type = "image_url", image_url = new { url = dataUri } });
        }

        var body = new
        {
            model = request.Provider.ModelName,
            response_format = new { type = "json_object" },
            messages = new object[]
            {
                new { role = "system", content = "You are a procurement assistant. Return strict JSON matching the requested schema. Never put image URLs in productUrl." },
                new { role = "user", content = contentParts },
            },
        };

        using var httpReq = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(body),
        };
        httpReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", request.Provider.ApiKey);

        using var res = await client.SendAsync(httpReq, cancellationToken);
        res.EnsureSuccessStatusCode();

        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        return doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString() ?? "{}";
    }

    private static string? ExtractProviderErrorMessage(string rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            if (doc.RootElement.TryGetProperty("error", out var err)
                && err.TryGetProperty("message", out var msg)
                && msg.ValueKind == JsonValueKind.String)
            {
                var text = msg.GetString()?.Trim();
                return text is { Length: > 240 } ? text[..240] : text;
            }
        }
        catch
        {
            // Non-JSON error body
        }

        return null;
    }

    public static string ExtractJsonObject(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "{}";
        }

        var trimmed = raw.Trim();
        var start = trimmed.IndexOf('{');
        var end = trimmed.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            return trimmed[start..(end + 1)];
        }

        return "{}";
    }

    public static bool IsValidProductPageUrl(string? candidateUrl)
    {
        if (string.IsNullOrWhiteSpace(candidateUrl)
            || !Uri.TryCreate(candidateUrl.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return false;
        }

        if (uri.Host.Contains("vertexaisearch.cloud.google.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Contains("googleusercontent.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var path = uri.AbsolutePath.ToLowerInvariant();
        if (BlockedAssetExtensions.Any(ext => path.EndsWith(ext, StringComparison.Ordinal)))
        {
            return false;
        }

        if (BlockedAssetPathSegments.Any(seg => path.Contains(seg, StringComparison.Ordinal)))
        {
            return false;
        }

        return true;
    }

    public static string ResolveProductPageUrl(
        string? candidateUrl,
        StoreLookupTarget store,
        string productTitle,
        string? productSku,
        IReadOnlyList<GroundedWebSource> groundedSources)
    {
        if (IsValidProductPageUrl(candidateUrl))
        {
            return candidateUrl!.Trim();
        }

        var idHint = ExtractNumericHint(candidateUrl) ?? ExtractNumericHint(productSku);
        var storeDomainRoot = GetRegistrableDomain(store.BaseUrl);

        if (groundedSources.Count > 0)
        {
            var sameStore = groundedSources
                .Where(s => IsSameStoreBrand(s.Url, storeDomainRoot, store.Name))
                .ToList();

            var pool = sameStore.Count > 0 ? sameStore : groundedSources.ToList();

            if (!string.IsNullOrWhiteSpace(idHint))
            {
                var idMatch = pool.FirstOrDefault(s => s.Url.Contains(idHint, StringComparison.OrdinalIgnoreCase));
                if (idMatch is not null)
                {
                    return idMatch.Url;
                }
            }

            var productPage = pool
                .OrderByDescending(s => ScoreProductPageUrl(s.Url, productTitle))
                .FirstOrDefault();

            if (productPage is not null)
            {
                return productPage.Url;
            }
        }

        return BuildStoreSearchUrl(store.BaseUrl, productTitle);
    }

    private static int ScoreProductPageUrl(string url, string productTitle)
    {
        var lower = url.ToLowerInvariant();
        var score = 0;
        if (lower.Contains("/producto") || lower.Contains("/product") || lower.Contains("/p/") || lower.Contains("/item/"))
        {
            score += 20;
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            score += Math.Min(uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Length * 2, 10);
        }

        var tokens = productTitle.ToLowerInvariant()
            .Split([' ', '-', '/', ','], StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 4)
            .Take(6);
        foreach (var token in tokens)
        {
            if (lower.Contains(token, StringComparison.Ordinal))
            {
                score += 3;
            }
        }

        return score;
    }

    private static string BuildStoreSearchUrl(string storeBaseUrl, string productTitle)
    {
        var trimmed = storeBaseUrl.TrimEnd('/');
        var query = Uri.EscapeDataString(productTitle.Trim());
        var lower = trimmed.ToLowerInvariant();

        if (lower.Contains("vidri.com.sv") || lower.Contains("ferreteriavidri.com"))
        {
            return $"{trimmed}/busqueda?q={query}";
        }

        if (lower.Contains("epaenlinea.com"))
        {
            return $"{trimmed}/catalogsearch/result/?q={query}";
        }

        if (lower.Contains("homedepot.com"))
        {
            return $"{trimmed}/s/{query}";
        }

        if (lower.Contains("freundferreteria.com"))
        {
            return $"{trimmed}/Productos?buscar={query}";
        }

        return $"{trimmed}/?s={query}";
    }

    private static bool IsSameStoreBrand(string candidateUrl, string storeDomainRoot, string storeName)
    {
        var candidateRoot = GetRegistrableDomain(candidateUrl);
        if (!string.IsNullOrEmpty(storeDomainRoot)
            && string.Equals(candidateRoot, storeDomainRoot, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var cleanBrand = new string(storeName.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
        return cleanBrand.Length >= 4 && candidateRoot.Contains(cleanBrand, StringComparison.OrdinalIgnoreCase);
    }

    private static string GetRegistrableDomain(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return string.Empty;
        }

        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal))
        {
            host = host[4..];
        }

        return host;
    }

    private static string? ExtractNumericHint(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var match = ProductIdRegex().Match(value);
        return match.Success ? match.Value : null;
    }

    [GeneratedRegex(@"\d{4,10}")]
    private static partial Regex ProductIdRegex();

    [GeneratedRegex(@"/(?:producto|product|p|item)/(?<id>\d{4,10})(?:/|$|\.)", RegexOptions.IgnoreCase)]
    private static partial Regex UrlProductIdRegex();

    [GeneratedRegex(@"/(?<id>\d{4,10})(?:\.html?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingPathIdRegex();

    [GeneratedRegex(@"https?://[^\s<>""'\)\]]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlInTextRegex();

    private static string ResolveCountryName(string countryCode) =>
        countryCode.Trim().ToUpperInvariant() switch
        {
            "SV" => "El Salvador",
            "US" => "United States",
            "GT" => "Guatemala",
            "HN" => "Honduras",
            "NI" => "Nicaragua",
            "CR" => "Costa Rica",
            "PA" => "Panama",
            "MX" => "Mexico",
            _ => countryCode,
        };

    private static string BuildSingleStoreResearchPrompt(AiProductLookupRequest request, StoreLookupTarget store)
    {
        var domain = GetRegistrableDomain(store.BaseUrl);
        var countryName = ResolveCountryName(request.CountryCode);
        var descSuffix = string.IsNullOrWhiteSpace(request.Description)
            ? string.Empty
            : $" ({request.Description.Trim()})";

        return $"""
        Can you look for the prices of similar items to "{request.ItemName}"{descSuffix} shown in the attached image in {domain} ({store.Name}) from {countryName}?
        Please find up to 3 distinct matching options available on {domain}:
        - The closest/best match
        - The cheapest similar option
        - The best quality option

        For each matching product found on {domain}, provide:
        - Exact product name
        - Product SKU or code (if visible)
        - Current price in USD (and regular price if discounted)
        - Direct product page link on {domain}
        - Brief notes on why it matches

        If no matching products with prices are found on {domain}, simply say none were found.
        """;
    }

    private static string BuildStructuredExtractionPrompt(
        AiProductLookupRequest request,
        StoreLookupTarget store,
        string researchNotes,
        IReadOnlyList<string> verifiedUrls)
    {
        var urlLines = verifiedUrls.Count > 0
            ? string.Join("\n", verifiedUrls.Select((u, idx) => $"[{idx + 1}] {u}"))
            : "(none)";

        return $$"""
        Extract up to 3 distinct products for store "{{store.Name}}" (storeConfigId: "{{store.StoreConfigId}}") from the research notes below into strict JSON.

        Original requested item: {{request.ItemName}}

        RESEARCH NOTES:
        {{researchNotes}}

        GROUNDED STORE URLS (use ONLY URLs from this list — NEVER invent or modify URLs, and NEVER use image URLs like .jpg/.png):
        {{urlLines}}

        RULES:
        - Include only products that have a positive numeric USD price (> 0) mentioned in the research notes.
        - STRICT SKU-TO-URL INTEGRITY: Only assign a URL from GROUNDED STORE URLS if it is for that EXACT product (matching its product code/SKU or exact product name). If a product has a numeric SKU (e.g. 629006) and a URL contains a DIFFERENT numeric product ID (e.g. 603189), NEVER assign that URL — set "productUrl" to "" instead!
        - Never assign article/blog/collection URLs (like /ideas-y-soluciones/ or /grupo-productos/) as a productUrl.
        - If the research notes say no matching products with prices were found, return {"matches": []}.
        - Return valid JSON with this exact schema:
        {
          "matches": [
            {
              "storeConfigId": "{{store.StoreConfigId}}",
              "productTitle": "<exact product title>",
              "productSku": "<product code/SKU or N/A>",
              "productUrl": "<exact URL from GROUNDED STORE URLS or empty string>",
              "price": 12.95,
              "currencyCode": "USD",
              "matchCategory": "PrimaryPriority|Cheapest|BestQuality",
              "confidenceScore": 0.90,
              "aiReasoning": "<brief rationale>"
            }
          ]
        }
        """;
    }

    private static string BuildMultiStorePrompt(AiProductLookupRequest request)
    {
        var storesSummary = string.Join(
            "\n",
            request.OrderedStores.Select(s => $"- Priority {s.LookupPriority}: {s.Name} ({s.BaseUrl}) [StoreId={s.StoreConfigId}]"));

        return $$"""
        Identify the hardware/building item described below (and in the attached photo if present) across these stores in country '{{request.CountryCode}}' in priority order:
        {{storesSummary}}

        Item name: {{request.ItemName}}
        Description: {{request.Description ?? "N/A"}}
        Secondary match preference: {{request.SecondaryStrategy}}

        Return ONLY raw JSON:
        {
          "matches": [
            {
              "storeConfigId": "<guid from list>",
              "productTitle": "<matched product name>",
              "productSku": "<sku or N/A>",
              "productUrl": "<clickable HTML product page URL>",
              "price": 19.99,
              "currencyCode": "USD",
              "matchCategory": "PrimaryPriority|Cheapest|BestQuality",
              "confidenceScore": 0.92,
              "aiReasoning": "<brief rationale>"
            }
          ]
        }
        """;
    }

    private static IReadOnlyList<AiMatchJsonItem> DeserializeMatchItems(string rawJson)
    {
        try
        {
            var dto = JsonSerializer.Deserialize<AiLookupJsonResponse>(rawJson, JsonOptions);
            return dto?.Matches ?? (IReadOnlyList<AiMatchJsonItem>)Array.Empty<AiMatchJsonItem>();
        }
        catch
        {
            return Array.Empty<AiMatchJsonItem>();
        }
    }

    private static IReadOnlyList<AiProductMatchCandidate> ParseMultiStoreMatches(
        string rawJson,
        AiProductLookupRequest request,
        IReadOnlyList<GroundedWebSource> groundedSources)
    {
        var storeById = request.OrderedStores.ToDictionary(s => s.StoreConfigId);
        var items = DeserializeMatchItems(rawJson);
        if (items.Count == 0)
        {
            return Array.Empty<AiProductMatchCandidate>();
        }

        var results = new List<AiProductMatchCandidate>();
        foreach (var item in items)
        {
            if (!storeById.TryGetValue(item.StoreConfigId, out var store))
            {
                store = request.OrderedStores[0];
            }

            var title = string.IsNullOrWhiteSpace(item.ProductTitle) ? request.ItemName : item.ProductTitle.Trim();
            var sku = string.IsNullOrWhiteSpace(item.ProductSku) ? "N/A" : item.ProductSku.Trim();
            var safeUrl = ResolveProductPageUrl(item.ProductUrl, store, title, sku, groundedSources);

            results.Add(new AiProductMatchCandidate(
                StoreConfigId: store.StoreConfigId,
                StoreName: store.Name,
                StorePriority: store.LookupPriority,
                ProductTitle: title,
                ProductSku: sku,
                ProductUrl: safeUrl,
                Price: item.Price <= 0 ? 1.00m : Math.Round(item.Price, 2),
                CurrencyCode: string.IsNullOrWhiteSpace(item.CurrencyCode) ? "USD" : item.CurrencyCode.ToUpperInvariant(),
                MatchCategory: item.MatchCategory is "PrimaryPriority" or "Cheapest" or "BestQuality"
                    ? item.MatchCategory
                    : "PrimaryPriority",
                ConfidenceScore: Math.Clamp(item.ConfidenceScore, 0.01m, 1.00m),
                AiReasoning: item.AiReasoning ?? "Matched via AI provider."));
        }

        return results;
    }

    private static AiProductLookupResult BuildDeterministicSimulation(AiProductLookupRequest request)
    {
        var ordered = request.OrderedStores.OrderBy(s => s.LookupPriority).ThenBy(s => s.Name).ToList();
        var slug = new string(request.ItemName.ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        if (string.IsNullOrWhiteSpace(slug))
        {
            slug = "item";
        }

        var hashSeed = Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(request.ItemName)) % 75;
        var basePrice = 15.00m + hashSeed;

        var primaryStore = ordered[0];
        var primaryBaseUrl = primaryStore.BaseUrl.TrimEnd('/');
        var matches = new List<AiProductMatchCandidate>
        {
            new(
                StoreConfigId: primaryStore.StoreConfigId,
                StoreName: primaryStore.Name,
                StorePriority: primaryStore.LookupPriority,
                ProductTitle: $"{request.ItemName} — Standard Contractor Grade",
                ProductSku: $"SKU-{primaryStore.LookupPriority:D2}-{hashSeed + 100}",
                ProductUrl: $"{primaryBaseUrl}/product/{slug}",
                Price: Math.Round(basePrice, 2),
                CurrencyCode: "USD",
                MatchCategory: "PrimaryPriority",
                ConfidenceScore: 0.94m,
                AiReasoning: $"First match found in priority #{primaryStore.LookupPriority} store '{primaryStore.Name}' ({request.CountryCode})."),
        };

        var secondaryStore = ordered.Count > 1 ? ordered[1] : primaryStore;
        var secondaryBaseUrl = secondaryStore.BaseUrl.TrimEnd('/');

        if (request.SecondaryStrategy is SecondaryMatchStrategy.Cheapest or SecondaryMatchStrategy.Both)
        {
            matches.Add(new AiProductMatchCandidate(
                StoreConfigId: secondaryStore.StoreConfigId,
                StoreName: secondaryStore.Name,
                StorePriority: secondaryStore.LookupPriority,
                ProductTitle: $"{request.ItemName} — Value Edition",
                ProductSku: $"SKU-CH-{hashSeed + 200}",
                ProductUrl: $"{secondaryBaseUrl}/product/{slug}-value",
                Price: Math.Round(basePrice * 0.85m, 2),
                CurrencyCode: "USD",
                MatchCategory: "Cheapest",
                ConfidenceScore: 0.89m,
                AiReasoning: $"Lowest price alternative found across configured stores in '{secondaryStore.Name}'."));
        }

        if (request.SecondaryStrategy is SecondaryMatchStrategy.BestQuality or SecondaryMatchStrategy.Both)
        {
            var qualityStore = ordered.Count > 2 ? ordered[2] : secondaryStore;
            var qualityBaseUrl = qualityStore.BaseUrl.TrimEnd('/');
            matches.Add(new AiProductMatchCandidate(
                StoreConfigId: qualityStore.StoreConfigId,
                StoreName: qualityStore.Name,
                StorePriority: qualityStore.LookupPriority,
                ProductTitle: $"{request.ItemName} — Heavy-Duty Pro Series",
                ProductSku: $"SKU-PRO-{hashSeed + 300}",
                ProductUrl: $"{qualityBaseUrl}/product/{slug}-pro",
                Price: Math.Round(basePrice * 1.25m, 2),
                CurrencyCode: "USD",
                MatchCategory: "BestQuality",
                ConfidenceScore: 0.96m,
                AiReasoning: $"Highest-rated quality alternative identified in '{qualityStore.Name}'."));
        }

        return new AiProductLookupResult(true, matches);
    }

    private sealed class AiLookupJsonResponse
    {
        public List<AiMatchJsonItem>? Matches { get; set; }
    }

    private sealed class AiMatchJsonItem
    {
        public Guid StoreConfigId { get; set; }
        public string? ProductTitle { get; set; }
        public string? ProductSku { get; set; }
        public string? ProductUrl { get; set; }
        public decimal Price { get; set; }
        public string? CurrencyCode { get; set; }
        public int? PackQuantity { get; set; }
        public bool? FormFactorMatches { get; set; }
        public string? MatchCategory { get; set; }
        public decimal ConfidenceScore { get; set; }
        public string? AiReasoning { get; set; }
    }
}
