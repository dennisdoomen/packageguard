using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PackageGuard.Core.Package;
using PackageGuard.Core.Policy;
using PackageGuard.Core.Risk;

namespace PackageGuard.Specs.Risk;

[TestClass]
public class RiskAnalysisPipelineSpecs
{
    private static PackageInfo CreateUsedPackage(string name, string version, double riskScore, params string[] projects)
    {
        var package = new PackageInfo { Name = name, Version = version, RiskScore = riskScore };
        foreach (string project in projects)
        {
            package.TrackAsUsedInProject(project);
        }

        return package;
    }

    [TestMethod]
    public void An_error_level_denial_from_one_referencing_project_is_not_hidden_by_a_warning_from_another()
    {
        // Arrange: project A only warns on a lower risk score, project B denies (at error severity) a package
        // that exceeds a higher threshold. The same package exceeds both.
        var warningOnlyPolicy = new ProjectPolicy
        {
            DenyList = { MaxOverallRisk = 50, MaxOverallRiskSeverity = PolicySeverity.Warning }
        };
        var errorPolicy = new ProjectPolicy
        {
            DenyList = { MaxOverallRisk = 70 }
        };

        var pipeline = new RiskAnalysisPipeline(NullLogger.Instance, projectPath =>
            projectPath == "A.csproj" ? warningOnlyPolicy : errorPolicy);

        PackageInfo package = CreateUsedPackage("Contoso.Shared", "1.0.0", riskScore: 80, "A.csproj", "B.csproj");

        // Act
        PolicyViolation[] violations = pipeline.EvaluateRiskBasedViolations([package]);

        // Assert
        violations.Should().ContainSingle();
        violations[0].IsWarning.Should().BeFalse();
    }

    [TestMethod]
    public void A_package_stays_a_warning_when_every_referencing_project_only_warns_about_it()
    {
        // Arrange
        var warningOnlyPolicy = new ProjectPolicy
        {
            DenyList = { MaxOverallRisk = 50, MaxOverallRiskSeverity = PolicySeverity.Warning }
        };

        var pipeline = new RiskAnalysisPipeline(NullLogger.Instance, _ => warningOnlyPolicy);

        PackageInfo package = CreateUsedPackage("Contoso.Shared", "1.0.0", riskScore: 80, "A.csproj", "B.csproj");

        // Act
        PolicyViolation[] violations = pipeline.EvaluateRiskBasedViolations([package]);

        // Assert
        violations.Should().ContainSingle();
        violations[0].IsWarning.Should().BeTrue();
    }
}
