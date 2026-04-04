using NuGroom.Nuget;

using Shouldly;

namespace NuGroom.Tests
{
    [TestFixture]
    public class ListVulnerabilitiesParsingTests
    {
        [Test]
        public void WhenListVulnerabilitiesFlagThenPropertyIsTrue()
        {
            var result = CommandLineParser.Parse(["--paths", ".", "--list-vulnerabilities"]);

            result.ListVulnerabilities.ShouldBeTrue();
        }

        [Test]
        public void WhenNoListVulnerabilitiesFlagThenPropertyIsFalse()
        {
            var result = CommandLineParser.Parse(["--paths", "."]);

            result.ListVulnerabilities.ShouldBeFalse();
        }

        [Test]
        public void WhenListVulnerabilitiesWithAdoArgsThenPropertyIsTrue()
        {
            var result = CommandLineParser.Parse([
                "-o", "https://dev.azure.com/testorg",
                "-t", "testtoken",
                "--list-vulnerabilities"
            ]);

            result.ListVulnerabilities.ShouldBeTrue();
            result.Config.ShouldNotBeNull();
        }

        [Test]
        public void WhenListVulnerabilitiesWithSkipVulnThenBothAreHonored()
        {
            var result = CommandLineParser.Parse(["--paths", ".", "--list-vulnerabilities", "--skip-vuln"]);

            result.ListVulnerabilities.ShouldBeTrue();
            result.VulnerabilityConfig.ShouldNotBeNull();
            result.VulnerabilityConfig!.OsvEnabled.ShouldBeFalse();
        }

        [Test]
        public void WhenListVulnerabilitiesWithExportPathThenExportPathIsSet()
        {
            var result = CommandLineParser.Parse([
                "--paths", ".",
                "--list-vulnerabilities",
                "--export-vulnerabilities", "vuln-report.json"
            ]);

            result.ListVulnerabilities.ShouldBeTrue();
            result.ExportVulnerabilitiesPath.ShouldBe("vuln-report.json");
        }

        [Test]
        public void WhenDefaultParseResultThenListVulnerabilitiesIsFalse()
        {
            var result = new ParseResult();

            result.ListVulnerabilities.ShouldBeFalse();
        }
    }
}
