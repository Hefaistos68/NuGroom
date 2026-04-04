using NuGroom.ADO;
using NuGroom.Configuration;
using NuGroom.Nuget;

using System.Text;

namespace NuGroom.Workflows
{
	/// <summary>
	/// Executes the Central Package Management migration workflow: reads project files,
	/// generates <c>Directory.Packages.props</c>, removes inline versions, and pushes
	/// the result as a feature branch with a pull request.
	/// </summary>
	internal static class CpmMigrationWorkflow
	{
		/// <summary>
		/// Runs the CPM migration for all repositories that contain scanned package references.
		/// </summary>
		/// <param name="config">Azure DevOps connection configuration.</param>
		/// <param name="references">All scanned package references with resolved metadata.</param>
		/// <param name="perProject">
		/// When <c>true</c>, creates a <c>Directory.Packages.props</c> per project instead of per repository.
		/// </param>
		/// <param name="updateConfig">
		/// Optional update configuration for branching, dry-run, and PR settings.
		/// When <c>null</c>, changes are applied. Use <c>--dry-run</c> to preview.
		/// </param>
		public static async Task ExecuteAsync(
			AzureDevOpsConfig config,
			List<PackageReferenceExtractor.PackageReference> references,
			bool perProject,
			UpdateConfig? updateConfig,
			CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(config);
			ArgumentNullException.ThrowIfNull(references);

			var effectiveUpdateConfig = UpdateConfig.GetEffective(updateConfig);

			var isDryRun = effectiveUpdateConfig.DryRun;

			// Filter to only references with explicit versions from project files
			var eligibleRefs = references
				.Where(r => r.SourceKind == PackageSourceKind.ProjectFile && r.Version != null)
				.ToList();

			if (eligibleRefs.Count == 0)
			{
				ConsoleWriter.Out.Yellow().WriteLine("No eligible package references found for CPM migration.").ResetColor();
				return;
			}

			// Group references by repository
			var repoGroups = eligibleRefs
				.GroupBy(r => r.RepositoryName, StringComparer.OrdinalIgnoreCase);

			using var client = new AzureDevOpsClient(config);
			var repositories = await client.GetRepositoriesAsync();
			var repoLookup = repositories.ToDictionary(r => r.Name, r => r, StringComparer.OrdinalIgnoreCase);

			foreach (var repoGroup in repoGroups)
			{
				cancellationToken.ThrowIfCancellationRequested();

				var repoName = repoGroup.Key;

				if (!repoLookup.TryGetValue(repoName, out var repository))
				{
					ConsoleWriter.Out.Yellow().WriteLine($"Warning: Repository '{repoName}' not found, skipping CPM migration.").ResetColor();
					continue;
				}

				try
				{
					await MigrateRepositoryAsync(client, repository, perProject, isDryRun, updateConfig, cancellationToken);
				}
				catch (Exception ex)
				{
					ConsoleWriter.Out.Red().WriteLine($"Error migrating repository '{repoName}': {ex.Message}").ResetColor();
				}
			}
		}

		/// <summary>
		/// Migrates a single repository to Central Package Management.
		/// </summary>
		private static async Task MigrateRepositoryAsync(
			AzureDevOpsClient client,
			Microsoft.TeamFoundation.SourceControl.WebApi.GitRepository repository,
			bool perProject,
			bool isDryRun,
			UpdateConfig? updateConfig,
			CancellationToken cancellationToken = default)
		{
			ConsoleWriter.Out.WriteLine($"\nMigrating repository '{repository.Name}' to Central Package Management...");

			// Resolve source branch
			var sourceBranch = await ResolveSourceBranchAsync(client, repository, updateConfig, cancellationToken);

			if (sourceBranch == null)
			{
				return;
			}

			// Enumerate all project files from the source branch so that the file list
			// matches the branch being migrated. GetProjectFilesAsync already respects
			// repository and project exclusion/inclusion rules.
			var projectFiles = await client.GetProjectFilesAsync(repository, sourceBranch.Value.RefName);
			var projectContents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

			foreach (var projectFile in projectFiles)
			{
				cancellationToken.ThrowIfCancellationRequested();

				try
				{
					var content = await client.GetFileContentFromBranchAsync(repository, projectFile.Path, sourceBranch.Value.RefName);

					if (!string.IsNullOrWhiteSpace(content))
					{
						projectContents[projectFile.Path] = content;
					}
					else
					{
						ConsoleWriter.Out.Yellow().WriteLine($"  Warning: Could not read {projectFile.Path}, skipping.").ResetColor();
					}
				}
				catch (Exception ex)
				{
					ConsoleWriter.Out.Yellow().WriteLine($"  Warning: Failed to read {projectFile.Path}: {ex.Message}").ResetColor();
				}
			}

			if (projectContents.Count == 0)
			{
				ConsoleWriter.Out.Yellow().WriteLine("  No project files could be read. Skipping.").ResetColor();
				return;
			}

			// Extract all package references from the project contents without any
			// package exclusion filters so that every package is included in the CPM migration.
			var extractor = new PackageReferenceExtractor(PackageReferenceExtractor.ExclusionList.CreateEmpty());
			var allReferences = new List<PackageReferenceExtractor.PackageReference>();

			foreach (var (projectPath, content) in projectContents)
			{
				allReferences.AddRange(extractor.ExtractPackageReferences(content, repository.Name, projectPath));
			}

			// Discover existing Directory.Packages.props files so that the migration
			// merges with them instead of overwriting their content.
			var existingPropsContents = await DiscoverExistingPropsAsync(
				client, repository, sourceBranch.Value.RefName, projectContents.Keys, perProject);

			// Generate migration
			var result = CpmMigrationGenerator.Migrate(allReferences, projectContents, perProject, existingPropsContents);

			// Print warnings for version conflicts
			foreach (var conflict in result.Conflicts)
			{
				Logger.Warning(
					$"Version conflict: package '{conflict.PackageName}' in project '{conflict.ProjectPath}' " +
					$"uses version {conflict.OverrideVersion} (VersionOverride) while central version is {conflict.CentralVersion}");
			}

			// Print summary
			var newFiles = result.FileChanges.Count(f => f.IsNew);
			var modifiedFiles = result.FileChanges.Count(f => !f.IsNew);
			ConsoleWriter.Out.WriteLine($"  CPM migration plan: {newFiles} new file(s), {modifiedFiles} modified file(s), {result.Conflicts.Count} version conflict(s)");

			if (isDryRun)
			{
				PrintDryRunSummary(result);
				return;
			}

			// Push changes
			var fileChanges = result.FileChanges.ToDictionary(f => f.FilePath, f => f.Content, StringComparer.OrdinalIgnoreCase);

			if (fileChanges.Count == 0)
			{
				ConsoleWriter.Out.WriteLine("  No effective changes to push.");
				return;
			}

			var targetBranch = await ResolveTargetBranchAsync(client, repository, updateConfig, cancellationToken);

			if (targetBranch == null)
			{
				var targetBranchName = DeriveTargetBranchName(updateConfig, repository);

				if (targetBranchName == null)
				{
					ConsoleWriter.Out.Yellow().WriteLine("  Could not determine target branch name. Skipping.").ResetColor();

					return;
				}

				ConsoleWriter.Out.WriteLine($"  Target branch not found, creating '{targetBranchName}' from source branch...");
				targetBranch = await client.CreateBranchAsync(repository, sourceBranch.Value.ObjectId, targetBranchName);
				ConsoleWriter.Out.Green().WriteLine($"  Created target branch: {targetBranch.Value.RefName}").ResetColor();
			}

			var now = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
			var featureBranch = $"feature/migrate-to-cpm-{now}";
			var commitMessage = "chore: migrate to Central Package Management (Directory.Packages.props)";

			var newFilePaths = result.FileChanges
					.Where(f => f.IsNew)
					.Select(f => f.FilePath)
					.ToHashSet(StringComparer.OrdinalIgnoreCase);

			var (branchRef, _) = await client.CreateBranchAndPushAsync(
				repository, sourceBranch.Value.ObjectId, featureBranch, fileChanges, commitMessage, newFilePaths);

			ConsoleWriter.Out.Green().WriteLine($"  Created branch: {branchRef}").ResetColor();

			var prDescription = BuildPrDescription(result, perProject);

			var pr = await client.CreatePullRequestAsync(
				repository,
				branchRef,
				targetBranch.Value.RefName,
				commitMessage,
				prDescription,
				reviewers: null);

			ConsoleWriter.Out.Green().WriteLine($"  Created PR #{pr.PullRequestId}: {commitMessage}").ResetColor();
		}

		/// <summary>
		/// Resolves the source branch from the repository.
		/// </summary>
		private static async Task<(string RefName, string ObjectId)?> ResolveSourceBranchAsync(
			AzureDevOpsClient client,
			Microsoft.TeamFoundation.SourceControl.WebApi.GitRepository repository,
			UpdateConfig? updateConfig,
			CancellationToken cancellationToken = default)
		{
			cancellationToken.ThrowIfCancellationRequested();

			var sourcePattern = updateConfig?.SourceBranchPattern ?? updateConfig?.TargetBranchPattern;

			if (!string.IsNullOrEmpty(sourcePattern))
			{
				var branch = await client.FindLatestBranchAsync(repository, sourcePattern);

				if (branch == null)
				{
					ConsoleWriter.Out.Yellow().WriteLine($"  No source branch matching '{sourcePattern}' found. Skipping.").ResetColor();
				}

				return branch;
			}

			var defaultBranch = await client.GetDefaultBranchAsync(repository);

			if (defaultBranch == null)
			{
				ConsoleWriter.Out.Yellow().WriteLine($"  Could not resolve default branch for '{repository.Name}'. Skipping.").ResetColor();
			}

			return defaultBranch;
		}

		/// <summary>
		/// Resolves the target branch for the pull request.
		/// </summary>
		private static async Task<(string RefName, string ObjectId)?> ResolveTargetBranchAsync(
			AzureDevOpsClient client,
			Microsoft.TeamFoundation.SourceControl.WebApi.GitRepository repository,
			UpdateConfig? updateConfig,
			CancellationToken cancellationToken = default)
		{
			cancellationToken.ThrowIfCancellationRequested();

			if (!string.IsNullOrEmpty(updateConfig?.TargetBranchPattern))
			{
				var branch = await client.FindLatestBranchAsync(repository, updateConfig.TargetBranchPattern);

				if (branch == null)
				{
					ConsoleWriter.Out.Yellow().WriteLine($"  No target branch matching '{updateConfig.TargetBranchPattern}' found. Skipping.").ResetColor();
				}

				return branch;
			}

			var defaultBranch = await client.GetDefaultBranchAsync(repository);

			if (defaultBranch == null)
			{
				ConsoleWriter.Out.Yellow().WriteLine($"  Could not resolve default branch for '{repository.Name}'. Skipping.").ResetColor();
			}

			return defaultBranch;
		}

		/// <summary>
		/// Discovers existing <c>Directory.Packages.props</c> files from the source branch
		/// by enumerating the repository item tree once, avoiding per-path probes that would
		/// spam warnings for paths that do not exist.
		/// </summary>
		private static async Task<Dictionary<string, string>> DiscoverExistingPropsAsync(
			AzureDevOpsClient client,
			Microsoft.TeamFoundation.SourceControl.WebApi.GitRepository repository,
			string branchRefName,
			IEnumerable<string> projectPaths,
			bool perProject)
		{
			var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

			var managementFiles = await client.GetPackageManagementFilesAsync(repository, branchRefName);

			var propsFiles = managementFiles
				.Where(f => Path.GetFileName(f.Path)
					.Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase))
				.ToList();

			if (propsFiles.Count == 0)
			{
				return result;
			}

			// Build a set of relevant directories to limit which props files we read
			var relevantDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "/" };

			if (perProject)
			{
				foreach (var projectPath in projectPaths)
				{
					var normalized = projectPath.Replace('\\', '/');
					var lastSlash = normalized.LastIndexOf('/');

					if (lastSlash >= 0)
					{
						relevantDirs.Add(normalized[..lastSlash]);
					}
				}
			}

			foreach (var propsFile in propsFiles)
			{
				var dir = Path.GetDirectoryName(propsFile.Path)?.Replace('\\', '/') ?? "/";

				if (!relevantDirs.Contains(dir))
				{
					continue;
				}

				try
				{
					var content = await client.GetFileContentFromBranchAsync(repository, propsFile.Path, branchRefName);

					if (!string.IsNullOrWhiteSpace(content))
					{
						var key = propsFile.Path.TrimStart('/');
						result[key] = content;
						Logger.Info($"  Found existing {key}");
					}
				}
				catch (Exception ex)
				{
					ConsoleWriter.Out.Yellow().WriteLine($"  Warning: Failed to read {propsFile.Path}: {ex.Message}").ResetColor();
				}
			}

			return result;
		}

		/// <summary>
		/// Derives a target branch name for auto-creation when the target branch does not exist.
		/// Returns <c>null</c> when the name cannot be determined (e.g. wildcard pattern).
		/// </summary>
		private static string? DeriveTargetBranchName(UpdateConfig? updateConfig, Microsoft.TeamFoundation.SourceControl.WebApi.GitRepository repository)
		{
			if (!string.IsNullOrEmpty(updateConfig?.TargetBranchPattern) && !updateConfig.TargetBranchPattern.Contains('*'))
			{
				return updateConfig.TargetBranchPattern;
			}

			if (!string.IsNullOrEmpty(repository.DefaultBranch))
			{
				return repository.DefaultBranch.Replace("refs/heads/", "");
			}

			return null;
		}

		/// <summary>
		/// Prints a dry-run summary of the planned CPM migration changes.
		/// </summary>
		private static void PrintDryRunSummary(CpmMigrationResult result)
		{
			ConsoleWriter.Out.Yellow().WriteLine("  DRY RUN — no changes will be made.").ResetColor();

			foreach (var change in result.FileChanges)
			{
				var action = change.IsNew ? "CREATE" : "MODIFY";
				ConsoleWriter.Out.WriteLine($"    [{action}] {change.FilePath}");
			}

			ConsoleWriter.Out.Yellow()
				.WriteLine($"  Would create 1 feature branch and 1 pull request.")
				.WriteLine("  Run without --dry-run to apply changes.")
				.ResetColor();
		}

		/// <summary>
		/// Builds a markdown description for the CPM migration pull request.
		/// </summary>
		private static string BuildPrDescription(CpmMigrationResult result, bool perProject)
		{
			var sb = new StringBuilder();
			sb.AppendLine("## Central Package Management Migration");
			sb.AppendLine();
			sb.AppendLine("This PR migrates the repository to use Central Package Management (CPM).");

			if (perProject)
			{
				sb.AppendLine("A `Directory.Packages.props` file is created alongside each project.");
			}
			else
			{
				sb.AppendLine("A single `Directory.Packages.props` file is created at the repository root.");
			}

			sb.AppendLine();

			if (result.Conflicts.Count > 0)
			{
				sb.AppendLine("### Version Conflicts");
				sb.AppendLine();
				sb.AppendLine("| Package | Project | Override Version | Central Version |");
				sb.AppendLine("|---------|---------|------------------|-----------------|");

				foreach (var conflict in result.Conflicts)
				{
					sb.AppendLine($"| {conflict.PackageName} | {conflict.ProjectPath} | {conflict.OverrideVersion} | {conflict.CentralVersion} |");
				}

				sb.AppendLine();
			}

			sb.AppendLine("### File Changes");
			sb.AppendLine();

			foreach (var change in result.FileChanges)
			{
				var action = change.IsNew ? "📄 New" : "✏️ Modified";
				sb.AppendLine($"- {action}: `{change.FilePath}`");
			}

			return sb.ToString();
		}
	}
}
