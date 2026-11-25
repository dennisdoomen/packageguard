using System.Linq;
using System.Text.Json;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PackageGuard.Core.Package;
using PackageGuard.Core.Policy;
using PackageGuard.Core.Risk;

namespace PackageGuard.Specs;

[TestClass]
public class RiskSarifReportWriterSpecs
{
    private static PackageInfo CreatePackage(string name, string version, double riskScore, string feedUrl = "https://nuget.org") =>
        new()
        {
            Name = name,
            Version = version,
            Source = "nuget",
            SourceUrl = feedUrl,
            RiskScore = riskScore,
            RiskDimensions = new RiskDimensions()
        };

    private static PolicyViolation CreateViolation(string packageId, string version, bool isWarning, string reason = "violates policy",
        string feedUrl = "https://nuget.org") =>
        new()
        {
            PackageId = packageId,
            Version = version,
            License = "MIT",
            Projects = ["app.csproj"],
            FeedName = "nuget",
            FeedUrl = feedUrl,
            Reason = reason,
            IsWarning = isWarning
        };

    [TestMethod]
    public void A_policy_violation_below_the_risk_score_threshold_still_gets_its_own_sarif_result()
    {
        // Arrange
        PackageInfo package = CreatePackage("Contoso.Low", "1.0.0", riskScore: 5);
        PolicyViolation violation = CreateViolation("Contoso.Low", "1.0.0", isWarning: false, reason: "matches deny list package entry");

        // Act
        using JsonDocument sarif = JsonDocument.Parse(
            RiskSarifReportWriter.BuildSarif("app.csproj", [package], [violation]));

        // Assert
        JsonElement[] results = sarif.RootElement.GetProperty("runs")[0].GetProperty("results").EnumerateArray().ToArray();
        JsonElement result = results.Should().ContainSingle().Subject;
        result.GetProperty("ruleId").GetString().Should().Be("packageguard/policy-violation");
        result.GetProperty("level").GetString().Should().Be("error");
        result.GetProperty("message").GetProperty("text").GetString().Should().Contain("matches deny list package entry");
    }

    [TestMethod]
    public void A_risk_scored_package_without_a_matching_violation_does_not_also_get_a_policy_violation_result()
    {
        // Arrange
        PackageInfo package = CreatePackage("Contoso.Medium", "1.0.0", riskScore: 45);

        // Act
        using JsonDocument sarif = JsonDocument.Parse(RiskSarifReportWriter.BuildSarif("app.csproj", [package]));

        // Assert
        JsonElement[] results = sarif.RootElement.GetProperty("runs")[0].GetProperty("results").EnumerateArray().ToArray();
        results.Should().ContainSingle().Which.GetProperty("ruleId").GetString().Should().Be("packageguard/risk-medium");
    }

    [TestMethod]
    public void A_high_risk_package_stays_an_error_when_only_some_of_its_matching_violations_are_warnings()
    {
        // Arrange
        PackageInfo package = CreatePackage("Contoso.High", "1.0.0", riskScore: 75);
        PolicyViolation[] violations =
        [
            CreateViolation("Contoso.High", "1.0.0", isWarning: true),
            CreateViolation("Contoso.High", "1.0.0", isWarning: false)
        ];

        // Act
        using JsonDocument sarif = JsonDocument.Parse(RiskSarifReportWriter.BuildSarif("app.csproj", [package], violations));

        // Assert
        JsonElement result = sarif.RootElement.GetProperty("runs")[0].GetProperty("results").EnumerateArray().Should().ContainSingle().Subject;
        result.GetProperty("level").GetString().Should().Be("error");
    }

    [TestMethod]
    public void A_high_risk_package_is_downgraded_to_a_warning_only_when_every_matching_violation_is_a_warning()
    {
        // Arrange
        PackageInfo package = CreatePackage("Contoso.High", "1.0.0", riskScore: 75);
        PolicyViolation violation = CreateViolation("Contoso.High", "1.0.0", isWarning: true);

        // Act
        using JsonDocument sarif = JsonDocument.Parse(RiskSarifReportWriter.BuildSarif("app.csproj", [package], [violation]));

        // Assert
        JsonElement result = sarif.RootElement.GetProperty("runs")[0].GetProperty("results").EnumerateArray().Should().ContainSingle().Subject;
        result.GetProperty("level").GetString().Should().Be("warning");
    }

    [TestMethod]
    public void A_violation_for_the_same_name_and_version_on_a_different_feed_does_not_downgrade_the_result()
    {
        // Arrange
        PackageInfo package = CreatePackage("Contoso.High", "1.0.0", riskScore: 75, feedUrl: "https://nuget.org");
        PolicyViolation violation = CreateViolation("Contoso.High", "1.0.0", isWarning: true, feedUrl: "https://otherfeed.example/index.json");

        // Act
        using JsonDocument sarif = JsonDocument.Parse(RiskSarifReportWriter.BuildSarif("app.csproj", [package], [violation]));

        // Assert: the risk-score result for the nuget.org package is unaffected by a warning raised against a
        // same-named package on a different feed, which instead gets reported as its own policy-violation result.
        JsonElement[] results = sarif.RootElement.GetProperty("runs")[0].GetProperty("results").EnumerateArray().ToArray();
        results.Should().HaveCount(2);
        results.Single(result => result.GetProperty("ruleId").GetString() == "packageguard/risk-high")
            .GetProperty("level").GetString().Should().Be("error");
        results.Single(result => result.GetProperty("ruleId").GetString() == "packageguard/policy-violation")
            .GetProperty("level").GetString().Should().Be("warning");
    }
}
