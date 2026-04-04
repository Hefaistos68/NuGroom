using NuGroom.Configuration;
using NuGroom.Nuget;

namespace NuGroom.Workflows
{
    /// <summary>
    /// Scans all NuGet packages for vulnerabilities and reports only when vulnerabilities are found.
    /// No updates or other changes are performed. Supports both local and Azure DevOps modes.
    /// </summary>
    internal static class ListVulnerabilitiesWorkflow
    {
        /// <summary>
        /// Executes the vulnerability-only scan pipeline.
        /// In local mode, scans local project files; in ADO mode, scans Azure DevOps repositories.
        /// Reports vulnerabilities to the console only if any are found.
        /// </summary>
        /// <param name="parseResult">Validated parse result from command line parsing.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Zero on success (no vulnerabilities), one if vulnerabilities were found.</returns>
        public static async Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(parseResult);

            if (parseResult.ResolveNuGet == false)
            {
                ConsoleWriter.Out.Red().WriteLine("Error: NuGet resolution is required for vulnerability listing. Please do not use --skip-nuget or ensure ResolveNuGet is enabled.").ResetColor();

                return 1;
            }

            List<PackageReferenceExtractor.PackageReference> references;

            if (parseResult.LocalPaths is { Count: > 0 })
            {
                var scanResult = await LocalScanWorkflow.ExecuteAsync(parseResult, cancellationToken);
                references = scanResult.References ?? [];
            }
            else
            {
                if (parseResult.Config == null)
                {
                    return 1;
                }

                var scanOptions = ScanOptions.FromParseResult(parseResult);
                var scanResult = await ScanWorkflow.ExecuteAsync(scanOptions, cancellationToken);
                references = scanResult.References ?? [];
            }

            var vulnerable = references
                .Where(r => r.NuGetInfo is { IsVulnerable: true, Vulnerabilities.Count: > 0 })
                .ToList();

            if (vulnerable.Count == 0)
            {
                ConsoleWriter.Out.Green().WriteLine("No vulnerabilities found.").ResetColor();

                return 0;
            }

            ConsoleWriter.Out.Red().WriteLine($"Found {vulnerable.Count} vulnerable package reference(s):").ResetColor();
            ConsoleWriter.Out.WriteLine();

            var grouped = vulnerable
                .GroupBy(r => r.PackageName, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key);

            foreach (var group in grouped)
            {
                var info = group.First().NuGetInfo!;
                var usedVersions = group
                    .Select(r => r.Version)
                    .Where(v => v != null)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                ConsoleWriter.Out.Red().Write($"  {group.Key}").ResetColor();
                ConsoleWriter.Out.WriteLine($" (used: {string.Join(", ", usedVersions)})");

                if (info.Vulnerabilities != null)
                {
                    foreach (var advisory in info.Vulnerabilities)
                    {
                        ConsoleWriter.Out.WriteLine($"    \U0001F6A8 {advisory}");
                    }
                }

                foreach (var r in group.OrderBy(r => r.RepositoryName).ThenBy(r => r.ProjectPath))
                {
                    ConsoleWriter.Out.WriteLine($"    - {r.RepositoryName} / {r.ProjectPath} ({r.Version})");
                }

                ConsoleWriter.Out.WriteLine();
            }

            // Export vulnerability report if requested
            if (!string.IsNullOrWhiteSpace(parseResult.ExportVulnerabilitiesPath))
            {
                ReportWorkflow.ExportVulnerabilityReport(references, parseResult.ExportVulnerabilitiesPath, parseResult.ExportFormat);
            }

            return 1;
        }
    }
}
