using NuGroom.Configuration;
using NuGroom.Nuget;
using NuGroom.Workflows;

using Shouldly;

namespace NuGroom.Tests.Workflows
{
	[TestFixture]
	public class ScanHelperTests
	{
		[Test]
		public void WhenOsvDisabledThenBuildVulnerabilityAggregatorReturnsNull()
		{
			var config = new VulnerabilityConfig
			{
				OsvEnabled = false,
				CacheEnabled = false
			};

			var aggregator = ScanHelper.BuildVulnerabilityAggregator(config);

			aggregator.ShouldBeNull();
		}

		[Test]
		public void WhenOsvEnabledWithDefaultBaseUrlThenBuildVulnerabilityAggregatorReturnsAggregator()
		{
			var config = new VulnerabilityConfig
			{
				OsvEnabled = true,
				CacheEnabled = false,
				OsvBaseUrl = null
			};

			using var aggregator = ScanHelper.BuildVulnerabilityAggregator(config);

			aggregator.ShouldNotBeNull();
		}

		[Test]
		public void WhenOsvEnabledWithValidAbsoluteBaseUrlThenBuildVulnerabilityAggregatorReturnsAggregator()
		{
			var config = new VulnerabilityConfig
			{
				OsvEnabled = true,
				CacheEnabled = false,
				OsvBaseUrl = "https://example.test/osv/"
			};

			using var aggregator = ScanHelper.BuildVulnerabilityAggregator(config);

			aggregator.ShouldNotBeNull();
		}

		[Test]
		public void WhenOsvEnabledWithInvalidBaseUrlThenBuildVulnerabilityAggregatorReturnsNull()
		{
			var config = new VulnerabilityConfig
			{
				OsvEnabled = true,
				CacheEnabled = false,
				OsvBaseUrl = "not-a-valid-uri"
			};

			var aggregator = ScanHelper.BuildVulnerabilityAggregator(config);

			aggregator.ShouldBeNull();
		}

		[Test]
		public void WhenNormalizeSeparatorEnabledThenFindNearestCpmResultMatchesAdoPath()
		{
			var nearest = new CpmPackageExtractor.CpmParseResult(
				ManagePackageVersionsCentrally: true,
				PackageVersions: [],
				FilePath: "/repo/src/Directory.Packages.props");
			var root = new CpmPackageExtractor.CpmParseResult(
				ManagePackageVersionsCentrally: true,
				PackageVersions: [],
				FilePath: "/repo/Directory.Packages.props");

			var result = ScanHelper.FindNearestCpmResult(
				"/repo/src/app/MyApp.csproj",
				[root, nearest],
				normalizeSeparator: true);

			result.ShouldBeSameAs(nearest);
		}

		[Test]
		public void WhenNormalizeSeparatorDisabledThenFindNearestCpmResultMatchesLocalPath()
		{
			var nearest = new CpmPackageExtractor.CpmParseResult(
				ManagePackageVersionsCentrally: true,
				PackageVersions: [],
				FilePath: @"C:\repo\src\Directory.Packages.props");
			var root = new CpmPackageExtractor.CpmParseResult(
				ManagePackageVersionsCentrally: true,
				PackageVersions: [],
				FilePath: @"C:\repo\Directory.Packages.props");

			var result = ScanHelper.FindNearestCpmResult(
				@"C:\repo\src\app\MyApp.csproj",
				[root, nearest]);

			result.ShouldBeSameAs(nearest);
		}
	}
}