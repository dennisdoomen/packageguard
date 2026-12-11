using System;
using System.Threading;
using FluentAssertions;
using JetBrains.Annotations;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Spectre.Console;
using Spectre.Console.Cli;

namespace PackageGuard.Specs;

[TestClass]
public class AnalyzeCommandSettingsSpecs
{
    [TestMethod]
    public void Bare_report_risk_flag_enables_risk_reporting_without_an_explicit_path()
    {
        var settings = new AnalyzeCommandSettings
        {
            ReportRiskOption = new FlagValue<string> { IsSet = true }
        };

        settings.ReportRisk.Should().BeTrue();
        settings.GetReportRiskPath().Should().BeNull();
        settings.ToCoreSettings().ReportRisk.Should().BeTrue();
    }

    [TestMethod]
    public void Report_risk_flag_exposes_an_explicitly_provided_path()
    {
        var settings = new AnalyzeCommandSettings
        {
            ReportRiskOption = new FlagValue<string> { IsSet = true, Value = @"C:\temp\risk.html" }
        };

        settings.ReportRisk.Should().BeTrue();
        settings.GetReportRiskPath().Should().Be(@"C:\temp\risk.html");
    }

    [TestMethod]
    public void Report_risk_path_is_null_when_the_flag_was_never_set()
    {
        var settings = new AnalyzeCommandSettings();

        settings.ReportRisk.Should().BeFalse();
        settings.GetReportRiskPath().Should().BeNull();
    }

    [TestMethod]
    [DataRow(new[] { "--report-risk" }, null)]
    [DataRow(new[] { "--report-risk", @"C:\temp\risk.html" }, @"C:\temp\risk.html")]
    [DataRow(new[] { "--report-risk=C:\\temp\\risk.html" }, @"C:\temp\risk.html")]
    [DataRow(new[] { "--reportrisk", @"C:\temp\risk.html" }, @"C:\temp\risk.html")]
    public void Spectre_binds_the_optional_report_risk_path_from_the_command_line(string[] args, string expectedPath)
    {
        var app = new CommandApp<CapturingCommand>();
        app.Configure(configurator => configurator.PropagateExceptions());

        CapturingCommand.LastSettings = null;
        app.Run(args);

        AnalyzeCommandSettings settings = CapturingCommand.LastSettings;
        settings.Should().NotBeNull();
        settings.ReportRisk.Should().BeTrue();
        settings.GetReportRiskPath().Should().Be(expectedPath);
    }

    [TestMethod]
    [DoNotParallelize]
    public void The_deny_as_warning_environment_variable_downgrades_denials_when_the_flag_is_absent()
    {
        // Arrange
        var app = new CommandApp<CapturingCommand>();
        app.Configure(configurator => configurator.PropagateExceptions());
        string originalValue = Environment.GetEnvironmentVariable("PACKAGEGUARD_DENY_AS_WARNING");
        Environment.SetEnvironmentVariable("PACKAGEGUARD_DENY_AS_WARNING", "true");

        try
        {
            // Act
            app.Run([]);

            // Assert
            CapturingCommand.LastSettings.TreatDenyAsWarning.Should().BeTrue();
        }
        finally
        {
            Environment.SetEnvironmentVariable("PACKAGEGUARD_DENY_AS_WARNING", originalValue);
        }
    }

    [TestMethod]
    [DoNotParallelize]
    public void The_github_api_key_is_taken_from_the_environment_when_the_option_is_absent()
    {
        // Arrange
        var app = new CommandApp<CapturingCommand>();
        app.Configure(configurator => configurator.PropagateExceptions());
        string originalValue = Environment.GetEnvironmentVariable("GITHUB_API_KEY");
        Environment.SetEnvironmentVariable("GITHUB_API_KEY", "key-from-environment");

        try
        {
            // Act
            app.Run([]);

            // Assert
            CapturingCommand.LastSettings.GitHubApiKey.Should().Be("key-from-environment");
        }
        finally
        {
            Environment.SetEnvironmentVariable("GITHUB_API_KEY", originalValue);
        }
    }

    /// <summary>
    /// A no-op command used to capture the <see cref="AnalyzeCommandSettings"/> that Spectre.Console.Cli bound
    /// from the command line, so the actual parsing behavior of <see cref="AnalyzeCommandSettings.ReportRiskOption"/>
    /// can be verified end-to-end. Instantiated by <see cref="CommandApp{TDefaultCommand}"/> via reflection.
    /// </summary>
    [UsedImplicitly]
    private sealed class CapturingCommand : Command<AnalyzeCommandSettings>
    {
        public static AnalyzeCommandSettings LastSettings { get; set; }

        public override int Execute(CommandContext context, AnalyzeCommandSettings settings, CancellationToken cancellationToken)
        {
            LastSettings = settings;
            return 0;
        }
    }

    [TestMethod]
    [DataRow("cyclonedx")]
    [DataRow("CycloneDX")]
    [DataRow("spdx")]
    [DataRow("SPDX")]
    public void Accepts_a_recognized_sbom_format_when_an_output_path_is_given(string format)
    {
        var settings = new AnalyzeCommandSettings { Sbom = format, SbomOutput = "bom.json" };

        settings.Validate().Successful.Should().BeTrue();
    }

    [TestMethod]
    public void Rejects_an_unrecognized_sbom_format()
    {
        var settings = new AnalyzeCommandSettings { Sbom = "bogus", SbomOutput = "bom.json" };

        ValidationResult result = settings.Validate();

        result.Successful.Should().BeFalse();
        result.Message.Should().Contain("--sbom");
    }

    [TestMethod]
    public void Requires_an_output_path_when_sbom_is_specified()
    {
        var settings = new AnalyzeCommandSettings { Sbom = "cyclonedx" };

        ValidationResult result = settings.Validate();

        result.Successful.Should().BeFalse();
        result.Message.Should().Contain("--sbom-output");
    }

    [TestMethod]
    public void Rejects_an_explicit_config_path_that_does_not_exist()
    {
        var settings = new AnalyzeCommandSettings { ConfigPath = "does-not-exist.json" };

        ValidationResult result = settings.Validate();

        result.Successful.Should().BeFalse();
        result.Message.Should().Contain("does-not-exist.json").And.Contain("--config-path");
    }

    [TestMethod]
    public void Does_not_require_an_sbom_format_or_output_path_when_sbom_generation_is_not_requested()
    {
        var settings = new AnalyzeCommandSettings();

        settings.Validate().Successful.Should().BeTrue();
    }
}
