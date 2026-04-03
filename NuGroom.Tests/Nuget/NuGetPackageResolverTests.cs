using System.Reflection;

using Moq;

using NuGet.Packaging.Core;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;

using NuGroom.Nuget;

using NUnit.Framework;
using Shouldly;

namespace NuGroom.Tests.Nuget
{
	[TestFixture]
	public class NuGetPackageResolverTests
	{
		[TestCase("2.0.0", "1.0.0", "major")]
		[TestCase("1.2.0", "1.1.0", "minor")]
		[TestCase("1.1.1", "1.1.0", "patch")]
		[TestCase("1.0.0", "1.0.0", "none")]
		[TestCase("1.0.0", null, "unknown")]
		[TestCase("invalid", "1.0.0", "unknown")]
		public void GetVersionDifference_ReturnsExpectedResult(string? v1, string? v2, string expected)
		{
			var result = NuGetPackageResolver.GetVersionDifference(v1, v2);

			result.ShouldBe(expected);
		}

		[Test]
		public async Task WhenMinAgeDaysSetThenVersionsNewerThanCutoffAreSkipped()
		{
			var resolver = CreateResolverWithFakeMetadata(minAgeDays: 30);

			var result = await resolver.ResolvePackageAsync("TestPackage");

			result.LatestVersion.ShouldBe("2.0.0");
		}

		[Test]
		public async Task WhenMinAgeDaysNotSetThenNewestVersionIsSelected()
		{
			var resolver = CreateResolverWithFakeMetadata(minAgeDays: null);

			var result = await resolver.ResolvePackageAsync("TestPackage");

			result.LatestVersion.ShouldBe("3.0.0");
		}

		[Test]
		public async Task WhenAgeFilteredLatestHasVulnerabilitiesThenBypassesToNewerSafeVersion()
		{
			var resolver = CreateResolverWithVulnerableMetadata(minAgeDays: 30, vulnerableVersions: ["2.0.0"]);

			var result = await resolver.ResolvePackageAsync("TestPackage");

			// v2.0.0 (45 days old) would be the age-filtered latest, but it has a vulnerability.
			// The resolver should bypass the age filter and pick v3.0.0 (newest non-vulnerable version).
			result.LatestVersion.ShouldBe("3.0.0");
		}

		[Test]
		public async Task WhenAgeFilteredLatestIsCleanThenAgeFilterIsRespected()
		{
			var resolver = CreateResolverWithVulnerableMetadata(minAgeDays: 30, vulnerableVersions: ["1.0.0"]);

			var result = await resolver.ResolvePackageAsync("TestPackage");

			// v2.0.0 (45 days old) is the age-filtered latest and has no vulnerabilities,
			// so the age filter is respected normally.
			result.LatestVersion.ShouldBe("2.0.0");
			result.UnfilteredLatestVersion.ShouldBe("3.0.0");
		}

		[Test]
		public async Task WhenAgeFilterBypassedThenUnfilteredLatestVersionIsNull()
		{
			var resolver = CreateResolverWithVulnerableMetadata(minAgeDays: 30, vulnerableVersions: ["2.0.0"]);

			var result = await resolver.ResolvePackageAsync("TestPackage");

			// When bypass happens and v3.0.0 is selected, the latest IS the unfiltered latest,
			// so UnfilteredLatestVersion should be null (no difference).
			result.UnfilteredLatestVersion.ShouldBeNull();
		}

		/// <summary>
		/// Creates a <see cref="NuGetPackageResolver"/> with injected fake NuGet metadata
		/// containing five versions of "TestPackage" published at different ages.
		/// </summary>
		private static NuGetPackageResolver CreateResolverWithFakeMetadata(int? minAgeDays)
		{
			var fakeVersions = new (string Version, int DaysAgo)[]
			{
				("3.0.0", 5),
				("2.1.0", 15),
				("2.0.0", 45),
				("1.1.0", 90),
				("1.0.0", 180)
			};

			return CreateResolver(minAgeDays, fakeVersions, vulnerableVersions: []);
		}

		/// <summary>
		/// Creates a <see cref="NuGetPackageResolver"/> with injected fake NuGet metadata
		/// where specific versions are marked as having known vulnerabilities.
		/// </summary>
		private static NuGetPackageResolver CreateResolverWithVulnerableMetadata(int? minAgeDays, string[] vulnerableVersions)
		{
			var fakeVersions = new (string Version, int DaysAgo)[]
			{
				("3.0.0", 5),
				("2.1.0", 15),
				("2.0.0", 45),
				("1.1.0", 90),
				("1.0.0", 180)
			};

			return CreateResolver(minAgeDays, fakeVersions, vulnerableVersions);
		}

		/// <summary>
		/// Creates a <see cref="NuGetPackageResolver"/> with injected fake NuGet feed metadata.
		/// </summary>
		private static NuGetPackageResolver CreateResolver(
			int? minAgeDays,
			(string Version, int DaysAgo)[] fakeVersions,
			string[] vulnerableVersions)
		{
			var now = DateTimeOffset.UtcNow;
			var vulnSet = new HashSet<string>(vulnerableVersions, StringComparer.OrdinalIgnoreCase);

			var metadataList = fakeVersions.Select(v =>
			{
				var mock = new Mock<IPackageSearchMetadata>();
				mock.Setup(m => m.Identity).Returns(new PackageIdentity("TestPackage", NuGetVersion.Parse(v.Version)));
				mock.Setup(m => m.Published).Returns(now.AddDays(-v.DaysAgo));
				mock.Setup(m => m.IsListed).Returns(true);
				mock.Setup(m => m.Description).Returns($"TestPackage v{v.Version}");
				mock.Setup(m => m.Authors).Returns("TestAuthor");
				mock.Setup(m => m.Tags).Returns("test");

				if (vulnSet.Contains(v.Version))
				{
					var vuln = new PackageVulnerabilityMetadata(
						new Uri("https://example.com/advisory/1"), 2);
					mock.Setup(m => m.Vulnerabilities).Returns(new[] { vuln });
				}
				else
				{
					mock.Setup(m => m.Vulnerabilities).Returns((IEnumerable<PackageVulnerabilityMetadata>?)null);
				}

				return mock.Object;
			}).ToList();

			return InjectFakeMetadata(minAgeDays, metadataList);
		}

		/// <summary>
		/// Injects a mock <see cref="SourceRepository"/> returning the given metadata
		/// into a new <see cref="NuGetPackageResolver"/> instance via reflection.
		/// </summary>
		private static NuGetPackageResolver InjectFakeMetadata(int? minAgeDays, List<IPackageSearchMetadata> metadataList)
		{
			var mockMetadataResource = new Mock<PackageMetadataResource>();
			mockMetadataResource.Setup(r => r.GetMetadataAsync(
					"TestPackage",
					false,
					false,
					It.IsAny<SourceCacheContext>(),
					It.IsAny<NuGet.Common.ILogger>(),
					It.IsAny<CancellationToken>()))
				.ReturnsAsync(metadataList);

			var mockProvider = new Mock<INuGetResourceProvider>();
			mockProvider.Setup(p => p.ResourceType).Returns(typeof(PackageMetadataResource));
			mockProvider.Setup(p => p.Name).Returns("TestMetadataProvider");
			mockProvider.Setup(p => p.Before).Returns([]);
			mockProvider.Setup(p => p.After).Returns([]);
			mockProvider.Setup(p => p.TryCreate(It.IsAny<SourceRepository>(), It.IsAny<CancellationToken>()))
				.ReturnsAsync(Tuple.Create<bool, INuGetResource>(true, mockMetadataResource.Object));

			var packageSource = new NuGet.Configuration.PackageSource("https://test.example/v3/index.json", "TestFeed");
			var sourceRepo = new SourceRepository(packageSource, new[] { mockProvider.Object });

			var resolver = new NuGetPackageResolver(feeds: [], minAgeDays: minAgeDays);

			var reposField = typeof(NuGetPackageResolver).GetField("_repositories", BindingFlags.NonPublic | BindingFlags.Instance)!;
			var repos = (List<(string, SourceRepository)>)reposField.GetValue(resolver)!;
			repos.Clear();
			repos.Add(("TestFeed", sourceRepo));

			return resolver;
		}
	}
}
