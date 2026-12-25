using SmartOB.SharedKernel.Integrations;

namespace SmartOB.Infrastructure.Integrations;

public enum AiLookupPipelineMode
{
    /// <summary>V0 baseline: sequential stores, 2-step prose -> JSON, legacy thinkingConfig matching, raw photo per store.</summary>
    LegacyTwoStepSequential = 0,

    /// <summary>V1: legacy prompts with fixed thinkingConfig and parallel URL verification.</summary>
    TwoStepTunedThinking = 1,

    /// <summary>V2/V3: downscaled photo, systemInstruction, single-call google_search + strict responseSchema (auto-fallback to fast 2-step).</summary>
    SingleCallStructured = 2,

    /// <summary>V4/V5/V6/V7: Stage 0 Vision-First canonical ItemSpecification once -> parallel text-only store search -> live verification &amp; cross-store ranking.</summary>
    VisionSpecParallelStores = 3,

    /// <summary>V8: single grounded responseSchema call covering all enabled stores simultaneously.</summary>
    SingleMultiStoreCall = 4,
}

public sealed record ParsedCompactMatch(
    string ProductTitle,
    string ProductSku,
    decimal Price,
    string CurrencyCode,
    int PackQuantity,
    string MatchCategory,
    decimal ConfidenceScore,
    string? ProductUrl,
    string AiReasoning);

public sealed record ItemSpecification(
    string CanonicalNameLocal,
    string CanonicalNameEnglish,
    string Category,
    string RequiredFormFactor,
    IReadOnlyList<string> CriticalSpecs,
    string VisibleBrandOrModel,
    string VisibleSkuOrPartNumber,
    IReadOnlyList<string> DisqualifyingSubstitutes,
    IReadOnlyList<string> StoreSearchQueries);

public static class AiLookupPrompts
{
    public static object BuildItemSpecificationSchema() => new
    {
        type = "OBJECT",
        properties = new Dictionary<string, object>
        {
            ["canonicalNameLocal"] = new { type = "STRING", description = "Standard hardware store product name in the target country's local language." },
            ["canonicalNameEnglish"] = new { type = "STRING", description = "Standard hardware store product name in English." },
            ["category"] = new { type = "STRING", description = "Specific hardware/building category (e.g. Ceiling Light Fixture, E27 Bug Zapper Bulb, PVC Pipe Fitting)." },
            ["requiredFormFactor"] = new { type = "STRING", description = "Exact physical form factor and mounting/connection style required so unrelated products are rejected." },
            ["criticalSpecs"] = new { type = "ARRAY", items = new { type = "STRING" }, description = "2-3 MUST-MATCH core technical specs ONLY (e.g. socket/thread size, diameter, voltage, primary material). Exclude minor accessories or brand names." },
            ["visibleBrandOrModel"] = new { type = "STRING", description = "Brand or model printed on the product/label, or N/A if none visible." },
            ["visibleSkuOrPartNumber"] = new { type = "STRING", description = "SKU, catalog code, or part number visible in photo/description, or N/A." },
            ["disqualifyingSubstitutes"] = new { type = "ARRAY", items = new { type = "STRING" }, description = "2-4 similar-sounding wrong categories or accessories that MUST be rejected (e.g. bare bulb socket instead of ceiling lamp, freestanding trap lantern instead of E27 screw-in bulb)." },
            ["storeSearchQueries"] = new { type = "ARRAY", items = new { type = "STRING" }, description = "3-4 SHORT (2 to 3 words each) local-language hardware catalog search phrases using DISTINCT regional synonyms & spelling variants (including merged vs spaced words like 'antimosquitos' / 'matamosquitos' / 'mata insectos', 'foco' / 'bombillo', 'llave manguera' / 'llave chorro', 'ducha' / 'regadera'). No brand names unless requested, no store domain." },
        },
        required = new[]
        {
            "canonicalNameLocal",
            "canonicalNameEnglish",
            "category",
            "requiredFormFactor",
            "criticalSpecs",
            "visibleBrandOrModel",
            "visibleSkuOrPartNumber",
            "disqualifyingSubstitutes",
            "storeSearchQueries",
        },
    };

    public static object BuildStoreMatchesSchema(bool requireStoreConfigId = false)
    {
        var itemProps = new Dictionary<string, object>
        {
            ["storeConfigId"] = new { type = "STRING", nullable = !requireStoreConfigId, description = "Target store GUID." },
            ["productTitle"] = new { type = "STRING", description = "Exact product title as listed on the store product page." },
            ["productSku"] = new { type = "STRING", nullable = true, description = "Exact store SKU/product code if shown, else N/A." },
            ["productUrl"] = new { type = "STRING", nullable = true, description = "Exact direct HTML product page URL on the target store domain (never an image URL or category/blog page)." },
            ["price"] = new { type = "NUMBER", description = "Current numeric unit price (> 0) as listed on the store." },
            ["currencyCode"] = new { type = "STRING", description = "3-letter ISO currency code (e.g. USD)." },
            ["packQuantity"] = new { type = "INTEGER", nullable = true, description = "Number of units included in the listed price (1 for single item, >1 for multi-pack/set)." },
            ["formFactorMatches"] = new { type = "BOOLEAN", description = "True ONLY if the product has the exact required form factor and functional category (never an accessory or different form factor)." },
            ["matchCategory"] = new
            {
                type = "STRING",
                @enum = new[] { "PrimaryPriority", "Cheapest", "BestQuality", "Candidate" },
                description = "Role of this option relative to the requested strategy.",
            },
            ["confidenceScore"] = new { type = "NUMBER", description = "0.01 to 1.00 confidence that this is a functionally equivalent live store match." },
            ["aiReasoning"] = new { type = "STRING", description = "Concise <=120-char justification citing concrete matching specs (brand, size, wattage, material)." },
        };

        var requiredFields = requireStoreConfigId
            ? new[] { "storeConfigId", "productTitle", "price", "currencyCode", "formFactorMatches", "matchCategory", "confidenceScore", "aiReasoning" }
            : new[] { "productTitle", "price", "currencyCode", "formFactorMatches", "matchCategory", "confidenceScore", "aiReasoning" };

        return new
        {
            type = "OBJECT",
            properties = new Dictionary<string, object>
            {
                ["matches"] = new
                {
                    type = "ARRAY",
                    items = new
                    {
                        type = "OBJECT",
                        properties = itemProps,
                        required = requiredFields,
                    },
                },
            },
            required = new[] { "matches" },
        };
    }

    public static string BuildVisionSpecSystemInstruction(string countryCode, string countryName)
    {
        var localeHint = countryCode.Equals("SV", StringComparison.OrdinalIgnoreCase)
            ? "Use standard El Salvador / Central American ferretería Spanish vocabulary (e.g. foco/bombillo, plafón, tomacorriente, codo PVC, llave de chorro, breaker/interruptor termomagnético)."
            : countryCode.Equals("US", StringComparison.OrdinalIgnoreCase)
                ? "Use standard US hardware retail terminology (Home Depot / Lowe's catalog naming)."
                : $"Use standard hardware/construction retail terminology for {countryName}.";

        return $"""
        You are an expert construction & hardware procurement identifier.
        Analyze the user's item name, description, and photo (if attached) to produce a precise, canonical procurement specification.

        RULES:
        - {localeHint}
        - Read any printed text, brand, model number, voltage, wattage, socket type, pipe diameter, or SKU visible in the photo.
        - Define requiredFormFactor tightly so web search never substitutes a different form factor (for example: a bare socket for a ceiling lamp, a freestanding plug-in lantern for an E27 screw-in bulb, or a 6-light chandelier for a 1-light fixture).
        - List 2-4 concrete disqualifyingSubstitutes to prevent category drift.
        - Generate 2-3 concise, high-signal store search queries in the target local language.
        - Never invent brand names or SKUs that are not present in the input or image; use "N/A".
        """;
    }

    public static string BuildVisionSpecUserPrompt(AiProductLookupRequest request, string countryName)
    {
        var hasPhoto = request.PhotoBytes is { Length: > 0 };
        return $"""
        Target country: {countryName} ({request.CountryCode})
        Technician item name: {request.ItemName}
        Additional description: {(string.IsNullOrWhiteSpace(request.Description) ? "N/A" : request.Description.Trim())}
        Photo attached: {(hasPhoto ? "Yes — prioritize visual details and printed specs from the photo." : "No — rely on the text specification.")}

        Return the canonical ItemSpecification JSON.
        """;
    }

    public static string BuildStoreSearchSystemInstruction() => """
        You are a strict procurement verification assistant searching live online hardware store catalogs.

        NON-NEGOTIABLE RULES:
        1. ALWAYS SEARCH WITH SYNONYMS BEFORE ABSTAINING: You MUST execute at least one live `google_search` query on `site:{domain}`. Because regional store catalogs use different spellings (e.g. `antimosquitos` vs `matamosquitos` vs `mata insectos`, `foco` vs `bombillo`, `llave manguera` vs `llave chorro`), if your first query returns no results, ALWAYS try a second `site:{domain}` query using a different synonym or `OR` query before concluding NONE_FOUND. Never answer NONE_FOUND from memory.
        2. STRICT FUNCTIONAL EQUIVALENCE: Every match MUST match the required form factor, mounting/socket type, and core technical specifications (dimensions, voltage, pipe size, primary material). Ignore brand/cosmetic differences unless the user explicitly requested a brand.
        3. NEVER PAD RESULTS: If a store has 0 or 1 true equivalent products after trying synonym searches, return ONLY those 0 or 1 items. Returning NONE_FOUND / {"matches": []} is strictly better than substituting an accessory, component, different form factor, or wrong size.
        4. NO INVENTED DATA: Every productTitle, price, SKU, and productUrl MUST come verbatim from live search results on the target store domain. Never fabricate prices or URLs, and never use image links (.jpg/.png/.webp), blog posts, or category pages as productUrl.
        5. PACK SIZE AWARENESS: Prefer single-unit listings unless a multi-pack was requested; always report accurate packQuantity (1 for single item, >1 for multi-packs/sets).
        6. BEST QUALITY DEFINITION: "BestQuality" means superior contractor brand, material durability, IP rating, or warranty — NOT merely a more expensive unrelated product or multi-pack.
        7. CONCISE REASONING: Keep aiReasoning under 120 characters citing concrete matching specs.
        """;

    public static string BuildSingleStoreStructuredPrompt(
        AiProductLookupRequest request,
        StoreLookupTarget store,
        string domain,
        string countryName,
        ItemSpecification? spec)
    {
        var strategyGuidance = BuildStrategyGuidance(request.SecondaryStrategy);
        var specBlock = BuildSpecBlock(request, spec);

        return $"""
        Search ONLY on {domain} ({store.Name}, {countryName}) using `site:{domain}` queries for products matching the specification below.
        StoreConfigId: {store.StoreConfigId}

        {specBlock}

        SELECTION STRATEGY: {strategyGuidance}
        Return 0 to 3 distinct, IN-STOCK (if indicated) equivalent products found on {domain} with positive numeric prices.
        Set formFactorMatches=false if you are unsure about form factor equivalence — better yet, omit non-equivalent items completely.
        If {domain} does not carry a functionally equivalent product with a visible price, return {"{"}"matches": []{"}"}.
        """;
    }

    public static string BuildSingleStoreConciseResearchPrompt(
        AiProductLookupRequest request,
        StoreLookupTarget store,
        string domain,
        string countryName,
        ItemSpecification? spec)
    {
        var strategyGuidance = BuildStrategyGuidance(request.SecondaryStrategy);
        var specBlock = BuildSpecBlock(request, spec);

        return $"""
        Search ONLY on {domain} ({store.Name}, {countryName}) using `site:{domain}` queries for products matching the specification below.

        {specBlock}

        SELECTION STRATEGY: {strategyGuidance}
        OUTPUT FORMAT (be concise — no intro or closing prose):
        - List 0 to 3 strictly equivalent products found on {domain} with positive numeric prices.
        - NEVER pad with accessories, bare sockets, different form factors, or wrong sizes. If only 1 matches, list only 1. If none match, reply exactly: NONE_FOUND.
        - Output each matching product on its own single line using this exact pipe-delimited format:
          MATCH: <exact product title> || SKU: <code or N/A> || PRICE: <number> || CURRENCY: USD || PACK: <integer units, usually 1> || CATEGORY: <PrimaryPriority|Cheapest|BestQuality> || CONF: <0.50-0.99> || URL: <exact product page url on {domain} or NONE> || REASON: <brief <=100 char spec match>
        """;
    }

    public static IReadOnlyList<ParsedCompactMatch> TryParseCompactMatchLines(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<ParsedCompactMatch>();
        }

        var results = new List<ParsedCompactMatch>();
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim().TrimStart('-', '*', '•', ' ');
            var matchIdx = line.IndexOf("MATCH:", StringComparison.OrdinalIgnoreCase);
            if (matchIdx < 0)
            {
                continue;
            }

            var payload = line[(matchIdx + "MATCH:".Length)..].Trim();
            var parts = payload.Split("||", StringSplitOptions.TrimEntries);
            if (parts.Length < 3)
            {
                continue;
            }

            var title = parts[0].Trim().Trim('*', '"');
            if (string.IsNullOrWhiteSpace(title))
            {
                continue;
            }

            string sku = "N/A";
            decimal price = 0m;
            string currency = "USD";
            int packQty = 1;
            string category = "PrimaryPriority";
            decimal confidence = 0.88m;
            string? url = null;
            string reason = string.Empty;

            for (var i = 1; i < parts.Length; i++)
            {
                var colonIdx = parts[i].IndexOf(':');
                if (colonIdx <= 0)
                {
                    continue;
                }

                var key = parts[i][..colonIdx].Trim().ToUpperInvariant();
                var val = parts[i][(colonIdx + 1)..].Trim().Trim('*', '`');

                switch (key)
                {
                    case "SKU":
                    case "CODE":
                    case "CODIGO":
                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            sku = val;
                        }
                        break;
                    case "PRICE":
                    case "PRECIO":
                        if (LivePageMetadataExtractor.TryParsePrice(val, out var parsedPrice))
                        {
                            price = parsedPrice;
                        }
                        break;
                    case "CURRENCY":
                    case "MONEDA":
                        if (val.Length == 3)
                        {
                            currency = val.ToUpperInvariant();
                        }
                        break;
                    case "PACK":
                    case "PACKQTY":
                        if (int.TryParse(val, out var parsedPack) && parsedPack > 0)
                        {
                            packQty = parsedPack;
                        }
                        break;
                    case "CATEGORY":
                    case "MATCHCATEGORY":
                        if (val is "PrimaryPriority" or "Cheapest" or "BestQuality")
                        {
                            category = val;
                        }
                        break;
                    case "CONF":
                    case "CONFIDENCE":
                        if (decimal.TryParse(val, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var conf))
                        {
                            confidence = Math.Clamp(conf, 0.01m, 1.00m);
                        }
                        break;
                    case "URL":
                    case "LINK":
                        if (!string.IsNullOrWhiteSpace(val)
                            && !val.Equals("NONE", StringComparison.OrdinalIgnoreCase)
                            && !val.Equals("N/A", StringComparison.OrdinalIgnoreCase))
                        {
                            url = val.Trim('<', '>', '(', ')', '[', ']');
                        }
                        break;
                    case "REASON":
                    case "MATCHREASON":
                        reason = val;
                        break;
                }
            }

            if (price > 0)
            {
                results.Add(new ParsedCompactMatch(title, sku, price, currency, packQty, category, confidence, url, reason));
            }
        }

        return results;
    }

    public static string BuildMultiStoreGroundedPrompt(
        AiProductLookupRequest request,
        IReadOnlyList<StoreLookupTarget> stores,
        string countryName,
        ItemSpecification? spec,
        Func<string, string> domainResolver)
    {
        var strategyGuidance = BuildStrategyGuidance(request.SecondaryStrategy);
        var specBlock = BuildSpecBlock(request, spec);
        var storeLines = string.Join(
            "\n",
            stores.Select(s => $"- Priority #{s.LookupPriority}: {s.Name} | domain: {domainResolver(s.BaseUrl)} | storeConfigId: {s.StoreConfigId}"));

        return $"""
        Search across the configured hardware stores in {countryName} in priority order using `site:` queries restricted ONLY to these domains:
        {storeLines}

        {specBlock}

        SELECTION STRATEGY: {strategyGuidance}
        Return up to 4 distinct, functionally equivalent products across these stores (prioritizing Priority #1 for PrimaryPriority, and searching Priority #2/#3 to find true Cheapest/BestQuality alternatives or fallback if Priority #1 has no match).
        Every match MUST include the exact matching storeConfigId from the list above and a real direct product page URL on that store's domain.
        NEVER pad with non-equivalent items. If no equivalent products with prices are found, return {"{"}"matches": []{"}"}.
        """;
    }

    public static string BuildStrictExtractionPrompt(
        AiProductLookupRequest request,
        StoreLookupTarget store,
        string researchNotes,
        IReadOnlyList<string> verifiedUrls,
        ItemSpecification? spec)
    {
        var urlLines = verifiedUrls.Count > 0
            ? string.Join("\n", verifiedUrls.Select((u, idx) => $"[{idx + 1}] {u}"))
            : "(none)";

        var formFactorLine = spec is not null
            ? $"Required form factor: {spec.RequiredFormFactor}\nDisqualifying substitutes (MUST reject or mark formFactorMatches=false): {string.Join("; ", spec.DisqualifyingSubstitutes)}"
            : $"Requested item: {request.ItemName} ({request.Description ?? "N/A"})";

        return $"""
        Extract up to 3 distinct functionally equivalent products for store "{store.Name}" (storeConfigId: "{store.StoreConfigId}") from the research notes below.

        {formFactorLine}

        RESEARCH NOTES:
        {researchNotes}

        GROUNDED STORE URLS (use ONLY exact URLs from this list — NEVER invent or modify URLs, and NEVER use image/blog/category URLs):
        {urlLines}

        RULES:
        - Include only products with a positive numeric price (> 0) stated in the research notes.
        - STRICT SKU-TO-URL INTEGRITY: Only assign a URL from GROUNDED STORE URLS if it belongs to that EXACT product. If the product has a numeric SKU and a URL ends with a DIFFERENT product ID, set productUrl to "".
        - Set formFactorMatches=false (or omit) for any substitute that violates the required form factor (e.g. bare bulb socket instead of lamp, freestanding trap lantern instead of E27 bulb, multi-light chandelier instead of 1-light fixture).
        - If research notes say NONE_FOUND or no matching products with prices were found, return {"{"}"matches": []{"}"}.
        """;
    }

    private static string BuildSpecBlock(AiProductLookupRequest request, ItemSpecification? spec)
    {
        if (spec is null)
        {
            var desc = string.IsNullOrWhiteSpace(request.Description) ? "N/A" : request.Description.Trim();
            var photoNote = request.PhotoBytes is { Length: > 0 }
                ? "Match the exact product type, form factor, and visible specs shown in the attached photo."
                : "No photo attached; rely on the item name and description.";
            return $"""
            ITEM SPECIFICATION:
            - Requested name: {request.ItemName}
            - Description: {desc}
            - Visual note: {photoNote}
            """;
        }

        return $"""
        CANONICAL ITEM SPECIFICATION (extracted from photo + technician input):
        - Local product name: {spec.CanonicalNameLocal}
        - English name: {spec.CanonicalNameEnglish}
        - Category: {spec.Category}
        - REQUIRED form factor: {spec.RequiredFormFactor}
        - Critical specs to match: {(spec.CriticalSpecs.Count > 0 ? string.Join(", ", spec.CriticalSpecs) : "N/A")}
        - Visible brand/model (preference only unless explicitly requested by user — match equivalent brands with same form factor/specs if store does not stock this brand): {spec.VisibleBrandOrModel}
        - Visible SKU/part #: {spec.VisibleSkuOrPartNumber}
        - DISQUALIFYING SUBSTITUTES (DO NOT RETURN THESE): {(spec.DisqualifyingSubstitutes.Count > 0 ? string.Join("; ", spec.DisqualifyingSubstitutes) : "Different form factor or accessory")}
        - Suggested local search queries: {(spec.StoreSearchQueries.Count > 0 ? string.Join(" | ", spec.StoreSearchQueries) : request.ItemName)}
        """;
    }

    private static string BuildStrategyGuidance(SecondaryMatchStrategy strategy) => strategy switch
    {
        SecondaryMatchStrategy.Cheapest =>
            "Find the closest exact match (PrimaryPriority) and, if available, a genuinely cheaper equivalent option (Cheapest).",
        SecondaryMatchStrategy.BestQuality =>
            "Find the closest exact match (PrimaryPriority) and, if available, a higher-quality/contractor-grade equivalent option (BestQuality).",
        SecondaryMatchStrategy.Both =>
            "Find up to 3 distinct equivalent options: closest exact match (PrimaryPriority), lowest-price equivalent (Cheapest), and highest-quality/brand-grade equivalent (BestQuality).",
        _ => "Find the closest exact match (PrimaryPriority).",
    };
}
