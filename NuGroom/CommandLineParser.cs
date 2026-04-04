using NuGroom.ADO;
using NuGroom.Configuration;
using NuGroom.Nuget;

namespace NuGroom
{
	/// <summary>
	/// Represents the result of parsing command line arguments.
	/// A null <see cref="Config"/> indicates a parse error, help request, or local-mode scan (when <see cref="LocalPaths"/> is populated).
	/// </summary>
	public sealed record ParseResult
	{
		/// <summary>Azure DevOps connection configuration. Null for errors, help, or local-mode scans.</summary>
		public AzureDevOpsConfig? Config { get; init; }

		/// <summary>Package prefixes/patterns to exclude from scanning.</summary>
		public PackageReferenceExtractor.ExclusionList ExclusionList { get; init; } = PackageReferenceExtractor.ExclusionList.CreateDefault();

		/// <summary>Whether to resolve package metadata from NuGet feeds.</summary>
		public bool ResolveNuGet { get; init; } = true;

		/// <summary>Whether to display detailed package information.</summary>
		public bool ShowDetailedInfo { get; init; }

		/// <summary>Whether to ignore Renovate-managed packages.</summary>
		public bool IgnoreRenovate { get; init; }

		/// <summary>NuGet feed sources for package resolution.</summary>
		public List<Feed> Feeds { get; init; } = [];

		/// <summary>File path for exporting package data.</summary>
		public string? ExportPackagesPath { get; init; }

		/// <summary>File path for exporting warning data.</summary>
		public string? ExportWarningsPath { get; init; }

		/// <summary>File path for exporting recommendation data.</summary>
		public string? ExportRecommendationsPath { get; init; }

		/// <summary>File path for exporting SBOM data.</summary>
		public string? ExportSbomPath { get; init; }

		/// <summary>Output format for exported data.</summary>
		public ExportFormat ExportFormat { get; init; } = Configuration.ExportFormat.Json;

		/// <summary>Credentials for authenticated NuGet feeds.</summary>
		public List<FeedAuth> FeedAuth { get; init; } = [];

		/// <summary>Configuration for version warning thresholds.</summary>
		public VersionWarningConfig? VersionWarningConfig { get; init; }

		/// <summary>Configuration for automated package updates.</summary>
		public UpdateConfig? UpdateConfig { get; init; }

		/// <summary>Configurations for cross-repository package synchronization.</summary>
		public List<SyncConfig> SyncConfigs { get; init; } = [];

		/// <summary>File path for exporting vulnerability data.</summary>
		public string? ExportVulnerabilitiesPath { get; init; }

		/// <summary>Whether to include legacy packages.config files in scanning.</summary>
		public bool IncludePackagesConfig { get; init; }

		/// <summary>Whether to migrate projects to Central Package Management.</summary>
		public bool MigrateToCpm { get; init; }

		/// <summary>Whether to process projects individually rather than aggregating.</summary>
		public bool PerProject { get; init; }

		/// <summary>Configuration for vulnerability scanning sources and thresholds.</summary>
		public VulnerabilityConfig? VulnerabilityConfig { get; init; }

		/// <summary>Local filesystem paths to scan instead of Azure DevOps repositories.</summary>
		public List<string>? LocalPaths { get; init; }

		/// <summary>Glob patterns for excluding projects from scanning.</summary>
		public List<string>? ExcludeProjectPatterns { get; init; }

		/// <summary>Glob patterns for including only matching projects.</summary>
		public List<string>? IncludeProjectPatterns { get; init; }

		/// <summary>Whether project filter patterns are case-sensitive.</summary>
		public bool CaseSensitiveProjectFilters { get; init; }

		/// <summary>Minimum age in days for a package version before it is considered for updates.</summary>
		public int? MinAgeDays { get; init; }

		/// <summary>Whether to only scan for vulnerabilities and report them without making any changes.</summary>
		public bool ListVulnerabilities { get; init; }
	}

	/// <summary>
	/// Parses and validates command line arguments and optional configuration files
	/// to produce a consolidated <see cref="ParseResult"/>.
	/// </summary>
	internal static class CommandLineParser
	{
		/// <summary>
		/// Holds intermediate state during command line argument parsing
		/// </summary>
		private sealed class CliParsingState
		{
			public string? Organization { get; set; }
			public string? Token { get; set; }
			public string? Project { get; set; }
			public int MaxRepos { get; set; } = 100;
			public bool? IncludeArchived { get; set; }
			public bool? ResolveNuGet { get; set; }
			public bool? ShowDetailedInfo { get; set; }
			public List<Feed> Feeds { get; } = new();
			public string? ExportPackagesPath { get; set; }
			public string? ExportWarningsPath { get; set; }
			public string? ExportRecommendationsPath { get; set; }
			public string? ExportSbomPath { get; set; }
			public string? ExportVulnerabilitiesPath { get; set; }
			public ExportFormat? ExportFormat { get; set; }
			public string? ConfigPath { get; set; }
			public List<FeedAuth> FeedAuth { get; } = new();
			public VersionWarningConfig? VersionWarningConfig { get; set; }
			public List<string> ExcludePrefixes { get; } = new();
			public List<string> ExcludePackages { get; } = new();
			public List<string> ExcludePatterns { get; } = new();
			public List<string> ExcludeProjectPatterns { get; } = new();
			public List<string> IncludeProjectPatterns { get; } = new();
			public List<string> ExcludeRepositories { get; } = new();
			public List<string> IncludeRepositories { get; } = new();
			public bool? NoDefaultExclusions { get; set; }
			public bool? CaseSensitive { get; set; }
			public bool? CaseSensitiveProjectFilters { get; set; }
			public int CliFeedCounter { get; set; }
			public UpdateConfig? UpdateConfig { get; set; }
			public bool? IgnoreRenovate { get; set; }
			public bool RequestedDryRun { get; set; }
			public bool DryRunExplicit { get; set; }
			public bool UpdateScopeExplicit { get; set; }
			public bool TagCommitsExplicit { get; set; }
			public bool FeatureBranchExplicit { get; set; }
			public bool SourceBranchExplicit { get; set; }
			public bool TargetBranchExplicit { get; set; }
			public bool SourcePackagesOnlyExplicit { get; set; }
			public bool NoIncrementalPrsExplicit { get; set; }
			public bool? IncludePackagesConfig { get; set; }
			public List<SyncConfig> SyncConfigs { get; } = new();
			public VersionIncrementConfig? VersionIncrement { get; set; }
			public bool VersionIncrementExplicit { get; set; }
			public bool MigrateToCpm { get; set; }
			public bool PerProject { get; set; }
			public VulnerabilityConfig? VulnerabilityConfig { get; set; }
			public List<string> LocalPaths { get; } = new();
			public int? MinAgeDays { get; set; }
			public bool ListVulnerabilities { get; set; }
		}

		private static UpdateConfig EnsureUpdateConfig(CliParsingState state, bool markRequested = false)
		{
			state.UpdateConfig ??= new UpdateConfig();

			if (markRequested)
			{
				state.UpdateConfig.IsRequested = true;
			}

			return state.UpdateConfig;
		}

		/// <summary>
		/// Parses command line arguments and optional configuration file producing a consolidated parse result.
		/// Validates required parameters and applies exclusion settings.
		/// </summary>
		/// <param name="args">Command line arguments.</param>
		/// <returns>A <see cref="ParseResult"/> containing parsed configuration and options, or Config = null on error.</returns>
		public static ParseResult Parse(string[] args)
		{
			if (args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
			{
				ShowHelp();

				return CreateEmptyParseResult();
			}

			var state = new CliParsingState();

			ExtractConfigPath(args, state);

			var fileConfig = LoadConfigFileIfSpecified(state.ConfigPath);

			ParseCommandLineArguments(args, state);

			// --dry-run always takes priority over --update-references regardless of argument order
			if (state.RequestedDryRun && state.UpdateConfig != null)
			{
				state.UpdateConfig.DryRun = true;
			}

			if (fileConfig != null)
			{
				ApplyConfigFileDefaults(fileConfig, state);
			}

			var exclusionList = BuildExclusionList(state);

			var validationResult = ValidateRequiredParameters(state, exclusionList);

			if (validationResult != null)
			{
				return validationResult;
			}

			return BuildSuccessfulParseResult(state, exclusionList);
		}

		/// <summary>
		/// Creates an empty parse result with default values (used for help display and errors)
		/// </summary>
		private static ParseResult CreateEmptyParseResult()
		{
			return new ParseResult
			{
				Config = null,
				ExclusionList = PackageReferenceExtractor.ExclusionList.CreateDefault(),
				ResolveNuGet = true,
				ShowDetailedInfo = false,
				IgnoreRenovate = false,
				Feeds = new List<Feed>(),
				ExportPackagesPath = null,
				ExportWarningsPath = null,
				ExportRecommendationsPath = null,
				ExportSbomPath = null,
				ExportFormat = Configuration.ExportFormat.Json,
				FeedAuth = new List<FeedAuth>(),
				VersionWarningConfig = null,
				UpdateConfig = null,
				SyncConfigs = new List<SyncConfig>()
			};
		}

		/// <summary>
		/// Extracts the config file path from command line arguments if present
		/// </summary>
		private static void ExtractConfigPath(string[] args, CliParsingState state)
		{
			for (int i = 0; i < args.Length; i++)
			{
				if (args[i].Equals("--config", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
				{
					state.ConfigPath = args[i + 1];
					break;
				}
			}
		}

		/// <summary>
		/// Loads configuration from file if path is specified
		/// </summary>
		private static ToolConfig? LoadConfigFileIfSpecified(string? configPath)
		{
			if (configPath == null)
			{
				return null;
			}

			try
			{
				var fileConfig = ConfigLoader.Load(configPath);
				Console.WriteLine($"Loaded config file: {configPath}");

				return fileConfig;
			}
			catch (Exception ex)
			{
				Console.WriteLine($"Warning: Failed to load config file '{configPath}': {ex.Message}");

				return null;
			}
		}

		/// <summary>
		/// Parses all command line arguments and populates the state object
		/// </summary>
		private static void ParseCommandLineArguments(string[] args, CliParsingState state)
		{
			for (int i = 0; i < args.Length; i++)
			{
				switch (args[i].ToLower())
				{
					case "--organization":
					case "-o":
						if (i + 1 < args.Length)
						{
							state.Organization = args[++i];
						}

						break;

					case "--token":
					case "-t":
						if (i + 1 < args.Length)
						{
							state.Token = args[++i];
						}

						break;

					case "--project":
					case "-p":
						if (i + 1 < args.Length)
						{
							state.Project = args[++i];
						}

						break;

					case "--max-repos":
					case "-m":
						ParseMaxReposArgument(args, ref i, state);
						break;

					case "--include-archived":
					case "-a":
						state.IncludeArchived = true;
						break;

					case "--exclude-archived":
						state.IncludeArchived = false;
						break;

					case "--exclude-prefix":
						if (i + 1 < args.Length)
						{
							state.ExcludePrefixes.Add(args[++i]);
						}

						break;

					case "--exclude-package":
						if (i + 1 < args.Length)
						{
							state.ExcludePackages.Add(args[++i]);
						}

						break;

					case "--exclude-pattern":
						if (i + 1 < args.Length)
						{
							state.ExcludePatterns.Add(args[++i]);
						}

						break;

					case "--paths":
						if (i + 1 < args.Length)
						{
							state.LocalPaths.Add(args[++i]);
						}

						break;

					case "--exclude-project":
						if (i + 1 < args.Length)
						{
							state.ExcludeProjectPatterns.Add(args[++i]);
						}

						break;

					case "--include-project":
						if (i + 1 < args.Length)
						{
							state.IncludeProjectPatterns.Add(args[++i]);
						}

						break;

					case "--exclude-repo":
						if (i + 1 < args.Length)
						{
							state.ExcludeRepositories.Add(args[++i]);
						}

						break;

					case "--include-repo":
						if (i + 1 < args.Length)
						{
							state.IncludeRepositories.Add(args[++i]);
						}

						break;

					case "--no-default-exclusions":
						state.NoDefaultExclusions = true;
						break;

					case "--case-sensitive":
						state.CaseSensitive = true;
						break;

					case "--case-sensitive-project":
						state.CaseSensitiveProjectFilters = true;
						break;

					case "--skip-nuget":
						state.ResolveNuGet = false;
						break;

					case "--resolve-nuget":
						state.ResolveNuGet = true;
						break;

					case "--include-packages-config":
						state.IncludePackagesConfig = true;
						break;

					case "--detailed":
					case "-d":
						state.ShowDetailedInfo = true;
						break;

					case "--no-detailed":
						state.ShowDetailedInfo = false;
						break;

					case "--debug":
						Logger.EnableDebugLogging = true;
						Logger.Debug("Debug logging enabled via command line");
						break;

					case "--feed":
					case "--nuget-feed":
						ParseFeedArgument(args, ref i, state);
						break;

					case "--export-packages":
						if (i + 1 < args.Length)
						{
							state.ExportPackagesPath = args[++i];
						}
						else
						{
							Console.WriteLine("Warning: --export-packages requires a path.");
						}

						break;

					case "--export-warnings":
						if (i + 1 < args.Length)
						{
							state.ExportWarningsPath = args[++i];
						}
						else
						{
							Console.WriteLine("Warning: --export-warnings requires a path.");
						}

						break;

					case "--export-recommendations":
						if (i + 1 < args.Length)
						{
							state.ExportRecommendationsPath = args[++i];
						}
						else
						{
							Console.WriteLine("Warning: --export-recommendations requires a path.");
						}

						break;

					case "--export-format":
						if (i + 1 < args.Length)
						{
							var formatStr = args[++i];

							if (Enum.TryParse<ExportFormat>(formatStr, ignoreCase: true, out var format))
							{
								state.ExportFormat = format;
							}
							else
							{
								Console.WriteLine($"Warning: Invalid export format '{formatStr}'. Use Json or Csv.");
							}
						}

						break;

					case "--export-sbom":
						if (i + 1 < args.Length)
						{
							state.ExportSbomPath = args[++i];
						}
						else
						{
							Console.WriteLine("Warning: --export-sbom requires a path.");
						}

						break;

					case "--feed-auth":
						ParseFeedAuthArgument(args, ref i, state);
						break;

					case "--config":
						i++;
						break;

					case "--update-references":
						var updateRefsConfig = EnsureUpdateConfig(state, markRequested: true);
						updateRefsConfig.DryRun = false;
						break;

					case "--dry-run":
						var dryRunConfig = EnsureUpdateConfig(state);
						dryRunConfig.DryRun = true;
						state.RequestedDryRun = true;
						state.DryRunExplicit = true;
						break;

					case "--update-scope":
						ParseUpdateScopeArgument(args, ref i, state);
						break;

					case "--source-branch":
						if (i + 1 < args.Length)
						{
							var update = EnsureUpdateConfig(state);
							update.SourceBranchPattern = args[++i];
							state.SourceBranchExplicit = true;
						}

						break;

					case "--target-branch":
						if (i + 1 < args.Length)
						{
							var update = EnsureUpdateConfig(state);
							update.TargetBranchPattern = args[++i];
							state.TargetBranchExplicit = true;
						}

						break;

					case "--feature-branch":
						if (i + 1 < args.Length)
						{
							var update = EnsureUpdateConfig(state);
							update.FeatureBranchName = args[++i];
							state.FeatureBranchExplicit = true;
						}

						break;

					case "--source-packages-only":
						var updateSourceOnly = EnsureUpdateConfig(state);
						updateSourceOnly.SourcePackagesOnly = true;
						state.SourcePackagesOnlyExplicit = true;
						break;

					case "--required-reviewer":
						if (i + 1 < args.Length)
						{
							var update = EnsureUpdateConfig(state);
							update.RequiredReviewers ??= new List<string>();
							update.RequiredReviewers.Add(args[++i]);
						}

						break;

					case "--optional-reviewer":
						if (i + 1 < args.Length)
						{
							var update = EnsureUpdateConfig(state);
							update.OptionalReviewers ??= new List<string>();
							update.OptionalReviewers.Add(args[++i]);
						}

						break;

					case "--tag-commits":
						var updateTag = EnsureUpdateConfig(state);
						updateTag.TagCommits = true;
						state.TagCommitsExplicit = true;
						break;

					case "--no-incremental-prs":
						var updateNoIncr = EnsureUpdateConfig(state);
						updateNoIncr.NoIncrementalPrs = true;
						state.NoIncrementalPrsExplicit = true;
						break;

					case "--ignore-renovate":
						state.IgnoreRenovate = true;
						break;

					case "--sync":
					case "-sync":
						if (i + 1 < args.Length)
						{
							var syncPackage = args[++i];
							string? syncVersion = null;

							if (i + 1 < args.Length && !args[i + 1].StartsWith("-"))
							{
								syncVersion = args[++i];
							}

							state.SyncConfigs.Add(new SyncConfig(syncPackage, syncVersion));
						}
						else
						{
							Console.WriteLine("Error: --sync requires a package name.");
						}

						break;

					case "--increment-project-version":
						EnsureUpdateConfig(state);
						state.VersionIncrement ??= new VersionIncrementConfig();
						state.VersionIncrement.IncrementVersion = true;
						state.VersionIncrementExplicit = true;
						ParseOptionalVersionIncrementScope(args, ref i, state.VersionIncrement);
						break;

					case "--increment-project-assemblyversion":
						EnsureUpdateConfig(state);
						state.VersionIncrement ??= new VersionIncrementConfig();
						state.VersionIncrement.IncrementAssemblyVersion = true;
						state.VersionIncrementExplicit = true;
						ParseOptionalVersionIncrementScope(args, ref i, state.VersionIncrement);
						break;

					case "--increment-project-fileversion":
						EnsureUpdateConfig(state);
						state.VersionIncrement ??= new VersionIncrementConfig();
						state.VersionIncrement.IncrementFileVersion = true;
						state.VersionIncrementExplicit = true;
						ParseOptionalVersionIncrementScope(args, ref i, state.VersionIncrement);
						break;

					case "--increment-project-version-all":
						EnsureUpdateConfig(state);
						state.VersionIncrement ??= new VersionIncrementConfig();
						state.VersionIncrement.EnableAll();
						state.VersionIncrementExplicit = true;
						ParseOptionalVersionIncrementScope(args, ref i, state.VersionIncrement);
						break;

					case "--migrate-to-cpm":
						state.MigrateToCpm = true;
						break;

					case "--per-project":
						state.PerProject = true;
						break;

					case "--skip-vuln":
						state.VulnerabilityConfig ??= new VulnerabilityConfig();
						state.VulnerabilityConfig.OsvEnabled = false;
						break;

					case "--vuln-cache-path":
						if (i + 1 < args.Length)
						{
							state.VulnerabilityConfig ??= new VulnerabilityConfig();
							state.VulnerabilityConfig.CachePath = args[++i];
						}
						else
						{
							Console.WriteLine("Warning: --vuln-cache-path requires a path.");
						}

						break;

					case "--no-vuln-cache":
						state.VulnerabilityConfig ??= new VulnerabilityConfig();
						state.VulnerabilityConfig.CacheEnabled = false;
						break;

					case "--export-vulnerabilities":
							if (i + 1 < args.Length)
							{
								state.ExportVulnerabilitiesPath = args[++i];
							}
							else
							{
								Console.WriteLine("Warning: --export-vulnerabilities requires a path.");
							}

							break;

						case "--list-vulnerabilities":
							state.ListVulnerabilities = true;
							break;

					case "--minage":
						if (i + 1 < args.Length)
						{
							var minAgeStr = args[++i];

							if (int.TryParse(minAgeStr, out var minAgeDays) && minAgeDays > 0)
							{
								state.MinAgeDays = minAgeDays;
							}
							else
							{
								Console.WriteLine($"Error: --minage requires a positive integer (got '{minAgeStr}').");
							}
						}
						else
						{
							Console.WriteLine("Error: --minage requires a number of days.");
						}

						break;

					default:
						Console.WriteLine($"Error: Unknown argument '{args[i]}'");
						ShowHelp();
						break;
				}
			}
		}

		/// <summary>
		/// Parses the --max-repos argument
		/// </summary>
		private static void ParseMaxReposArgument(string[] args, ref int i, CliParsingState state)
		{
			if (i + 1 < args.Length && int.TryParse(args[++i], out var parsed))
			{
				state.MaxRepos = parsed;
			}
			else
			{
				Console.WriteLine("Error: Invalid value for --max-repos.");
			}
		}

		/// <summary>
		/// Parses the --feed argument
		/// </summary>
		private static void ParseFeedArgument(string[] args, ref int i, CliParsingState state)
		{
			if (i + 1 < args.Length)
			{
				var feedUrl = args[++i];
				var feedName = $"CLIFeed{++state.CliFeedCounter}";
				state.Feeds.Add(new Feed(feedName, feedUrl));
			}
		}

		/// <summary>
		/// Parses the --feed-auth argument
		/// </summary>
		private static void ParseFeedAuthArgument(string[] args, ref int i, CliParsingState state)
		{
			if (i + 1 < args.Length)
			{
				var authStr = args[++i];
				var parts = authStr.Split('|');

				if (parts.Length == 3)
				{
					state.FeedAuth.Add(new FeedAuth(parts[0], string.IsNullOrEmpty(parts[1]) ? null : parts[1], parts[2]));
				}
				else
				{
					Console.WriteLine("Warning: --feed-auth format is feedName|username|pat");
				}
			}
		}

		/// <summary>
		/// Parses the --update-scope argument
		/// </summary>
		private static void ParseUpdateScopeArgument(string[] args, ref int i, CliParsingState state)
		{
			if (i + 1 < args.Length)
			{
				var scopeStr = args[++i];

				if (Enum.TryParse<UpdateScope>(scopeStr, ignoreCase: true, out var scope))
				{
					var update = EnsureUpdateConfig(state);
					update.Scope = scope;
					state.UpdateScopeExplicit = true;
				}
				else
				{
					Console.WriteLine($"Warning: Invalid update scope '{scopeStr}'. Use Patch, Minor, or Major.");
				}
			}
		}

		/// <summary>
		/// Parses an optional version increment scope argument following a version increment flag.
		/// If the next argument is a valid <see cref="VersionIncrementScope"/>, it is consumed and applied.
		/// </summary>
		private static void ParseOptionalVersionIncrementScope(string[] args, ref int i, VersionIncrementConfig config)
		{
			if (i + 1 < args.Length && !args[i + 1].StartsWith("-"))
			{
				if (Enum.TryParse<VersionIncrementScope>(args[i + 1], ignoreCase: true, out var scope))
				{
					config.Scope = scope;
					i++;
				}
			}
		}

		/// <summary>
		/// Applies configuration file defaults to CLI parsing state where CLI values were not provided
		/// </summary>
		private static void ApplyConfigFileDefaults(ToolConfig fileConfig, CliParsingState state)
		{
			// Apply config file defaults only where CLI did not set a value (null = not set)
			if (state.Organization == null && fileConfig.Organization != null)
			{
				state.Organization = fileConfig.Organization;
			}

			if (state.Token == null && fileConfig.Token != null)
			{
				state.Token = fileConfig.Token;
			}

			if (state.Project == null && fileConfig.Project != null)
			{
				state.Project = fileConfig.Project;
			}

			if (state.MaxRepos == 100 && fileConfig.MaxRepos.HasValue && fileConfig.MaxRepos.Value > 0)
			{
				state.MaxRepos = fileConfig.MaxRepos.Value;
			}

			if (!state.IncludeArchived.HasValue && fileConfig.IncludeArchived.HasValue)
			{
				state.IncludeArchived = fileConfig.IncludeArchived.Value;
			}

			if (!state.ResolveNuGet.HasValue && fileConfig.ResolveNuGet.HasValue)
			{
				state.ResolveNuGet = fileConfig.ResolveNuGet.Value;
			}

			if (!state.ShowDetailedInfo.HasValue && fileConfig.Detailed.HasValue)
			{
				state.ShowDetailedInfo = fileConfig.Detailed.Value;
			}

			if (!state.NoDefaultExclusions.HasValue && fileConfig.NoDefaultExclusions.HasValue)
			{
				state.NoDefaultExclusions = fileConfig.NoDefaultExclusions.Value;
			}

			if (!state.CaseSensitive.HasValue && fileConfig.CaseSensitive.HasValue)
			{
				state.CaseSensitive = fileConfig.CaseSensitive.Value;
			}

			if (!state.CaseSensitiveProjectFilters.HasValue && fileConfig.CaseSensitiveProjectFilters.HasValue)
			{
				state.CaseSensitiveProjectFilters = fileConfig.CaseSensitiveProjectFilters.Value;
			}

			if (!state.IgnoreRenovate.HasValue && fileConfig.IgnoreRenovate.HasValue)
			{
				state.IgnoreRenovate = fileConfig.IgnoreRenovate.Value;
			}

			if (!state.IncludePackagesConfig.HasValue && fileConfig.IncludePackagesConfig.HasValue)
			{
				state.IncludePackagesConfig = fileConfig.IncludePackagesConfig.Value;
			}

			if (state.ExportPackagesPath == null && fileConfig.ExportPackages != null)
			{
				state.ExportPackagesPath = fileConfig.ExportPackages;
			}

			if (state.ExportWarningsPath == null && fileConfig.ExportWarnings != null)
			{
				state.ExportWarningsPath = fileConfig.ExportWarnings;
			}

			if (state.ExportRecommendationsPath == null && fileConfig.ExportRecommendations != null)
			{
				state.ExportRecommendationsPath = fileConfig.ExportRecommendations;
			}

			if (state.ExportSbomPath == null && fileConfig.ExportSbom != null)
			{
				state.ExportSbomPath = fileConfig.ExportSbom;
			}

			if (!state.ExportFormat.HasValue && fileConfig.ExportFormat.HasValue)
			{
				state.ExportFormat = fileConfig.ExportFormat.Value;
			}

			if (state.VersionWarningConfig == null && fileConfig.VersionWarnings != null)
			{
				state.VersionWarningConfig = fileConfig.VersionWarnings;
			}

			if (state.UpdateConfig == null && fileConfig.Update != null)
			{
				state.UpdateConfig = fileConfig.Update;
				state.UpdateConfig.IsRequested = false;
			}
			else if (state.UpdateConfig != null && fileConfig.Update != null)
			{
				// CLI args created an UpdateConfig (e.g. --source-branch); merge file-only fields
				if (!state.DryRunExplicit)
				{
					state.UpdateConfig.DryRun = fileConfig.Update.DryRun;
				}

				if (!state.UpdateScopeExplicit)
				{
					state.UpdateConfig.Scope = fileConfig.Update.Scope;
				}

				state.UpdateConfig.PinnedPackages ??= fileConfig.Update.PinnedPackages;
				state.UpdateConfig.RequiredReviewers ??= fileConfig.Update.RequiredReviewers;
				state.UpdateConfig.OptionalReviewers ??= fileConfig.Update.OptionalReviewers;

				if (!state.TagCommitsExplicit)
				{
					state.UpdateConfig.TagCommits = fileConfig.Update.TagCommits;
				}

				if (!state.FeatureBranchExplicit)
				{
					state.UpdateConfig.FeatureBranchName = fileConfig.Update.FeatureBranchName;
				}

				if (!state.SourceBranchExplicit)
				{
					state.UpdateConfig.SourceBranchPattern = fileConfig.Update.SourceBranchPattern;
				}

				if (!state.TargetBranchExplicit)
				{
					state.UpdateConfig.TargetBranchPattern = fileConfig.Update.TargetBranchPattern;
				}

				if (!state.SourcePackagesOnlyExplicit)
				{
					state.UpdateConfig.SourcePackagesOnly = fileConfig.Update.SourcePackagesOnly;
				}

				if (!state.NoIncrementalPrsExplicit)
				{
					state.UpdateConfig.NoIncrementalPrs = fileConfig.Update.NoIncrementalPrs;
				}

				if (!state.VersionIncrementExplicit)
				{
					state.UpdateConfig.VersionIncrement = fileConfig.Update.VersionIncrement;
				}
			}

			// Merge list-based settings (additive from config file)
			if (fileConfig.Feeds?.Any() == true)
			{
				foreach (var feed in fileConfig.Feeds)
				{
					if (!state.Feeds.Any(f => f.Name.Equals(feed.Name, StringComparison.OrdinalIgnoreCase)))
					{
						state.Feeds.Add(feed);
					}
				}
			}

			if (fileConfig.FeedAuth?.Any() == true)
			{
				foreach (var auth in fileConfig.FeedAuth)
				{
					if (!state.FeedAuth.Any(a => a.FeedName.Equals(auth.FeedName, StringComparison.OrdinalIgnoreCase)))
					{
						state.FeedAuth.Add(auth);
					}
				}
			}

			if (fileConfig.ExcludePrefixes?.Any() == true)
			{
				state.ExcludePrefixes.AddRange(fileConfig.ExcludePrefixes.Where(p => !state.ExcludePrefixes.Contains(p)));
			}

			if (fileConfig.ExcludePackages?.Any() == true)
			{
				state.ExcludePackages.AddRange(fileConfig.ExcludePackages.Where(p => !state.ExcludePackages.Contains(p)));
			}

			if (fileConfig.ExcludePatterns?.Any() == true)
			{
				state.ExcludePatterns.AddRange(fileConfig.ExcludePatterns.Where(p => !state.ExcludePatterns.Contains(p)));
			}

			if (fileConfig.ExcludeProjectPatterns?.Any() == true)
			{
				state.ExcludeProjectPatterns.AddRange(fileConfig.ExcludeProjectPatterns.Where(p => !state.ExcludeProjectPatterns.Contains(p)));
			}

			// CLI --include-project replaces config-file include patterns rather than merging
			if (fileConfig.IncludeProjectPatterns?.Any() == true && state.IncludeProjectPatterns.Count == 0)
			{
				state.IncludeProjectPatterns.AddRange(fileConfig.IncludeProjectPatterns);
			}

			if (fileConfig.ExcludeRepositories?.Any() == true)
			{
				state.ExcludeRepositories.AddRange(fileConfig.ExcludeRepositories.Where(p => !state.ExcludeRepositories.Contains(p)));
			}

			// CLI --include-repo replaces config-file repositories rather than merging
			if (fileConfig.IncludeRepositories?.Any() == true && state.IncludeRepositories.Count == 0)
			{
				state.IncludeRepositories.AddRange(fileConfig.IncludeRepositories);
			}

			if (state.VulnerabilityConfig == null && fileConfig.Vulnerability != null)
			{
				state.VulnerabilityConfig = fileConfig.Vulnerability;
			}
			else if (state.VulnerabilityConfig != null && fileConfig.Vulnerability != null)
			{
				// CLI set specific overrides (e.g. --skip-vuln); merge remaining fields from file
				var defaultVulnerabilityConfig = new VulnerabilityConfig();

				if (state.VulnerabilityConfig.CachePath == defaultVulnerabilityConfig.CachePath
					&& fileConfig.Vulnerability.CachePath != defaultVulnerabilityConfig.CachePath)
				{
					state.VulnerabilityConfig.CachePath = fileConfig.Vulnerability.CachePath;
				}

				if (state.VulnerabilityConfig.OsvBaseUrl == defaultVulnerabilityConfig.OsvBaseUrl
					&& fileConfig.Vulnerability.OsvBaseUrl != defaultVulnerabilityConfig.OsvBaseUrl)
				{
					state.VulnerabilityConfig.OsvBaseUrl = fileConfig.Vulnerability.OsvBaseUrl;
				}

				if (state.VulnerabilityConfig.CacheTtlHours == defaultVulnerabilityConfig.CacheTtlHours
					&& fileConfig.Vulnerability.CacheTtlHours != defaultVulnerabilityConfig.CacheTtlHours)
				{
					state.VulnerabilityConfig.CacheTtlHours = fileConfig.Vulnerability.CacheTtlHours;
				}

				if (state.VulnerabilityConfig.CacheEnabled == defaultVulnerabilityConfig.CacheEnabled
					&& fileConfig.Vulnerability.CacheEnabled != defaultVulnerabilityConfig.CacheEnabled)
				{
					state.VulnerabilityConfig.CacheEnabled = fileConfig.Vulnerability.CacheEnabled;
				}
			}

			if (state.ExportVulnerabilitiesPath == null && fileConfig.ExportVulnerabilities != null)
			{
				state.ExportVulnerabilitiesPath = fileConfig.ExportVulnerabilities;
			}

			if (!state.MinAgeDays.HasValue && fileConfig.MinAgeDays.HasValue)
			{
				state.MinAgeDays = fileConfig.MinAgeDays.Value;
			}

			// Merge local paths from config file (additive)
			if (fileConfig.Paths?.Any() == true)
			{
				var existing = new HashSet<string>(state.LocalPaths, StringComparer.OrdinalIgnoreCase);

				foreach (var path in fileConfig.Paths)
				{
					if (existing.Add(path))
					{
						state.LocalPaths.Add(path);
					}
				}
			}
		}

		/// <summary>
		/// Builds the package exclusion list from CLI parsing state
		/// </summary>
		private static PackageReferenceExtractor.ExclusionList BuildExclusionList(CliParsingState state)
		{
			var exclusionList = (state.NoDefaultExclusions == true)
				? PackageReferenceExtractor.ExclusionList.CreateEmpty()
				: PackageReferenceExtractor.ExclusionList.CreateDefault();

			exclusionList.CaseSensitive = state.CaseSensitive == true;

			foreach (var prefix in state.ExcludePrefixes)
			{
				exclusionList.AddPrefixExclusion(prefix);
			}

			foreach (var pkg in state.ExcludePackages)
			{
				exclusionList.AddPackageExclusion(pkg);
			}

			foreach (var pat in state.ExcludePatterns)
			{
				exclusionList.AddPatternExclusion(pat);
			}

			return exclusionList;
		}

		/// <summary>
		/// Validates required parameters and returns error parse result if validation fails
		/// </summary>
		private static ParseResult? ValidateRequiredParameters(CliParsingState state, PackageReferenceExtractor.ExclusionList exclusionList)
		{
			// In local mode, ADO credentials are not required
			if (state.LocalPaths.Count == 0)
			{
				if (string.IsNullOrWhiteSpace(state.Organization))
				{
					Console.WriteLine("Error: --organization is required (missing in CLI/config)");
					ShowHelp();

					return CreateErrorParseResult(state, exclusionList);
				}

				if (string.IsNullOrWhiteSpace(state.Token))
				{
					Console.WriteLine("Error: --token is required (missing in CLI/config)");
					ShowHelp();

					return CreateErrorParseResult(state, exclusionList);
				}
			}
			else
			{
				// Validate local paths
				foreach (var path in state.LocalPaths)
				{
					try
					{
						var expanded = Environment.ExpandEnvironmentVariables(path);
						var fullPath = Path.GetFullPath(expanded);

						if (!Directory.Exists(fullPath) && !File.Exists(fullPath))
						{
							Console.WriteLine($"Error: Path not found: '{path}' (expanded: '{fullPath}')");
							return CreateErrorParseResult(state, exclusionList);
						}
					}
					catch (Exception ex)
					{
						Console.WriteLine($"Error: Invalid path '{path}': {ex.Message}");
						return CreateErrorParseResult(state, exclusionList);
					}
				}
			}

			if (state.PerProject && !state.MigrateToCpm)
			{
				Console.WriteLine("Error: --per-project is only valid when --migrate-to-cpm is specified");
				ShowHelp();

				return CreateErrorParseResult(state, exclusionList);
			}

			if (state.LocalPaths.Count > 0)
			{
				var conflictingFlags = new List<string>();

				if (state.SyncConfigs.Count > 0)
				{
					conflictingFlags.Add("--sync");
				}

				if (state.MigrateToCpm)
				{
					conflictingFlags.Add("--migrate-to-cpm");
				}

				if (state.UpdateConfig is { IsRequested: true })
				{
					conflictingFlags.Add("--update-references");
				}

				if (conflictingFlags.Count > 1)
				{
					Console.WriteLine($"Error: {string.Join(", ", conflictingFlags)} are mutually exclusive in local mode");
					ShowHelp();

					return CreateErrorParseResult(state, exclusionList);
				}
			}

			return null;
		}

		/// <summary>
		/// Creates an error parse result with Config set to null
		/// </summary>
		private static ParseResult CreateErrorParseResult(CliParsingState state, PackageReferenceExtractor.ExclusionList exclusionList)
		{
			return new ParseResult
			{
				Config = null,
				ExclusionList = exclusionList,
				ResolveNuGet = state.ResolveNuGet ?? true,
				ShowDetailedInfo = state.ShowDetailedInfo ?? false,
				IgnoreRenovate = state.IgnoreRenovate ?? false,
				Feeds = state.Feeds,
				ExportPackagesPath = state.ExportPackagesPath,
				ExportWarningsPath = state.ExportWarningsPath,
				ExportRecommendationsPath = state.ExportRecommendationsPath,
				ExportSbomPath = state.ExportSbomPath,
				ExportFormat = state.ExportFormat ?? Configuration.ExportFormat.Json,
				FeedAuth = state.FeedAuth,
				VersionWarningConfig = state.VersionWarningConfig,
				UpdateConfig = state.UpdateConfig,
				SyncConfigs = state.SyncConfigs,
				IncludePackagesConfig = state.IncludePackagesConfig ?? false
			};
		}

		/// <summary>
		/// Builds a successful parse result
		/// </summary>
		private static ParseResult BuildSuccessfulParseResult(CliParsingState state, PackageReferenceExtractor.ExclusionList exclusionList)
		{
			AzureDevOpsConfig? azConfig = null;

			if (state.LocalPaths.Count == 0)
			{
				azConfig = new AzureDevOpsConfig
				{
					OrganizationUrl = state.Organization!,
					PersonalAccessToken = state.Token!,
					ProjectName = state.Project,
					MaxRepositories = state.MaxRepos,
					IncludeArchivedRepositories = state.IncludeArchived ?? false,
					ExcludeProjectPatterns = state.ExcludeProjectPatterns,
					IncludeProjectPatterns = state.IncludeProjectPatterns,
					CaseSensitiveProjectFilters = state.CaseSensitiveProjectFilters ?? false,
					ExcludeRepositories = state.ExcludeRepositories,
					IncludeRepositories = state.IncludeRepositories
				};
			}

			// Wire CLI version increment config into UpdateConfig if set explicitly
			if (state.VersionIncrement != null && state.UpdateConfig != null)
			{
				state.UpdateConfig.VersionIncrement = state.VersionIncrement;
			}

			// Add default nuget.org feed if no feeds are specified and resolution is enabled (or default)
			if (state.Feeds.Count == 0 && (state.ResolveNuGet ?? true))
			{
				state.Feeds.Add(new Feed("NuGet.org", "https://api.nuget.org/v3/index.json"));
			}

			return new ParseResult
			{
				Config = azConfig,
				ExclusionList = exclusionList,
				ResolveNuGet = state.ResolveNuGet ?? true,
				ShowDetailedInfo = state.ShowDetailedInfo ?? false,
				IgnoreRenovate = state.IgnoreRenovate ?? false,
				Feeds = state.Feeds,
				ExportPackagesPath = state.ExportPackagesPath,
				ExportWarningsPath = state.ExportWarningsPath,
				ExportRecommendationsPath = state.ExportRecommendationsPath,
				ExportSbomPath = state.ExportSbomPath,
				ExportFormat = state.ExportFormat ?? Configuration.ExportFormat.Json,
				FeedAuth = state.FeedAuth,
				VersionWarningConfig = state.VersionWarningConfig,
				UpdateConfig = state.UpdateConfig,
				SyncConfigs = state.SyncConfigs,
				ExportVulnerabilitiesPath = state.ExportVulnerabilitiesPath,
				IncludePackagesConfig = state.IncludePackagesConfig ?? false,
				MigrateToCpm = state.MigrateToCpm,
				PerProject = state.PerProject,
				VulnerabilityConfig = state.VulnerabilityConfig,
				LocalPaths = state.LocalPaths.Count > 0 ? state.LocalPaths : null,
				ExcludeProjectPatterns = state.ExcludeProjectPatterns.Count > 0 ? state.ExcludeProjectPatterns : null,
				IncludeProjectPatterns = state.IncludeProjectPatterns.Count > 0 ? state.IncludeProjectPatterns : null,
				CaseSensitiveProjectFilters = state.CaseSensitiveProjectFilters ?? false,
				MinAgeDays = state.MinAgeDays,
				ListVulnerabilities = state.ListVulnerabilities
			};
		}

		/// <summary>
		/// Writes help and usage information to the console
		/// </summary>
		private static void ShowHelp()
		{
			Console.WriteLine("Groom Package References in Azure DevOps");
			Console.WriteLine("=====================================");
			Console.WriteLine("Supports configuration via --config path/to/config.json with named feeds and PAT authentication.");
			Console.WriteLine();
			Console.WriteLine("Usage:");
			Console.WriteLine("  NuGroom --config settings.json");
			Console.WriteLine("  NuGroom -o https://dev.azure.com/org -t token --feed https://feed/index.json --feed-auth \"FeedName||pat\"");
			Console.WriteLine("  NuGroom --paths ./src --paths MyApp.csproj");
			Console.WriteLine();
			Console.WriteLine("Options:");
			Console.WriteLine("  --config <path>              Load configuration from JSON file");
			Console.WriteLine("  --paths <path>              Scan local file or folder (repeatable, no Azure DevOps required)");
			Console.WriteLine("  -o, --organization <url>     Azure DevOps organization URL");
			Console.WriteLine("  -t, --token <pat>            Personal Access Token");
			Console.WriteLine("  -p, --project <name>         Project name (optional, scans all projects if not specified)");
			Console.WriteLine("  -m, --max-repos <number>     Maximum number of repositories to scan (default: 100)");
			Console.WriteLine("  -a, --include-archived       Include archived repositories");
			Console.WriteLine("  --resolve-nuget              Resolve NuGet package information (default: true)");
			Console.WriteLine("  --skip-nuget                 Skip NuGet package resolution");
			Console.WriteLine("  --include-packages-config    Include legacy packages.config references in scan");
			Console.WriteLine("  -d, --detailed               Show detailed package information");
			Console.WriteLine("  --debug                      Enable debug logging (automatically enabled when debugger attached)");
			Console.WriteLine("  --feed <url>                 Add NuGet feed URL");
			Console.WriteLine("  --feed-auth <auth>           Feed authentication: feedName|username|pat");
			Console.WriteLine("  --export-packages <path>     Export package results to file (format via --export-format)");
			Console.WriteLine("  --export-warnings <path>     Export version warnings to a separate file");
			Console.WriteLine("  --export-recommendations <path> Export update recommendations to a separate file");
			Console.WriteLine("  --export-format <format>     Export format: Json or Csv (default: Json)");
			Console.WriteLine("  --export-sbom <path>         Export SPDX 3.0.0 SBOM (Software Bill of Materials) as JSON-LD");
			Console.WriteLine();
			Console.WriteLine("Exclusion Options:");
			Console.WriteLine("  --exclude-prefix <prefix>    Exclude packages starting with prefix (repeatable, e.g., Microsoft.)");
			Console.WriteLine("  --exclude-package <name>     Exclude specific package by exact name (repeatable)");
			Console.WriteLine("  --exclude-pattern <regex>    Exclude packages matching regex pattern (repeatable)");
			Console.WriteLine("  --exclude-project <pattern>  Exclude project files matching regex pattern (repeatable)");
			Console.WriteLine("  --include-project <pattern>  Include only project files matching regex pattern (repeatable)");
			Console.WriteLine("  --exclude-repo <pattern>     Exclude repositories matching regex pattern (repeatable)");
			Console.WriteLine("  --include-repo <pattern>     Include only repositories matching regex pattern (repeatable, processed in order)");
			Console.WriteLine("  --no-default-exclusions      Don't exclude Microsoft.* and System.* by default");
			Console.WriteLine("  --case-sensitive             Use case-sensitive package name matching");
			Console.WriteLine("  --case-sensitive-project     Use case-sensitive project file matching");
			Console.WriteLine();
			Console.WriteLine("Update Options:");
			Console.WriteLine("  --update-references          Enable auto-update mode (creates PRs in repo mode, writes files in local mode)");
			Console.WriteLine("  --dry-run                    Show planned updates without making any changes");
			Console.WriteLine("  --update-scope <scope>       Version update scope: Patch, Minor, or Major (default: Patch)");
			Console.WriteLine("  --source-branch <pattern>    Source branch pattern to branch from (default: same as target-branch)");
			Console.WriteLine("  --target-branch <pattern>    Target branch pattern for PRs (default: develop/*)");
			Console.WriteLine("  --feature-branch <name>      Feature branch name prefix (default: feature/update-nuget-references)");
			Console.WriteLine("  --source-packages-only       Only update packages that have source code in scanned repositories");
			Console.WriteLine("  --required-reviewer <email>  Add a required PR reviewer (repeatable, must approve)");
			Console.WriteLine("  --optional-reviewer <email>  Add an optional PR reviewer (repeatable, notified only)");
			Console.WriteLine("  --tag-commits                Create a lightweight git tag on the feature branch commit");
			Console.WriteLine("  --no-incremental-prs         Skip repos that already have open NuGroom PRs (exit with warning)");
			Console.WriteLine("  --ignore-renovate            Skip reading renovate.json from repositories");
			Console.WriteLine("  --minage <days>              Minimum age in days a package version must have before it is considered");
			Console.WriteLine();
			Console.WriteLine("Version Increment Options (applied to projects with updated references):");
			Console.WriteLine("  --increment-project-version [scope]          Increment <Version> (Patch, Minor, or Major; default: Patch)");
			Console.WriteLine("  --increment-project-assemblyversion [scope]  Increment <AssemblyVersion>");
			Console.WriteLine("  --increment-project-fileversion [scope]      Increment <FileVersion>");
			Console.WriteLine("  --increment-project-version-all [scope]      Increment all three version properties");
			Console.WriteLine();
			Console.WriteLine("Sync Options:");
			Console.WriteLine("  --sync <package> [version]   Sync a specific package to a version across all repos (creates PRs)");
			Console.WriteLine("                               If version is omitted, the latest available version is used");
			Console.WriteLine("                               Repeatable: specify multiple --sync flags to sync several packages");
			Console.WriteLine();
			Console.WriteLine("CPM Migration Options:");
			Console.WriteLine("  --migrate-to-cpm             Migrate projects to use Central Package Management (Directory.Packages.props)");
			Console.WriteLine("  --per-project                Create a Directory.Packages.props per project instead of per repository");
			Console.WriteLine("                               (only valid with --migrate-to-cpm)");
			Console.WriteLine();
			Console.WriteLine("Vulnerability Scanning Options:");
			Console.WriteLine("  --list-vulnerabilities       Scan all packages for vulnerabilities and report only if any are found");
			Console.WriteLine("  --skip-vuln                  Disable OSV.dev vulnerability database queries");
			Console.WriteLine("  --no-vuln-cache              Disable local vulnerability cache");
			Console.WriteLine("  --vuln-cache-path <path>     Path for the vulnerability cache file (default: .nugroom/vuln-cache.json)");
			Console.WriteLine("  --export-vulnerabilities <path> Export vulnerability report to a separate file (format via --export-format)");
			Console.WriteLine();
			Console.WriteLine("For detailed help, see README.md");
		}
	}
}