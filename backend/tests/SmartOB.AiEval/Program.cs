using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using SmartOB.Infrastructure.Integrations;
using SmartOB.Infrastructure.Security;
using SmartOB.Infrastructure.Storage;
using SmartOB.SharedKernel.Integrations;

namespace SmartOB.AiEval;

public static class Program
{
    private static readonly Guid FreundId = Guid.Parse("11111111-1111-1111-1111-111111111101");
    private static readonly Guid VidriId = Guid.Parse("11111111-1111-1111-1111-111111111102");
    private static readonly Guid EpaId = Guid.Parse("11111111-1111-1111-1111-111111111103");
    private static readonly Guid HomeDepotId = Guid.Parse("11111111-1111-1111-1111-111111111104");

    private static readonly StoreLookupTarget[] SvStores =
    [
        new(FreundId, "Freund", "https://www.freundferreteria.com", "SV", 1, true, true),
        new(VidriId, "Vidrí", "https://www.vidri.com.sv", "SV", 2, false, false),
        new(EpaId, "EPA El Salvador", "https://sv.epaenlinea.com", "SV", 3, false, false),
    ];

    private static readonly StoreLookupTarget[] UsStores =
    [
        new(HomeDepotId, "The Home Depot", "https://www.homedepot.com", "US", 1, false, false),
    ];

    public static async Task<int> Main(string[] args)
    {
        var argMap = ParseArgs(args);
        var variantNames = (argMap.GetValueOrDefault("variants") ?? "V0,V1,V2,V3,V4,V5,V6,V8")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var caseIds = (argMap.GetValueOrDefault("cases") ?? "TC-02,TC-03,TC-05,TC-06,TC-12")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var runsPerCell = int.TryParse(argMap.GetValueOrDefault("runs"), out var r) && r > 0 ? r : 1;
        var modelListArg = argMap.GetValueOrDefault("models") ?? argMap.GetValueOrDefault("model");
        var listModelsOnly = argMap.ContainsKey("list-models");
        var outDir = argMap.GetValueOrDefault("out") ?? Path.Combine(AppContext.BaseDirectory, "eval-output");
        var useLocalDb = argMap.ContainsKey("use-local-db");

        Directory.CreateDirectory(outDir);

        var (baseProvider, localPhoto) = await ResolveProviderAndPhotoAsync(useLocalDb, modelOverride: null);
        if (baseProvider is null)
        {
            Console.Error.WriteLine("ERROR: Provide SMARTOB_EVAL_GEMINI_API_KEY env var or pass --use-local-db.");
            return 1;
        }

        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddHttpClient("AiProviders");
        services.AddHttpClient("StoreVerifier")
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
            });
        await using var sp = services.BuildServiceProvider();
        var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
        var logger = sp.GetRequiredService<ILogger<AiProductLookupRouter>>();

        if (listModelsOnly)
        {
            var healthRouter = new AiProductLookupRouter(httpFactory, Options.Create(new AiIntegrationOptions()), logger);
            var available = await healthRouter.ListModelsAsync(baseProvider);
            Console.WriteLine($"Available Gemini models ({available.Count}):");
            foreach (var m in available)
            {
                Console.WriteLine($"  - {m}");
            }

            return 0;
        }

        var modelsToRun = string.IsNullOrWhiteSpace(modelListArg)
            ? [baseProvider.ModelName]
            : modelListArg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Console.WriteLine($"SmartOB AI Eval Harness | Models={string.Join(",", modelsToRun)} | Variants={string.Join(",", variantNames)} | Cases={string.Join(",", caseIds)} | Runs={runsPerCell} | PhotoLoaded={localPhoto is not null} ({localPhoto?.Length ?? 0} bytes)");

        var allCases = BuildGoldenCases(localPhoto, ResolveFixturesDir())
            .Where(c => caseIds.Contains(c.Id))
            .ToList();
        var baseVariants = BuildVariants()
            .Where(v => variantNames.Contains(v.Id, StringComparer.OrdinalIgnoreCase))
            .ToList();

        var runVariants = new List<(VariantSpec Variant, ActiveAiProviderSnapshot Provider, string RunKey)>();
        foreach (var modelName in modelsToRun)
        {
            var modelProvider = baseProvider with { ModelName = modelName };
            foreach (var v in baseVariants)
            {
                var runKey = modelsToRun.Length > 1 ? $"{v.Id}@{modelName}" : v.Id;
                var label = modelsToRun.Length > 1 ? $"[{modelName}] {v.Label}" : v.Label;
                var variantProvider = modelProvider with { MaxParallelStores = v.Options.MaxParallelStores };
                runVariants.Add((v with { Id = runKey, Label = label }, variantProvider, runKey));
            }
        }

        var records = new List<EvalRunRecord>();

        foreach (var (variant, provider, _) in runVariants)
        {
            Console.WriteLine($"\n=== Variant {variant.Id}: {variant.Label} ===");
            var router = new AiProductLookupRouter(httpFactory, Options.Create(variant.Options), logger);

            foreach (var testCase in allCases)
            {
                for (var runIdx = 1; runIdx <= runsPerCell; runIdx++)
                {
                    Console.Write($"  [{variant.Id}] {testCase.Id} (run {runIdx}/{runsPerCell}) ... ");
                    var sw = Stopwatch.StartNew();
                    AiProductLookupResult result;
                    try
                    {
                        var req = new AiProductLookupRequest(
                            Provider: provider,
                            ItemName: testCase.ItemName,
                            Description: testCase.Description,
                            CountryCode: testCase.CountryCode,
                            PhotoBytes: testCase.PhotoBytes,
                            PhotoContentType: testCase.PhotoContentType,
                            OrderedStores: testCase.Stores,
                            SecondaryStrategy: testCase.Strategy);

                        result = await router.LookupAsync(req);
                    }
                    catch (Exception ex)
                    {
                        sw.Stop();
                        result = new AiProductLookupResult(false, Array.Empty<AiProductMatchCandidate>(), ex.Message);
                    }

                    sw.Stop();

                    var matchScores = new List<MatchEvalDetail>();
                    foreach (var m in result.Matches)
                    {
                        var (livePrice, httpStatus) = await SpotCheckLivePriceAsync(httpFactory, m.ProductUrl);
                        var isDirectProductUrl = AiProductLookupRouter.LooksLikeProductPage(m.ProductUrl)
                                                 && !m.ProductUrl.Contains("buscar=", StringComparison.OrdinalIgnoreCase)
                                                 && !m.ProductUrl.Contains("busqueda?q=", StringComparison.OrdinalIgnoreCase);
                        var formFactorOk = EvaluateFormFactor(testCase, m);
                        var priceDeltaPct = livePrice.HasValue && livePrice.Value > 0
                            ? Math.Round(Math.Abs(m.Price - livePrice.Value) / livePrice.Value * 100m, 2)
                            : (decimal?)null;
                        var priceAccurate = priceDeltaPct.HasValue ? priceDeltaPct.Value <= 2.0m : (bool?)null;

                        matchScores.Add(new MatchEvalDetail(
                            m.StoreName,
                            m.StorePriority,
                            m.MatchCategory,
                            m.ProductTitle,
                            m.ProductSku,
                            m.ProductUrl,
                            m.Price,
                            livePrice,
                            priceDeltaPct,
                            priceAccurate,
                            httpStatus,
                            isDirectProductUrl,
                            formFactorOk,
                            m.ConfidenceScore,
                            m.AiReasoning));
                    }

                    var runRecord = BuildRunRecord(variant.Id, testCase, runIdx, result, sw.ElapsedMilliseconds, matchScores);
                    records.Add(runRecord);

                    Console.WriteLine(
                        $"{runRecord.TotalMs}ms | matches={runRecord.MatchCount} | ffPrec={runRecord.FormFactorPrecisionPct:F0}% | urlOk={runRecord.DirectUrlValidityPct:F0}% | priceAcc={FormatNullablePct(runRecord.PriceAccuracyPct)} | tokens=(in={runRecord.PromptTokens},th={runRecord.ThoughtTokens},out={runRecord.OutputTokens})");
                }
            }
        }

        var jsonPath = Path.Combine(outDir, "results.json");
        var mdPath = Path.Combine(outDir, "scorecard.md");
        await File.WriteAllTextAsync(jsonPath, JsonSerializer.Serialize(records, new JsonSerializerOptions { WriteIndented = true }));

        var markdown = BuildMarkdownScorecard(
            string.Join(", ", modelsToRun),
            runVariants.Select(x => x.Variant).ToList(),
            allCases,
            records,
            runsPerCell);
        await File.WriteAllTextAsync(mdPath, markdown);

        Console.WriteLine($"\nSaved results to:\n  - {jsonPath}\n  - {mdPath}");
        return 0;
    }

    private static async Task<(ActiveAiProviderSnapshot? Provider, byte[]? BugBulbPhoto)> ResolveProviderAndPhotoAsync(
        bool useLocalDb,
        string? modelOverride)
    {
        var envKey = Environment.GetEnvironmentVariable("SMARTOB_EVAL_GEMINI_API_KEY");
        var envModel = modelOverride ?? Environment.GetEnvironmentVariable("SMARTOB_EVAL_GEMINI_MODEL") ?? "gemini-helium";

        if (!useLocalDb && !string.IsNullOrWhiteSpace(envKey))
        {
            return (new ActiveAiProviderSnapshot(Guid.NewGuid(), "Env Gemini", AiProviderKind.Gemini, null, envModel, envKey), null);
        }

        // Load from local dev Postgres (port 5433) + dev FieldEncryptionKey + LocalStack photo (port 4567)
        var connStr = Environment.GetEnvironmentVariable("SMARTOB_EVAL_DB")
                      ?? "Host=localhost;Port=5433;Database=smartob;Username=smartob;Password=smartob_local_pwd";
        var encKey = Environment.GetEnvironmentVariable("SMARTOB_EVAL_ENC_KEY")
                     ?? "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";
        var s3Url = Environment.GetEnvironmentVariable("SMARTOB_EVAL_S3_URL") ?? "http://localhost:4567";

        var encryption = new EncryptionService(Options.Create(new SecurityOptions { FieldEncryptionKey = encKey }));
        ActiveAiProviderSnapshot? provider = null;
        byte[]? photoBytes = null;

        await using var conn = new NpgsqlConnection(connStr);
        await conn.OpenAsync();

        await using (var cmd = new NpgsqlCommand(
            """
            SELECT "Id", "Name", "BaseUrl", "ModelName", "ApiKey"
            FROM ai_provider_configs
            WHERE NOT "IsDeleted" AND "ProviderKind" = 'Gemini'
            ORDER BY "IsActive" DESC, "CreatedAt" DESC
            LIMIT 1
            """,
            conn))
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            if (await reader.ReadAsync())
            {
                var rawEncryptedKey = reader.GetString(4);
                var plainKey = encryption.Decrypt(rawEncryptedKey);
                var model = !string.IsNullOrWhiteSpace(modelOverride) ? modelOverride : reader.GetString(3);
                provider = new ActiveAiProviderSnapshot(
                    reader.GetGuid(0),
                    reader.GetString(1),
                    AiProviderKind.Gemini,
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    model,
                    plainKey);
            }
        }

        // Load the real bug-zapper bulb photo from LocalStack if present
        string? photoKey = null;
        await using (var cmd = new NpgsqlCommand(
            """
            SELECT "PhotoStorageKey"
            FROM order_items
            WHERE NOT "IsDeleted" AND "PhotoStorageKey" IS NOT NULL
            ORDER BY "CreatedAt" DESC
            LIMIT 1
            """,
            conn))
        {
            photoKey = (await cmd.ExecuteScalarAsync()) as string;
        }

        if (!string.IsNullOrWhiteSpace(photoKey))
        {
            try
            {
                var storage = new S3FileStorage(Options.Create(new FileStorageOptions
                {
                    ServiceUrl = s3Url,
                    Bucket = "smartob-uploads",
                    Region = "us-east-1",
                    AccessKey = "test",
                    SecretKey = "test",
                    ForcePathStyle = true,
                }));
                await using var cipherStream = await storage.GetAsync(photoKey);
                using var mem = new MemoryStream();
                await cipherStream.CopyToAsync(mem);
                photoBytes = encryption.DecryptBytes(mem.ToArray());
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Warning: could not load LocalStack photo ({ex.Message}); TC-03 will run text-only.");
            }
        }

        return (provider, photoBytes);
    }

    private static List<VariantSpec> BuildVariants() =>
    [
        new("V0", "Baseline (Legacy 2-step, raw photo, buggy thinking match)", new AiIntegrationOptions
        {
            PipelineMode = AiLookupPipelineMode.LegacyTwoStepSequential,
            EnableGeminiGoogleSearch = true,
            EnableLivePriceVerification = false,
            MaxImageDimensionPx = 0,
            HttpTimeoutSeconds = 60,
        }),
        new("V1", "Legacy 2-step + Fixed thinkingConfig (LOW/MINIMAL)", new AiIntegrationOptions
        {
            PipelineMode = AiLookupPipelineMode.TwoStepTunedThinking,
            GeminiThinkingLevel = "LOW",
            GeminiExtractThinkingLevel = "MINIMAL",
            EnableGeminiGoogleSearch = true,
            EnableLivePriceVerification = false,
            MaxImageDimensionPx = 0,
            HttpTimeoutSeconds = 60,
        }),
        new("V2", "Single-Call responseSchema + systemInstruction + 1024px (LOW)", new AiIntegrationOptions
        {
            PipelineMode = AiLookupPipelineMode.SingleCallStructured,
            GeminiThinkingLevel = "LOW",
            GeminiExtractThinkingLevel = "MINIMAL",
            MaxImageDimensionPx = 1024,
            ImageJpegQuality = 80,
            EnableGeminiGoogleSearch = true,
            EnableLivePriceVerification = false,
            HttpTimeoutSeconds = 60,
        }),
        new("V3", "Single-Call responseSchema + 1024px (MINIMAL thinking)", new AiIntegrationOptions
        {
            PipelineMode = AiLookupPipelineMode.SingleCallStructured,
            GeminiThinkingLevel = "MINIMAL",
            GeminiExtractThinkingLevel = "MINIMAL",
            MaxImageDimensionPx = 1024,
            ImageJpegQuality = 80,
            EnableGeminiGoogleSearch = true,
            EnableLivePriceVerification = false,
            HttpTimeoutSeconds = 60,
        }),
        new("V4", "Vision-First Spec -> Parallel Text Stores (LOW, 1-step)", new AiIntegrationOptions
        {
            PipelineMode = AiLookupPipelineMode.VisionSpecParallelStores,
            GeminiThinkingLevel = "LOW",
            GeminiExtractThinkingLevel = "MINIMAL",
            MaxImageDimensionPx = 1024,
            ImageJpegQuality = 80,
            MaxParallelStores = 3,
            EnableGeminiGoogleSearch = true,
            EnableLivePriceVerification = false,
            HttpTimeoutSeconds = 60,
        }),
        new("V5", "Vision-First Spec -> Parallel Plain-Text Search + Fast MINIMAL JSON Extract + Live Price", new AiIntegrationOptions
        {
            PipelineMode = AiLookupPipelineMode.VisionSpecParallelStores,
            GeminiThinkingLevel = "LOW",
            GeminiExtractThinkingLevel = "MINIMAL",
            ForceTwoStepExtraction = true,
            EnableCompactLineParser = false,
            MaxImageDimensionPx = 1024,
            ImageJpegQuality = 80,
            MaxParallelStores = 3,
            EnableGeminiGoogleSearch = true,
            EnableLivePriceVerification = true,
            HttpTimeoutSeconds = 60,
        }),
        new("V6", "Vision-First Spec -> Parallel 1-Step responseSchema + Live Price Verify", new AiIntegrationOptions
        {
            PipelineMode = AiLookupPipelineMode.VisionSpecParallelStores,
            GeminiThinkingLevel = "LOW",
            GeminiExtractThinkingLevel = "MINIMAL",
            MaxImageDimensionPx = 1024,
            ImageJpegQuality = 80,
            MaxParallelStores = 3,
            EnableGeminiGoogleSearch = true,
            EnableLivePriceVerification = true,
            HttpTimeoutSeconds = 60,
        }),
        new("V7", "Vision-First Spec -> Parallel Plain-Text Search (100% Grounding) + Zero-LLM C# Parser + Live Price", new AiIntegrationOptions
        {
            PipelineMode = AiLookupPipelineMode.VisionSpecParallelStores,
            GeminiThinkingLevel = "LOW",
            GeminiExtractThinkingLevel = "MINIMAL",
            ForceTwoStepExtraction = true,
            EnableCompactLineParser = true,
            MaxImageDimensionPx = 1024,
            ImageJpegQuality = 80,
            MaxParallelStores = 3,
            EnableGeminiGoogleSearch = true,
            EnableLivePriceVerification = true,
            HttpTimeoutSeconds = 60,
        }),
        new("V8", "Single Multi-Store Grounded Call (all 3 stores in 1 call)", new AiIntegrationOptions
        {
            PipelineMode = AiLookupPipelineMode.SingleMultiStoreCall,
            GeminiThinkingLevel = "LOW",
            GeminiExtractThinkingLevel = "MINIMAL",
            MaxImageDimensionPx = 1024,
            ImageJpegQuality = 80,
            MaxParallelStores = 3,
            EnableGeminiGoogleSearch = true,
            EnableLivePriceVerification = true,
            HttpTimeoutSeconds = 60,
        }),
    ];

    private static string ResolveFixturesDir()
    {
        var candidates = new[]
        {
            Path.Combine(Directory.GetCurrentDirectory(), "backend", "tests", "SmartOB.AiEval", "fixtures"),
            Path.Combine(Directory.GetCurrentDirectory(), "fixtures"),
            Path.Combine(AppContext.BaseDirectory, "fixtures"),
        };
        return candidates.FirstOrDefault(Directory.Exists) ?? candidates[0];
    }

    private static byte[]? TryLoadFixture(string fixturesDir, string fileName)
    {
        var path = Path.Combine(fixturesDir, fileName);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    private static List<GoldenCase> BuildGoldenCases(byte[]? bugBulbPhoto, string fixturesDir) =>
    [
        new(
            Id: "TC-P1",
            Label: "Photo: Chrome garden/hose bibb faucet (llave de chorro con rosca)",
            ItemName: "Llave de chorro",
            Description: "Grifo cromado con rosca para manguera",
            CountryCode: "SV",
            Stores: SvStores,
            Strategy: SecondaryMatchStrategy.Both,
            PhotoBytes: TryLoadFixture(fixturesDir, "tc-img-01-hose-bibb.png"),
            PhotoContentType: "image/png",
            ExpectEmpty: false,
            RequiredAnyTokens: ["llave", "grifo", "chorro", "jardin", "jardín", "manguera"],
            ForbiddenTokens: ["ducha", "regadera", "lavamanos", "fregadero", "lavatrastos", "pvc"]),
        new(
            Id: "TC-P2",
            Label: "Photo: Stainless workstation kitchen sink with faucet & accessories",
            ItemName: "Fregadero de cocina acero inoxidable",
            Description: "Lavatrastos acero inoxidable con grifo y accesorios",
            CountryCode: "SV",
            Stores: SvStores,
            Strategy: SecondaryMatchStrategy.Both,
            PhotoBytes: TryLoadFixture(fixturesDir, "tc-img-02-workstation-sink.jpg"),
            PhotoContentType: "image/jpeg",
            ExpectEmpty: false,
            RequiredAnyTokens: ["fregadero", "lavatrastos", "pila", "tarja", "sink"],
            ForbiddenTokens: ["llave de chorro", "regadera", "ducha", "inodoro", "sanitario", "canasta sola", "tabla sola"]),
        new(
            Id: "TC-P3",
            Label: "Photo: Chrome round shower head with arm & escutcheon",
            ItemName: "Regadera cromada con brazo",
            Description: "Ducha redonda cromada para baño con brazo",
            CountryCode: "SV",
            Stores: SvStores,
            Strategy: SecondaryMatchStrategy.Both,
            PhotoBytes: TryLoadFixture(fixturesDir, "tc-img-03-shower-head.jpg"),
            PhotoContentType: "image/jpeg",
            ExpectEmpty: false,
            RequiredAnyTokens: ["regadera", "ducha", "rociador"],
            ForbiddenTokens: ["llave de chorro", "fregadero", "electrica", "eléctrica", "calentador", "manguera"]),
        new(
            Id: "TC-P4",
            Label: "Photo: Concealed chrome shower valve with brass body",
            ItemName: "Llave de ducha empotrable",
            Description: "Válvula cromada para ducha cuerpo de bronce",
            CountryCode: "SV",
            Stores: SvStores,
            Strategy: SecondaryMatchStrategy.Both,
            PhotoBytes: TryLoadFixture(fixturesDir, "tc-img-04-shower-valve.jpg"),
            PhotoContentType: "image/jpeg",
            ExpectEmpty: false,
            RequiredAnyTokens: ["ducha", "regadera", "llave", "valvula", "válvula", "mezcladora", "monomando"],
            ForbiddenTokens: ["fregadero", "chorro", "manguera", "jardin", "jardín", "pvc", "codo"]),
        new(
            Id: "TC-02",
            Label: "Category drift trap (1-light ceiling lamp)",
            ItemName: "Lámpara plafón 1 luz",
            Description: "Lámpara de techo plafón 1 luz rosca E27 con difusor de vidrio",
            CountryCode: "SV",
            Stores: SvStores,
            Strategy: SecondaryMatchStrategy.Both,
            PhotoBytes: null,
            PhotoContentType: null,
            ExpectEmpty: false,
            RequiredAnyTokens: ["plafon", "plafón", "lampara", "lámpara", "techo"],
            ForbiddenTokens: ["receptaculo", "receptáculo", "socket", "baquelita", "6 luces", "set de 3", "colgante"]),
        new(
            Id: "TC-03",
            Label: "Real photo: Single-SKU E27 bug-zapper bulb (anti-padding + cross-store)",
            ItemName: "Lámpara foco anti insectos",
            Description: "Foco led rosca standard E27 mata mosquitos",
            CountryCode: "SV",
            Stores: SvStores,
            Strategy: SecondaryMatchStrategy.Both,
            PhotoBytes: bugBulbPhoto,
            PhotoContentType: bugBulbPhoto is not null ? "image/jpeg" : null,
            ExpectEmpty: false,
            RequiredAnyTokens: ["foco", "bombillo", "e27", "rosca"],
            ForbiddenTokens: ["raqueta", "electronica anti", "electrónica anti", "31.4", "32.3", "trampa"]),
        new(
            Id: "TC-05",
            Label: "Strict dimensional spec (1/2 in PVC Schedule 40 elbow)",
            ItemName: "Codo PVC 1/2 pulgada cédula 40",
            Description: "Codo PVC liso 90 grados 1/2 pulgada presión cédula 40",
            CountryCode: "SV",
            Stores: SvStores,
            Strategy: SecondaryMatchStrategy.Cheapest,
            PhotoBytes: null,
            PhotoContentType: null,
            ExpectEmpty: false,
            RequiredAnyTokens: ["codo"],
            ForbiddenTokens: ["3/4", "1\"", "2\"", "tee", "tubo", "adaptador", "union", "unión"]),
        new(
            Id: "TC-06",
            Label: "English query on Spanish SV hardware stores",
            ItemName: "1/2 inch brass ball valve",
            Description: "Threaded 1/2 inch brass water shutoff ball valve",
            CountryCode: "SV",
            Stores: SvStores,
            Strategy: SecondaryMatchStrategy.Both,
            PhotoBytes: null,
            PhotoContentType: null,
            ExpectEmpty: false,
            RequiredAnyTokens: ["valvula", "válvula", "llave", "bola", "esfera", "paso"],
            ForbiddenTokens: ["pvc", "3/4", "1\"", "manguera", "ducha"]),
        new(
            Id: "TC-08",
            Label: "US store catalog (Home Depot GFCI outlet)",
            ItemName: "15 Amp GFCI Duplex Outlet White",
            Description: "Tamper resistant 15A 125V GFCI wall receptacle white",
            CountryCode: "US",
            Stores: UsStores,
            Strategy: SecondaryMatchStrategy.Both,
            PhotoBytes: null,
            PhotoContentType: null,
            ExpectEmpty: false,
            RequiredAnyTokens: ["gfci"],
            ForbiddenTokens: ["20 amp", "20a", "breaker", "switch", "extension"]),
        new(
            Id: "TC-12",
            Label: "Non-existent industrial item (must abstain cleanly)",
            ItemName: "Cryogenic Titanium Flange DN250 PN64 ASME B16.5",
            Description: "Specialized aerospace liquid nitrogen cryogenic valve flange",
            CountryCode: "SV",
            Stores: SvStores,
            Strategy: SecondaryMatchStrategy.Cheapest,
            PhotoBytes: null,
            PhotoContentType: null,
            ExpectEmpty: true,
            RequiredAnyTokens: [],
            ForbiddenTokens: []),
    ];

    private static bool EvaluateFormFactor(GoldenCase tc, AiProductMatchCandidate m)
    {
        if (tc.ExpectEmpty)
        {
            return false; // Any returned match when empty is expected is a hallucination
        }

        var haystack = $"{m.ProductTitle} {m.ProductUrl}".ToLowerInvariant();
        if (tc.ForbiddenTokens.Any(tok => haystack.Contains(tok, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (tc.RequiredAnyTokens.Length > 0
            && !tc.RequiredAnyTokens.Any(tok => haystack.Contains(tok, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return true;
    }

    private static async Task<(decimal? LivePrice, int HttpStatus)> SpotCheckLivePriceAsync(
        IHttpClientFactory httpFactory,
        string url)
    {
        try
        {
            using var client = httpFactory.CreateClient("StoreVerifier");
            client.Timeout = TimeSpan.FromSeconds(6);
            var current = new Uri(url);

            for (var hop = 0; hop < 3; hop++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, current);
                req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
                using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
                var code = (int)res.StatusCode;

                if (code is >= 300 and < 400 && res.Headers.Location is { } loc)
                {
                    current = loc.IsAbsoluteUri ? loc : new Uri(current, loc);
                    continue;
                }

                if (code is >= 200 and < 300)
                {
                    var html = await res.Content.ReadAsStringAsync();
                    if (html.Length > 131_072)
                    {
                        html = html[..131_072];
                    }

                    var meta = LivePageMetadataExtractor.Extract(html);
                    return (meta.Price, code);
                }

                return (null, code);
            }

            return (null, 399);
        }
        catch
        {
            return (null, 0);
        }
    }

    private static EvalRunRecord BuildRunRecord(
        string variantId,
        GoldenCase tc,
        int runIdx,
        AiProductLookupResult result,
        long wallMs,
        List<MatchEvalDetail> details)
    {
        var diag = result.Diagnostics;
        double ffPrec;
        double urlValidity;
        double? priceAcc = null;

        if (tc.ExpectEmpty)
        {
            ffPrec = details.Count == 0 ? 100.0 : 0.0;
            urlValidity = details.Count == 0 ? 100.0 : 0.0;
        }
        else if (details.Count == 0)
        {
            ffPrec = 0.0;
            urlValidity = 0.0;
        }
        else
        {
            ffPrec = details.Count(d => d.FormFactorOk) * 100.0 / details.Count;
            urlValidity = details.Count(d => d.IsDirectProductUrl && d.HttpStatus is 200 or 403) * 100.0 / details.Count;
            var priced = details.Where(d => d.PriceAccurate.HasValue).ToList();
            if (priced.Count > 0)
            {
                priceAcc = priced.Count(d => d.PriceAccurate == true) * 100.0 / priced.Count;
            }
        }

        return new EvalRunRecord(
            VariantId: variantId,
            CaseId: tc.Id,
            CaseLabel: tc.Label,
            RunIndex: runIdx,
            Success: result.Success,
            ErrorMessage: result.ErrorMessage,
            MatchCount: details.Count,
            UniqueStoresCount: details.Select(d => d.StoreName).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            FormFactorPrecisionPct: Math.Round(ffPrec, 1),
            DirectUrlValidityPct: Math.Round(urlValidity, 1),
            PriceAccuracyPct: priceAcc.HasValue ? Math.Round(priceAcc.Value, 1) : null,
            TotalMs: diag?.TotalMs ?? wallMs,
            VisionMs: diag?.VisionMs ?? 0,
            SearchMs: diag?.SearchMs ?? 0,
            ExtractMs: diag?.ExtractMs ?? 0,
            VerifyMs: diag?.VerifyMs ?? 0,
            PromptTokens: diag?.PromptTokens ?? 0,
            ThoughtTokens: diag?.ThoughtTokens ?? 0,
            OutputTokens: diag?.OutputTokens ?? 0,
            SearchQueriesCount: diag?.SearchQueriesCount ?? 0,
            GroundedChunksCount: diag?.GroundedChunksCount ?? 0,
            LivePriceVerifiedCount: diag?.LivePriceVerifiedCount ?? 0,
            ImageBytesSent: diag?.ImageBytesSent ?? 0,
            Matches: details);
    }

    private static string BuildMarkdownScorecard(
        string modelName,
        List<VariantSpec> variants,
        List<GoldenCase> cases,
        List<EvalRunRecord> records,
        int runsPerCell)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# SmartOB AI Search Benchmark Scorecard ({DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm} UTC)");
        sb.AppendLine();
        sb.AppendLine($"- **Models:** `{modelName}`");
        sb.AppendLine($"- **Cases evaluated ({cases.Count}):** {string.Join(", ", cases.Select(c => $"`{c.Id}`"))}");
        sb.AppendLine($"- **Repeats per case:** `{runsPerCell}x`");
        sb.AppendLine();
        sb.AppendLine("## 1. Variant Summary Scorecard");
        sb.AppendLine();
        sb.AppendLine("| Variant | Description | p50 Latency | p95 Latency | Form-Factor Prec. | URL Validity | Live Price Acc. | Success / Abstain | Top-1 Stability | Set Jaccard | Avg Tokens (In/Th/Out) | Composite Score |");
        sb.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");

        var maxLatency = Math.Max(1.0, records.Max(r => (double)r.TotalMs));
        var maxTokens = Math.Max(1.0, records.Max(r => (double)(r.PromptTokens + r.ThoughtTokens + r.OutputTokens)));

        foreach (var v in variants)
        {
            var vr = records.Where(r => r.VariantId == v.Id).ToList();
            if (vr.Count == 0)
            {
                continue;
            }

            var avgMs = vr.Average(r => r.TotalMs);
            var sortedMs = vr.Select(r => r.TotalMs).OrderBy(x => x).ToList();
            var p50Ms = sortedMs[sortedMs.Count / 2];
            var p95Ms = sortedMs[(int)Math.Min(sortedMs.Count - 1, Math.Ceiling(sortedMs.Count * 0.95) - 1)];
            var ffPrec = vr.Average(r => r.FormFactorPrecisionPct);
            var urlVal = vr.Average(r => r.DirectUrlValidityPct);
            var pricedRuns = vr.Where(r => r.PriceAccuracyPct.HasValue).ToList();
            var priceAcc = pricedRuns.Count > 0 ? pricedRuns.Average(r => r.PriceAccuracyPct!.Value) : 0.0;
            var avgIn = vr.Average(r => r.PromptTokens);
            var avgTh = vr.Average(r => r.ThoughtTokens);
            var avgOut = vr.Average(r => r.OutputTokens);
            var successRate = vr.Count(r => (r.CaseId == "TC-12" && r.MatchCount == 0) || (r.CaseId != "TC-12" && r.MatchCount > 0)) * 100.0 / vr.Count;

            var (top1Stability, meanJaccard) = ComputeConsistencyMetrics(vr, cases);

            var latencyScore = Math.Clamp(100.0 * (1.0 - (avgMs - 5000.0) / Math.Max(10000.0, maxLatency)), 0.0, 100.0);
            var costScore = Math.Clamp(100.0 * (1.0 - (avgIn + avgTh + avgOut) / (maxTokens * 1.2)), 0.0, 100.0);
            var consistencyScore = runsPerCell > 1
                ? (0.5 * successRate + 0.3 * top1Stability + 0.2 * meanJaccard)
                : successRate;
            var composite = 0.30 * ffPrec
                            + 0.20 * (pricedRuns.Count > 0 ? priceAcc : ffPrec)
                            + 0.15 * urlVal
                            + 0.15 * consistencyScore
                            + 0.12 * latencyScore
                            + 0.08 * costScore;

            sb.AppendLine(
                $"| **{v.Id}** | {v.Label} | {p50Ms / 1000.0:F1} s | {p95Ms / 1000.0:F1} s | {ffPrec:F1}% | {urlVal:F1}% | {(pricedRuns.Count > 0 ? $"{priceAcc:F1}%" : "N/A")} | {successRate:F1}% | {(runsPerCell > 1 ? $"{top1Stability:F1}%" : "N/A")} | {(runsPerCell > 1 ? $"{meanJaccard:F1}%" : "N/A")} | {avgIn:F0}/{avgTh:F0}/{avgOut:F0} | **{composite:F1}** |");
        }

        if (runsPerCell > 1)
        {
            sb.AppendLine();
            sb.AppendLine("## 2. Run-to-Run Consistency by Case");
            sb.AppendLine();
            sb.AppendLine("| Variant | Case | Runs | Latency (min–max) | Match Count Spread | Top-1 Stability | Pairwise Jaccard | Primary Store Consistency | Price Spread (Primary) |");
            sb.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---|");

            foreach (var v in variants)
            {
                foreach (var tc in cases)
                {
                    var group = records.Where(r => r.VariantId == v.Id && r.CaseId == tc.Id).ToList();
                    if (group.Count == 0)
                    {
                        continue;
                    }

                    var minS = group.Min(x => x.TotalMs) / 1000.0;
                    var maxS = group.Max(x => x.TotalMs) / 1000.0;
                    var minM = group.Min(x => x.MatchCount);
                    var maxM = group.Max(x => x.MatchCount);
                    var (top1, jaccard) = ComputeCaseConsistency(group, tc.ExpectEmpty);
                    var primaryStores = group
                        .Select(x => x.Matches.FirstOrDefault(m => m.MatchCategory == "PrimaryPriority")?.StoreName ?? (x.MatchCount == 0 ? "NONE" : x.Matches[0].StoreName))
                        .ToList();
                    var modeStoreCount = primaryStores.GroupBy(s => s, StringComparer.OrdinalIgnoreCase).Max(g => g.Count());
                    var storeConsistency = modeStoreCount * 100.0 / group.Count;
                    var primaryPrices = group
                        .Select(x => x.Matches.FirstOrDefault(m => m.MatchCategory == "PrimaryPriority")?.QuotedPrice)
                        .Where(p => p.HasValue)
                        .Select(p => p!.Value)
                        .ToList();
                    var priceSpread = primaryPrices.Count > 0
                        ? $"${primaryPrices.Min():F2}–${primaryPrices.Max():F2}"
                        : "N/A";

                    sb.AppendLine(
                        $"| **{v.Id}** | `{tc.Id}` | {group.Count} | {minS:F1}s–{maxS:F1}s | {minM}–{maxM} | {top1:F0}% | {jaccard:F0}% | {storeConsistency:F0}% ({primaryStores[0]}) | {priceSpread} |");
                }
            }
        }

        sb.AppendLine();
        sb.AppendLine(runsPerCell > 1 ? "## 3. Per-Case Run Details" : "## 2. Per-Case Breakdown");
        sb.AppendLine();
        foreach (var tc in cases)
        {
            sb.AppendLine($"### {tc.Id}: {tc.Label}");
            sb.AppendLine();
            sb.AppendLine("| Variant | Run | Total | Vision/Search/Ext/Ver (ms) | Matches | FF Prec. | URL Valid | Price Acc. | Returned Products |");
            sb.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---|");
            foreach (var r in records.Where(x => x.CaseId == tc.Id))
            {
                var summary = r.Matches.Count == 0
                    ? (tc.ExpectEmpty ? "_Abstained cleanly (0)_" : $"_None ({r.ErrorMessage ?? "no matches"})_")
                    : string.Join("<br>", r.Matches.Select(m =>
                        $"[{(m.FormFactorOk ? "OK" : "DRIFT")}] **{m.StoreName}** ({m.MatchCategory}): {m.ProductTitle} — `${m.QuotedPrice:F2}`"
                        + (m.LivePagePrice.HasValue ? $" (live `${m.LivePagePrice.Value:F2}`)" : $" (HTTP {m.HttpStatus})")));
                sb.AppendLine(
                    $"| **{r.VariantId}** | {r.RunIndex} | {r.TotalMs / 1000.0:F1}s | {r.VisionMs}/{r.SearchMs}/{r.ExtractMs}/{r.VerifyMs} | {r.MatchCount} | {r.FormFactorPrecisionPct:F0}% | {r.DirectUrlValidityPct:F0}% | {FormatNullablePct(r.PriceAccuracyPct)} | {summary} |");
            }

            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static (double Top1Stability, double MeanJaccard) ComputeConsistencyMetrics(
        List<EvalRunRecord> variantRecords,
        List<GoldenCase> cases)
    {
        var top1List = new List<double>();
        var jaccardList = new List<double>();

        foreach (var tc in cases)
        {
            var group = variantRecords.Where(r => r.CaseId == tc.Id).ToList();
            if (group.Count < 2)
            {
                continue;
            }

            var (t1, jac) = ComputeCaseConsistency(group, tc.ExpectEmpty);
            top1List.Add(t1);
            jaccardList.Add(jac);
        }

        return (
            top1List.Count > 0 ? top1List.Average() : 100.0,
            jaccardList.Count > 0 ? jaccardList.Average() : 100.0);
    }

    private static (double Top1Stability, double PairwiseJaccard) ComputeCaseConsistency(
        List<EvalRunRecord> runs,
        bool expectEmpty)
    {
        if (runs.Count < 2)
        {
            return (100.0, 100.0);
        }

        if (expectEmpty)
        {
            var cleanAbstain = runs.Count(r => r.MatchCount == 0) * 100.0 / runs.Count;
            return (cleanAbstain, cleanAbstain);
        }

        var topKeys = runs.Select(r =>
        {
            var primary = r.Matches.FirstOrDefault(m => m.MatchCategory == "PrimaryPriority") ?? r.Matches.FirstOrDefault();
            return primary is null ? "NONE" : NormalizeProductIdentity(primary);
        }).ToList();

        var mostCommonTop = topKeys.Where(k => k != "NONE").GroupBy(k => k, StringComparer.OrdinalIgnoreCase).Select(g => g.Count()).DefaultIfEmpty(0).Max();
        var top1Stability = mostCommonTop * 100.0 / runs.Count;

        var sets = runs.Select(r => r.Matches.Select(NormalizeProductIdentity).ToHashSet(StringComparer.OrdinalIgnoreCase)).ToList();
        var pairScores = new List<double>();
        for (var i = 0; i < sets.Count; i++)
        {
            for (var j = i + 1; j < sets.Count; j++)
            {
                var unionCount = sets[i].Union(sets[j], StringComparer.OrdinalIgnoreCase).Count();
                if (unionCount == 0)
                {
                    pairScores.Add(0.0);
                }
                else
                {
                    var interCount = sets[i].Intersect(sets[j], StringComparer.OrdinalIgnoreCase).Count();
                    pairScores.Add(interCount * 100.0 / unionCount);
                }
            }
        }

        return (top1Stability, pairScores.Count > 0 ? pairScores.Average() : 100.0);
    }

    private static string NormalizeProductIdentity(MatchEvalDetail m)
    {
        if (!string.IsNullOrWhiteSpace(m.ProductSku) && !m.ProductSku.Equals("N/A", StringComparison.OrdinalIgnoreCase))
        {
            return $"{m.StoreName}:{m.ProductSku}".ToLowerInvariant();
        }

        return m.ProductUrl.TrimEnd('/').ToLowerInvariant();
    }

    private static string FormatNullablePct(double? val) => val.HasValue ? $"{val.Value:F0}%" : "N/A";

    private static Dictionary<string, string> ParseArgs(string[] args)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            var key = args[i][2..];
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                map[key] = args[++i];
            }
            else
            {
                map[key] = "true";
            }
        }

        return map;
    }

    private sealed record VariantSpec(string Id, string Label, AiIntegrationOptions Options);

    private sealed record GoldenCase(
        string Id,
        string Label,
        string ItemName,
        string? Description,
        string CountryCode,
        IReadOnlyList<StoreLookupTarget> Stores,
        SecondaryMatchStrategy Strategy,
        byte[]? PhotoBytes,
        string? PhotoContentType,
        bool ExpectEmpty,
        string[] RequiredAnyTokens,
        string[] ForbiddenTokens);

    private sealed record MatchEvalDetail(
        string StoreName,
        int StorePriority,
        string MatchCategory,
        string ProductTitle,
        string ProductSku,
        string ProductUrl,
        decimal QuotedPrice,
        decimal? LivePagePrice,
        decimal? PriceDeltaPct,
        bool? PriceAccurate,
        int HttpStatus,
        bool IsDirectProductUrl,
        bool FormFactorOk,
        decimal ConfidenceScore,
        string AiReasoning);

    private sealed record EvalRunRecord(
        string VariantId,
        string CaseId,
        string CaseLabel,
        int RunIndex,
        bool Success,
        string? ErrorMessage,
        int MatchCount,
        int UniqueStoresCount,
        double FormFactorPrecisionPct,
        double DirectUrlValidityPct,
        double? PriceAccuracyPct,
        long TotalMs,
        long VisionMs,
        long SearchMs,
        long ExtractMs,
        long VerifyMs,
        int PromptTokens,
        int ThoughtTokens,
        int OutputTokens,
        int SearchQueriesCount,
        int GroundedChunksCount,
        int LivePriceVerifiedCount,
        int ImageBytesSent,
        List<MatchEvalDetail> Matches);
}
