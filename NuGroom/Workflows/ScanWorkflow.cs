using Microsoft.TeamFoundation.SourceControl.WebApi;

using NuGroom.ADO;
using NuGroom.Configuration;
using NuGroom.Nuget;

namespace NuGroom.Workflows
{
	/// <summary>
	/// Options that control a repository scan, consolidated from parsed CLI arguments.
	/// Replaces the long parameter list previously passed to the scan method.
	/// </summary>
 internal sealed record ScanOptions
	{
	   /// <summary>
		/// Gets the Azure DevOps configuration used for the scan.
		/// </summary>
		public required AzureDevOpsConfig Config { get; init; }

		/// <summary>
		/// Gets the package exclusion configuration applied during extraction.
		/// </summary>
		public required PackageReferenceExtractor.ExclusionList ExclusionList { get; init; }

		/// <summary>
		/// Gets a value indicating whether NuGet metadata should be resolved.
		/// </summary>
		public required bool ResolveNuGet { get; init; }

		/// <summary>
		/// Gets a value indicating whether detailed package information should be shown.
		/// </summary>
		public required bool ShowDetailedInfo { get; init; }

		/// <summary>
		/// Gets the configured NuGet feeds used for package resolution.
		/// </summary>
		public required List<Feed> Feeds { get; init; }

		/// <summary>
		/// Gets the configured feed authentication entries.
		/// </summary>
		public required List<FeedAuth> FeedAuth { get; init; }

		/// <summary>
		/// Gets the version warning configuration, if any.
		/// </summary>
		public VersionWarningConfig? VersionWarningConfig { get; init; }

		/// <summary>
		/// Gets a value indicating whether Renovate configuration should be ignored.
		/// </summary>
		public required bool IgnoreRenovate { get; init; }

		/// <summary>
		/// Gets the pinned packages configuration, if any.
		/// </summary>
		public List<PinnedPackage>? PinnedPackages { get; init; }

		/// <summary>
		/// Gets a value indicating whether <c>packages.config</c> files should be included.
		/// </summary>
		public bool IncludePackagesConfig { get; init; }

		/// <summary>
		/// Gets the vulnerability scanning configuration, if any.
		/// </summary>
		public VulnerabilityConfig? VulnerabilityConfig { get; init; }

		/// <summary>
		/// Gets the minimum package age in days required before considering updates.
		/// </summary>
		public int? MinAgeDays { get; init; }

		/// <summary>
		/// Creates a <see cref="ScanOptions"/> from a validated <see cref="ParseResult"/>.
		/// </summary>
		/// <param name="result">A parse result whose <see cref="ParseResult.Config"/> is not null.</param>
		/// <returns>A new <see cref="ScanOptions"/> instance.</returns>
		public static ScanOptions FromParseResult(ParseResult result)
		{
			ArgumentNullException.ThrowIfNull(result.Config);

		 return new ScanOptions
			{
				Config                = result.Config,
				ExclusionList         = result.ExclusionList,
				ResolveNuGet          = result.ResolveNuGet,
				ShowDetailedInfo      = result.ShowDetailedInfo,
				Feeds                 = result.Feeds,
				FeedAuth              = result.FeedAuth,
				VersionWarningConfig  = result.VersionWarningConfig,
				IgnoreRenovate        = result.IgnoreRenovate,
				PinnedPackages        = result.UpdateConfig?.PinnedPackages,
				IncludePackagesConfig = result.IncludePackagesConfig,
				VulnerabilityConfig   = result.VulnerabilityConfig,
				MinAgeDays            = result.MinAgeDays
			};
		}

		/// <summary>
		/// Returns a lookup of pinned package names to their pinned versions.
		/// A null value means the package is pinned at whatever version is currently used.
		/// </summary>
	 /// <returns>A case-insensitive lookup of package names to pinned versions.</returns>
		public Dictionary<string, string?> GetPinnedPackageLookup()
		{
			if (PinnedPackages == null || PinnedPackages.Count == 0)
			{
				Logger.Debug("No pinned packages configured");
				return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
			}

			Logger.Debug($"Building pinned package lookup with {PinnedPackages.Count} package(s)");

			return PinnedPackages.ToDictionary(
				p => p.PackageName,
				p => p.Version,
				StringComparer.OrdinalIgnoreCase);
		}
	}

	/// <summary>
	/// Result of scanning repositories, including package references and per-repository Renovate overrides
	/// </summary>
  internal sealed record ScanResult
	{
		/// <summary>
		/// Gets the package references discovered during the scan.
		/// </summary>
		public required List<PackageReferenceExtractor.PackageReference> References { get; init; }

		/// <summary>
		/// Gets the per-repository Renovate overrides discovered during the scan.
		/// </summary>
		public required Dictionary<string, RenovateOverrides> RenovateOverrides { get; init; }
	}

	/// <summary>
	/// Scans Azure DevOps repositories for project files (.csproj, .vbproj, .fsproj), extracts package references,
	/// optionally resolves NuGet metadata, and prints results and summary statistics.
	/// </summary>
	internal static class ScanWorkflow
	{
		/// <summary>
		/// Executes the full scan pipeline: enumerate repositories, extract package references,
		/// resolve NuGet metadata, and print summary output.
		/// </summary>
		/// <param name="options">Consolidated scan options.</param>
		/// <param name="cancellationToken">A token that can be used to cancel the scan operation.</param>
		/// <returns>Scan result containing discovered package references and per-repository Renovate overrides.</returns>
		public static async Task<ScanResult> ExecuteAsync(ScanOptions options, CancellationToken cancellationToken = default)
		{
			PrintScanHeader(options);

			using var client = new AzureDevOpsClient(options.Config);
			var extractor = new PackageReferenceExtractor(options.ExclusionList);
			var nugetResolver = options.ResolveNuGet ? new NuGetPackageResolver(options.Feeds, options.FeedAuth, options.MinAgeDays) : null;
			var context = new ScanContext();

			try
			{
				ConsoleWriter.Out.WriteLine("Retrieving repositories...");
				var repositories = await client.GetRepositoriesAsync();
				ConsoleWriter.Out.WriteLine($"Found {repositories.Count} repositories to scan.").WriteLine();

				int repoIndex = 0;

				foreach (var repository in repositories)
				{
					cancellationToken.ThrowIfCancellationRequested();

					repoIndex++;
					ConsoleWriter.Out.WriteLine($"[{repoIndex}/{repositories.Count}] Scanning repository: {repository.Name}");
					await ScanRepositoryAsync(client, extractor, repository, context, options, cancellationToken);
					ConsoleWriter.Out.WriteLine();
				}

				var allPackageReferences = await ScanHelper.EnrichWithNuGetInfoAsync(context.TempPackageReferences, nugetResolver, options.ResolveNuGet, options.VulnerabilityConfig, cancellationToken);

				var pinnedLookup = options.GetPinnedPackageLookup();
				Logger.Debug($"Pinned lookup contains {pinnedLookup.Count} package(s): {string.Join(", ", pinnedLookup.Keys)}");

				PrintScanSummary(repoIndex, context.TotalProjectFiles, allPackageReferences.Count, options, nugetResolver);
				PackageReferenceExtractor.PrintPackageReferences(allPackageReferences, options.ExclusionList, options.ResolveNuGet, options.ShowDetailedInfo, pinnedLookup, options.VersionWarningConfig);
				PackageReferenceExtractor.PrintPackageSummary(allPackageReferences, options.ResolveNuGet, options.ShowDetailedInfo, pinnedLookup, options.VersionWarningConfig);

			 return new ScanResult
				{
					References        = allPackageReferences,
					RenovateOverrides = context.RenovateOverrides
				};
			}
			catch (Exception ex)
			{
				throw new InvalidOperationException($"Failed to scan repositories: {ex.Message}", ex);
			}
		}

		/// <summary>
		/// Scans a single repository: reads Renovate config, enumerates project files,
		/// discovers CPM and packages.config files, and extracts package references.
		/// </summary>
	 /// <param name="client">The Azure DevOps client used to read repository content.</param>
		/// <param name="extractor">The package reference extractor.</param>
		/// <param name="repository">The repository to scan.</param>
		/// <param name="context">The mutable scan context that accumulates results.</param>
		/// <param name="options">The scan options controlling scan behavior.</param>
		/// <param name="cancellationToken">A token that can be used to cancel the repository scan.</param>
		private static async Task ScanRepositoryAsync(
			AzureDevOpsClient client, PackageReferenceExtractor extractor,
			GitRepository repository, ScanContext context, ScanOptions options,
			CancellationToken cancellationToken = default)
		{
			// Check for Renovate configuration
			var repoRenovate = await TryReadRenovateConfigAsync(client, repository, options, context.RenovateOverrides);

			try
			{
				var repoFiles = await client.GetRepositoryFilesAsync(repository, options.IncludePackagesConfig);
				var projectFiles = repoFiles.ProjectFiles;
				var managementFiles = repoFiles.ManagementFiles;
				context.TotalProjectFiles += projectFiles.Count;

				if (projectFiles.Count == 0)
				{
					ConsoleWriter.Out.WriteLine($"  No project files found in {repository.Name}");
					return;
				}

				ConsoleWriter.Out.WriteLine($"  Found {projectFiles.Count} project file(s)");

				// Discover CPM files and build per-directory lookup
				var cpmLookup = await BuildCpmLookupAsync(client, repository, managementFiles);
				var projectFilePaths = projectFiles.Select(f => f.Path).ToList();

				foreach (var projectFile in projectFiles)
				{
					cancellationToken.ThrowIfCancellationRequested();

					try
					{
						var refs = await ProcessProjectFileAsync(client, extractor, repository, projectFile, repoRenovate);

						// Merge CPM versions from the nearest Directory.Packages.props for this project
						var cpmResult = ScanHelper.FindNearestCpmResult(projectFile.Path, cpmLookup, normalizeSeparator: true);

						if (cpmResult != null && cpmResult.ManagePackageVersionsCentrally)
						{
							refs = CpmPackageExtractor.MergeCpmVersions(refs, cpmResult.PackageVersions, cpmResult.FilePath);
						}

						context.TempPackageReferences.AddRange(refs);

						if (refs.Count > 0)
						{
							ConsoleWriter.Out.WriteLine($"      Found {refs.Count} package reference(s)");
						}
					}
					catch (Exception ex)
					{
						ConsoleWriter.Out.WriteLine($"      Warning: Failed to process {projectFile.Path}: {ex.Message}");
					}
				}

				// Process packages.config files (opt-in via --include-packages-config)
				if (options.IncludePackagesConfig)
				{
					await ProcessPackagesConfigFilesAsync(client, repository, managementFiles, projectFilePaths, extractor, repoRenovate, context);
				}
			}
			catch (Exception ex)
			{
				ConsoleWriter.Out.WriteLine($"  Warning: Failed to scan repository {repository.Name}: {ex.Message}");
			}
		}

		/// <summary>
		/// Reads and parses all <c>Directory.Packages.props</c> files from the management files,
		/// returning a list of parse results keyed by their directory path. This supports
		/// repositories with multiple CPM files in different subtrees.
		/// </summary>
		/// <param name="client">The Azure DevOps client used to read CPM file contents.</param>
		/// <param name="repository">The repository that contains the CPM files.</param>
		/// <param name="managementFiles">The repository management files to inspect.</param>
		/// <returns>A list of parsed CPM results keyed by file path.</returns>
		private static async Task<List<CpmPackageExtractor.CpmParseResult>> BuildCpmLookupAsync(
			AzureDevOpsClient client, GitRepository repository,
			List<Microsoft.TeamFoundation.SourceControl.WebApi.GitItem> managementFiles)
		{
			var cpmFiles = managementFiles
				.Where(f => Path.GetFileName(f.Path).Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase))
				.ToList();

			if (cpmFiles.Count == 0)
			{
				return [];
			}

			var results = new List<CpmPackageExtractor.CpmParseResult>();

			foreach (var cpmFile in cpmFiles)
			{
				try
				{
					var content = await client.GetFileContentAsync(repository, cpmFile);

					if (string.IsNullOrWhiteSpace(content))
					{
						continue;
					}

					var result = CpmPackageExtractor.Parse(content);

					results.Add(result with { FilePath = cpmFile.Path });
				}
				catch (Exception ex)
				{
					ConsoleWriter.Out.Yellow().WriteLine($"      Warning: Failed to process {cpmFile.Path}: {ex.Message}");
					ConsoleWriter.Out.ResetColor();
				}
			}

			var activeCpmCount = results.Count(r => r.ManagePackageVersionsCentrally);
			if (activeCpmCount > 0)
			{
				var totalPackages = results.Where(r => r.ManagePackageVersionsCentrally).Sum(r => r.PackageVersions.Count);
				ConsoleWriter.Out.WriteLine($"  CPM detected ({activeCpmCount} active file(s), {totalPackages} centrally managed package(s))");
			}

			return results;
		}

		/// <summary>
		/// Processes all <c>packages.config</c> files found in the repository,
		/// associating each with its co-located project file.
		/// </summary>
	 /// <param name="client">The Azure DevOps client used to read repository content.</param>
		/// <param name="repository">The repository that contains the files.</param>
		/// <param name="managementFiles">The repository management files to inspect.</param>
		/// <param name="projectFilePaths">The project file paths used to find co-located projects.</param>
		/// <param name="extractor">The package reference extractor.</param>
		/// <param name="repoRenovate">The repository Renovate overrides, if available.</param>
		/// <param name="context">The mutable scan context that accumulates results.</param>
		private static async Task ProcessPackagesConfigFilesAsync(
			AzureDevOpsClient client, GitRepository repository,
			List<Microsoft.TeamFoundation.SourceControl.WebApi.GitItem> managementFiles,
			List<string> projectFilePaths, PackageReferenceExtractor extractor,
			RenovateOverrides? repoRenovate, ScanContext context)
		{
			var pkgConfigFiles = managementFiles
				.Where(f => Path.GetFileName(f.Path).Equals("packages.config", StringComparison.OrdinalIgnoreCase))
				.ToList();

			foreach (var pkgConfigFile in pkgConfigFiles)
			{
				try
				{
					var associatedProject = PackagesConfigExtractor.FindColocatedProjectFile(pkgConfigFile.Path, projectFilePaths);

					if (associatedProject == null)
					{
						Logger.Debug($"packages.config at {pkgConfigFile.Path} has no co-located project file, skipping");
						continue;
					}

					var content = await client.GetFileContentAsync(repository, pkgConfigFile);
					var refs = PackagesConfigExtractor.Extract(
						content,
						repository.Name,
						associatedProject,
						repository.ProjectReference?.Name ?? "Unknown",
						extractor.GetExclusionList());

					if (repoRenovate != null)
					{
						refs = ApplyRenovateFiltering(refs, repoRenovate, pkgConfigFile.Path);
					}

					// Avoid duplicates: skip packages already extracted from the project file
					var existingPackages = context.TempPackageReferences
						.Where(r => string.Equals(r.ProjectPath, associatedProject, StringComparison.OrdinalIgnoreCase))
						.Select(r => r.PackageName)
						.ToHashSet(StringComparer.OrdinalIgnoreCase);

					var newRefs = refs
						.Where(r => !existingPackages.Contains(r.PackageName))
						.Select(r => r with { PackagesConfigPath = pkgConfigFile.Path })
						.ToList();

					if (newRefs.Count > 0)
					{
						context.TempPackageReferences.AddRange(newRefs);
						ConsoleWriter.Out.WriteLine($"    packages.config: {newRefs.Count} additional package(s) for {associatedProject}");
					}
				}
				catch (Exception ex)
				{
					ConsoleWriter.Out.WriteLine($"      Warning: Failed to process {pkgConfigFile.Path}: {ex.Message}");
				}
			}
		}

		/// <summary>
		/// Attempts to read a Renovate configuration from the repository.
		/// </summary>
		/// <param name="client">The Azure DevOps client used to read repository content.</param>
		/// <param name="repository">The repository to inspect.</param>
		/// <param name="options">The scan options controlling Renovate handling.</param>
		/// <param name="renovateOverrides">The lookup that stores per-repository Renovate overrides.</param>
		/// <returns>The parsed Renovate overrides for the repository, or <see langword="null"/> when none are available.</returns>
		private static async Task<RenovateOverrides?> TryReadRenovateConfigAsync(
			AzureDevOpsClient client, GitRepository repository,
			ScanOptions options, Dictionary<string, RenovateOverrides> renovateOverrides)
		{
			if (options.IgnoreRenovate)
			{
				return null;
			}

			try
			{
				var repoRenovate = await RenovateConfigReader.TryReadFromRepositoryAsync(client, repository);

				if (repoRenovate != null)
				{
					renovateOverrides[repository.Name] = repoRenovate;
					ConsoleWriter.Out.WriteLine($"  Renovate config found ({repoRenovate.IgnoredPackages.Count} ignored, {repoRenovate.DisabledPackages.Count} disabled)");
				}

				return repoRenovate;
			}
			catch (Exception ex)
			{
				Logger.Debug($"Failed to read Renovate config for {repository.Name}: {ex.Message}");

				return null;
			}
		}

		/// <summary>
		/// Processes a single project file: reads content, extracts package references, and applies Renovate filtering.
		/// </summary>
	   /// <param name="client">The Azure DevOps client used to read repository content.</param>
		/// <param name="extractor">The package reference extractor.</param>
		/// <param name="repository">The repository that contains the project file.</param>
		/// <param name="projectFile">The project file to process.</param>
		/// <param name="repoRenovate">The repository Renovate overrides, if available.</param>
		/// <returns>The extracted package references for the project file.</returns>
		private static async Task<List<PackageReferenceExtractor.PackageReference>> ProcessProjectFileAsync(
			AzureDevOpsClient client, PackageReferenceExtractor extractor,
			GitRepository repository, GitItem projectFile, RenovateOverrides? repoRenovate)
		{
			ConsoleWriter.Out.WriteLine($"    Processing: {projectFile.Path}");
			var content = await client.GetFileContentAsync(repository, projectFile);

			if (string.IsNullOrWhiteSpace(content))
			{
				return [];
			}

			var refs = extractor.ExtractPackageReferences(content, repository.Name, projectFile.Path, repository.ProjectReference?.Name);

			// Apply Renovate ignoreDeps filtering
			if (repoRenovate != null)
			{
				refs = ApplyRenovateFiltering(refs, repoRenovate, projectFile.Path);
			}

			return refs;
		}

		/// <summary>
		/// Filters package references by removing packages excluded via Renovate ignoreDeps or packageRules.
		/// </summary>
	   /// <param name="refs">The package references to filter.</param>
		/// <param name="repoRenovate">The Renovate overrides that define excluded packages.</param>
		/// <param name="filePath">The file path used for diagnostic logging.</param>
		/// <returns>The filtered package references.</returns>
		private static List<PackageReferenceExtractor.PackageReference> ApplyRenovateFiltering(
			List<PackageReferenceExtractor.PackageReference> refs, RenovateOverrides repoRenovate, string filePath)
		{
			var beforeCount = refs.Count;
			var filtered = refs.Where(r => !RenovateConfigReader.IsPackageExcluded(r.PackageName, repoRenovate)).ToList();
			var removedCount = beforeCount - filtered.Count;

			if (removedCount > 0)
			{
				Logger.Debug($"Renovate: excluded {removedCount} package(s) via ignoreDeps/packageRules in {filePath}");
			}

			return filtered;
		}

		/// <summary>
		/// Mutable state accumulated during the repository scanning phase.
		/// </summary>
		private sealed class ScanContext
		{
		  /// <summary>
			/// Gets or sets the total number of project files discovered across scanned repositories.
			/// </summary>
			public int TotalProjectFiles { get; set; }

			/// <summary>
			/// Gets the package references accumulated during the scan before enrichment.
			/// </summary>
			public List<PackageReferenceExtractor.PackageReference> TempPackageReferences { get; } = [];

			/// <summary>
			/// Gets the per-repository Renovate overrides discovered during the scan.
			/// </summary>
			public Dictionary<string, RenovateOverrides> RenovateOverrides { get; } = new(StringComparer.OrdinalIgnoreCase);
		}

		/// <summary>
		/// Prints the scan configuration header to the console
		/// </summary>
	  /// <param name="options">The scan options to display.</param>
		private static void PrintScanHeader(ScanOptions options)
		{
			var config = options.Config;

			var c = ConsoleWriter.Out
				.WriteLine("Finding Package References in Azure DevOps")
				.WriteLine("=========================================")
				.WriteLine($"Organization: {config.OrganizationUrl}");

			if (!string.IsNullOrEmpty(config.ProjectName))
			{
				c.WriteLine($"Project: {config.ProjectName}");
			}
			else
			{
				c.WriteLine("Project: All projects");
			}

			c.WriteLine($"Max repositories: {config.MaxRepositories}")
				.WriteLine($"Include archived: {config.IncludeArchivedRepositories}")
				.WriteLine($"Resolve NuGet info: {options.ResolveNuGet}");

			if (options.ResolveNuGet)
			{
				PrintNuGetFeedConfig(options);
			}

			// Display version warning configuration
			if (options.VersionWarningConfig != null && options.VersionWarningConfig.DefaultLevel != VersionWarningLevel.None)
			{
				c.WriteLine($"Version warning level: {options.VersionWarningConfig.DefaultLevel}");

				if (options.VersionWarningConfig.PackageRules?.Any() == true)
				{
					c.WriteLine($"Package-specific rules: {options.VersionWarningConfig.PackageRules.Count} configured");
				}
			}

			if (options.PinnedPackages?.Any() == true)
			{
				c.WriteLine($"Pinned packages: {options.PinnedPackages.Count} configured");

				foreach (var p in options.PinnedPackages)
				{
					var ver = p.Version ?? "(current)";
					c.WriteLine($"  - {p.PackageName} @ {ver}");
				}
			}

			PrintPackageExclusionConfig(options.ExclusionList);

			c.WriteLine()
				.WriteLine("Project File Exclusion Configuration:")
				.WriteLine($"  Case sensitive: {config.CaseSensitiveProjectFilters}");

			if (config.ExcludeProjectPatterns.Any())
			{
				c.WriteLine($"  Excluded patterns: {string.Join(", ", config.ExcludeProjectPatterns)}");
			}
			else
			{
				c.WriteLine("  No project file exclusions configured");
			}

			PrintRepositoryConfig(config);
		}

		/// <summary>
		/// Prints NuGet feed and authentication configuration to the console.
		/// </summary>
		/// <param name="options">The scan options containing feed configuration.</param>
		private static void PrintNuGetFeedConfig(ScanOptions options)
		{
			if (options.Feeds?.Any() == true)
			{
				ConsoleWriter.Out.WriteLine("NuGet feeds:");

				foreach (var f in options.Feeds)
				{
					ConsoleWriter.Out.WriteLine($"  - {f.Name}: {f.Url}");
				}
			}
			else
			{
				ConsoleWriter.Out.WriteLine("NuGet feeds:")
					.WriteLine("  - NuGet.org: https://api.nuget.org/v3/index.json");
			}

			if (options.FeedAuth?.Any() == true)
			{
				ConsoleWriter.Out.WriteLine($"Feed authentication configured for {options.FeedAuth.Count} feed(s)");
			}
		}

		/// <summary>
		/// Prints package exclusion configuration to the console.
		/// </summary>
	   /// <param name="exclusionList">The package exclusion configuration to display.</param>
		private static void PrintPackageExclusionConfig(PackageReferenceExtractor.ExclusionList exclusionList)
		{
			ConsoleWriter.Out.WriteLine()
				.WriteLine("Package Exclusion Configuration:")
				.WriteLine($"  Case sensitive: {exclusionList.CaseSensitive}");

			if (exclusionList.ExcludedPrefixes.Any())
			{
				ConsoleWriter.Out.WriteLine($"  Excluded prefixes: {string.Join(", ", exclusionList.ExcludedPrefixes)}");
			}

			if (exclusionList.ExcludedPackages.Any())
			{
				ConsoleWriter.Out.WriteLine($"  Excluded packages: {string.Join(", ", exclusionList.ExcludedPackages)}");
			}

			if (exclusionList.ExcludedPatterns.Any())
			{
				ConsoleWriter.Out.WriteLine($"  Excluded patterns: {string.Join(", ", exclusionList.ExcludedPatterns)}");
			}

			if (!exclusionList.ExcludedPrefixes.Any() && !exclusionList.ExcludedPackages.Any() && !exclusionList.ExcludedPatterns.Any())
			{
				ConsoleWriter.Out.WriteLine("  No package exclusions configured");
			}
		}

		/// <summary>
		/// Prints repository include/exclude configuration to the console.
		/// </summary>
		/// <param name="config">The Azure DevOps configuration to display.</param>
		private static void PrintRepositoryConfig(AzureDevOpsConfig config)
		{
			ConsoleWriter.Out.WriteLine()
				.WriteLine("Repository Configuration:");

			if (config.IncludeRepositories.Any())
			{
				ConsoleWriter.Out.WriteLine($"  Include list ({config.IncludeRepositories.Count}): {string.Join(", ", config.IncludeRepositories)}");
			}

			if (config.ExcludeRepositories.Any())
			{
				ConsoleWriter.Out.WriteLine($"  Excluded patterns: {string.Join(", ", config.ExcludeRepositories)}");
			}

			if (!config.IncludeRepositories.Any() && !config.ExcludeRepositories.Any())
			{
				ConsoleWriter.Out.WriteLine("  No repository filters configured");
			}

			ConsoleWriter.Out.WriteLine();
		}

		/// <summary>
		/// Prints the scan summary statistics to the console
		/// </summary>
	   /// <param name="processedRepos">The number of repositories processed.</param>
		/// <param name="totalProjectFiles">The total number of project files discovered.</param>
		/// <param name="totalReferences">The total number of package references discovered.</param>
		/// <param name="options">The scan options that controlled the scan.</param>
		/// <param name="nugetResolver">The NuGet resolver used during the scan, if any.</param>
		private static void PrintScanSummary(
			int processedRepos,
			int totalProjectFiles,
			int totalReferences,
			ScanOptions options,
			NuGetPackageResolver? nugetResolver)
		{
			var c = ConsoleWriter.Out
				.WriteLine()
				.WriteLine(new string('=', 80))
				.WriteLine("SCAN SUMMARY")
				.WriteLine(new string('=', 80))
				.WriteLine($"Repositories processed: {processedRepos}")
				.WriteLine($"Total project files found: {totalProjectFiles}")
				.WriteLine($"Total package references found: {totalReferences}");

			if (options.ResolveNuGet && nugetResolver != null)
			{
				var (_, foundOnNuGet, notFound) = nugetResolver.GetCacheStats();
				c.WriteLine($"Packages resolved from feeds: {foundOnNuGet} found, {notFound} not found");
			}

			c.WriteLine()
				.WriteLine(new string('=', 80))
				.WriteLine("PACKAGE REFERENCES")
				.WriteLine(new string('=', 80));
		}
	}
}