using NuGroom.Configuration;
using NuGroom.Nuget;
using NuGroom.Vulnerability;

namespace NuGroom.Workflows
{
    /// <summary>
    /// Shared helpers used by both <see cref="ScanWorkflow"/> and <see cref="LocalScanWorkflow"/>
    /// to avoid duplicating enrichment and CPM resolution logic.
    /// </summary>
    internal static class ScanHelper
    {
        /// <summary>
        /// Enriches package references with NuGet metadata when resolution is enabled.
        /// </summary>
        /// <param name="tempReferences">Raw package references extracted from project files.</param>
        /// <param name="nugetResolver">Optional NuGet resolver; when <c>null</c>, references are returned as-is.</param>
        /// <param name="resolveNuGet">Whether NuGet resolution was requested.</param>
        /// <param name="vulnConfig">Vulnerability scanning configuration.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>The enriched list of package references.</returns>
        public static async Task<List<PackageReferenceExtractor.PackageReference>> EnrichWithNuGetInfoAsync(
            List<PackageReferenceExtractor.PackageReference> tempReferences,
            NuGetPackageResolver? nugetResolver,
            bool resolveNuGet,
            VulnerabilityConfig? vulnConfig,
            CancellationToken cancellationToken = default)
        {
            if (!resolveNuGet || nugetResolver == null || !tempReferences.Any())
            {
                return new List<PackageReferenceExtractor.PackageReference>(tempReferences);
            }

            ConsoleWriter.Out.WriteLine("Resolving NuGet package information and cross-referencing source projects...");
            var uniquePackages = tempReferences.Select(pr => pr.PackageName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var nugetInfos = await nugetResolver.ResolvePackagesAsync(uniquePackages, tempReferences, cancellationToken: cancellationToken);

            // Enrich with external vulnerability databases (OSV.dev etc.)
            var aggregator = BuildVulnerabilityAggregator(vulnConfig);

            if (aggregator != null)
            {
                using (aggregator)
                {
                    await aggregator.EnrichPackageInfosAsync(nugetInfos, tempReferences, cancellationToken);
                }
            }

            var result = new List<PackageReferenceExtractor.PackageReference>();

            foreach (var packageRef in tempReferences)
            {
                if (nugetInfos.TryGetValue(packageRef.PackageName, out var nugetInfo))
                {
                    result.Add(packageRef with { NuGetInfo = nugetInfo });
                }
                else
                {
                    result.Add(packageRef);
                }
            }

            return result;
        }

        /// <summary>
        /// Builds a <see cref="VulnerabilityAggregator"/> from the current configuration.
        /// Returns <c>null</c> when no external vulnerability sources are enabled.
        /// </summary>
        /// <param name="config">Vulnerability configuration; defaults are applied when <c>null</c>.</param>
        /// <returns>A configured aggregator, or <c>null</c> if no sources are active.</returns>
        public static VulnerabilityAggregator? BuildVulnerabilityAggregator(VulnerabilityConfig? config)
        {
            config ??= new VulnerabilityConfig();

            var sources = new List<IVulnerabilitySource>();

            if (config.OsvEnabled)
            {
                HttpClient? httpClient = null;

                if (string.IsNullOrWhiteSpace(config.OsvBaseUrl))
                {
                    httpClient = new HttpClient();
                }
                else if (Uri.TryCreate(config.OsvBaseUrl, UriKind.Absolute, out var baseUri))
                {
                    httpClient = new HttpClient { BaseAddress = baseUri };
                }
                else
                {
                    Logger.Warning($"OSV is enabled but OsvBaseUrl '{config.OsvBaseUrl}' is not a valid absolute URI. OSV will be disabled for this run.");
                }

                if (httpClient != null)
                {
                    sources.Add(new OsvVulnerabilitySource(httpClient));
                }
            }

            if (sources.Count == 0)
            {
                return null;
            }

            VulnerabilityCache? cache = null;

            if (config.CacheEnabled)
            {
                var ttl = TimeSpan.FromHours(Math.Max(1, config.CacheTtlHours));
                cache = new VulnerabilityCache(config.CachePath, ttl);
            }

            return new VulnerabilityAggregator(sources, cache);
        }

        /// <summary>
        /// Finds the nearest <c>Directory.Packages.props</c> for a project file by walking
        /// up the directory tree. MSBuild evaluates the closest ancestor, so this mirrors
        /// that behavior.
        /// </summary>
        /// <param name="projectPath">Repository-relative or absolute path of the project file.</param>
        /// <param name="cpmResults">All parsed CPM results with their file paths.</param>
        /// <param name="normalizeSeparator">
        /// When <c>true</c>, directory separators are normalized to forward slashes (for ADO paths).
        /// When <c>false</c>, paths are used as-is (for local file paths).
        /// </param>
        /// <returns>The nearest matching <see cref="CpmPackageExtractor.CpmParseResult"/>, or <c>null</c> if none applies.</returns>
        public static CpmPackageExtractor.CpmParseResult? FindNearestCpmResult(
            string projectPath,
            List<CpmPackageExtractor.CpmParseResult> cpmResults,
            bool normalizeSeparator = false)
        {
            if (cpmResults.Count == 0)
            {
                return null;
            }

            // Build a lookup of directory → CpmParseResult
            var dirLookup = new Dictionary<string, CpmPackageExtractor.CpmParseResult>(StringComparer.OrdinalIgnoreCase);

            foreach (var cpm in cpmResults)
            {
                if (cpm.FilePath == null)
                {
                    continue;
                }

                var dir = Path.GetDirectoryName(cpm.FilePath);

                if (normalizeSeparator)
                {
                    dir = dir?.Replace('\\', '/');
                }

                if (dir != null)
                {
                    dirLookup[dir] = cpm;
                }
            }

            // Walk up from the project's directory to find the nearest CPM file
            var current = Path.GetDirectoryName(projectPath);

            if (normalizeSeparator)
            {
                current = current?.Replace('\\', '/');
            }

            while (!string.IsNullOrEmpty(current))
            {
                if (dirLookup.TryGetValue(current, out var match))
                {
                    return match;
                }

                var parent = Path.GetDirectoryName(current);

                if (normalizeSeparator)
                {
                    parent = parent?.Replace('\\', '/');
                }

                if (parent == current)
                {
                    break;
                }

                current = parent;
            }

            // Check root (empty or "/" depending on how paths are represented)
            if (dirLookup.TryGetValue("/", out var rootMatch))
            {
                return rootMatch;
            }

            if (dirLookup.TryGetValue("", out rootMatch))
            {
                return rootMatch;
            }

            return null;
        }
    }
}
