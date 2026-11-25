using System.IO;
using System.Linq;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PackageGuard.Core.CSharp;

namespace PackageGuard.Specs.CSharp;

[TestClass]
public class NuGetSourceMappingCheckerSpecs
{
    private string directory;

    [TestInitialize]
    public void SetUp()
    {
        directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(directory);
    }

    [TestCleanup]
    public void CleanUp() => Directory.Delete(directory, true);

    [TestMethod]
    public void Reports_unmapped_sources_and_their_configuration_files()
    {
        // Arrange
        string configPath = WriteConfig(Sources());

        // Act
        var warnings = new NuGetSourceMappingChecker().Check(directory);

        // Assert
        NuGetSourceWarning warning = warnings.Should().ContainSingle().Subject;
        warning.PublicSource.Should().Be("public");
        warning.OtherSource.Should().Be("private");
        warning.PublicSourceFile.Should().Be(configPath);
        warning.OtherSourceFile.Should().Be(configPath);
        warning.Pattern.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("*", "*", true)]
    [DataRow("Company.*", "company.*", true)]
    [DataRow("Company.Core", "company.core", true)]
    [DataRow("_Équipe.*", "_équipe.*", true)]
    [DataRow("*", "Company.*", false)]
    [DataRow("Company.*", "Company.Core", false)]
    [DataRow("Public.*", "Company.*", false)]
    public void Applies_nuget_mapping_precedence(string publicPattern, string privatePattern, bool expectedWarning)
    {
        // Arrange
        WriteConfig(Sources(), Mapping(publicPattern, privatePattern));

        // Act
        var warnings = new NuGetSourceMappingChecker().Check(directory);

        // Assert
        warnings.Should().HaveCount(expectedWarning ? 1 : 0);
    }

    [TestMethod]
    public void Exact_id_mappings_on_both_sources_are_reported_even_when_a_prefix_is_also_mapped()
    {
        // Arrange
        WriteConfig(Sources(), """
            <packageSource key="public"><package pattern="Company.Core" /><package pattern="Company.Core*" /></packageSource>
            <packageSource key="private"><package pattern="Company.Core" /></packageSource>
            """);

        // Act
        var warnings = new NuGetSourceMappingChecker().Check(directory);

        // Assert
        warnings.Should().ContainSingle().Which.Pattern.Should().Be("Company.Core");
    }

    [TestMethod]
    public void Ignores_a_disabled_source()
    {
        // Arrange
        WriteConfig(Sources(), extra: """<disabledPackageSources><add key="private" value="true" /></disabledPackageSources>""");

        // Act
        var warnings = new NuGetSourceMappingChecker().Check(directory);

        // Assert
        warnings.Should().BeEmpty();
    }

    [TestMethod]
    public void Reports_each_source_with_the_configuration_file_that_defines_it()
    {
        // Arrange
        string parent = WriteConfig(Sources());
        string child = CreateChildDirectory();
        string childConfig = Path.Combine(child, "NuGet.Config");

        File.WriteAllText(childConfig, """
            <configuration><packageSources>
              <add key="another" value="https://example.test/v3/index.json" />
            </packageSources></configuration>
            """);

        // Act
        var warnings = new NuGetSourceMappingChecker().Check(child);

        // Assert
        warnings.Should().HaveCount(2);
        warnings.Single(warning => warning.OtherSource == "another").OtherSourceFile.Should().Be(childConfig);
        warnings.Single(warning => warning.OtherSource == "private").OtherSourceFile.Should().Be(parent);
    }

    [TestMethod]
    public void A_child_configuration_that_clears_the_sources_hides_the_inherited_ones()
    {
        // Arrange
        WriteConfig(Sources());
        string child = CreateChildDirectory();

        File.WriteAllText(Path.Combine(child, "NuGet.Config"), """
            <configuration><packageSources><clear />
              <add key="private" value="https://example.test/v3/index.json" />
            </packageSources></configuration>
            """);

        // Act
        var warnings = new NuGetSourceMappingChecker().Check(child);

        // Assert
        warnings.Should().BeEmpty();
    }

    [TestMethod]
    public void Reports_effective_mapping_files()
    {
        // Arrange
        string configPath = WriteConfig(Sources(), Mapping("Shared.*", "Shared.*"));

        // Act
        var warnings = new NuGetSourceMappingChecker().Check(directory);

        // Assert
        NuGetSourceWarning warning = warnings.Should().ContainSingle().Subject;
        warning.Pattern.Should().Be("Shared.*");
        warning.MappingFiles.Should().Contain(configPath);
    }

    [TestMethod]
    public void Uses_effective_mapping_from_multiple_configuration_files()
    {
        // Arrange
        string parent = WriteConfig(Sources(), """<packageSource key="public"><package pattern="Shared.*" /></packageSource>""");
        string child = CreateChildDirectory();
        string childConfig = Path.Combine(child, "NuGet.Config");

        File.WriteAllText(childConfig, """
            <configuration><packageSourceMapping>
              <packageSource key="private"><package pattern="Shared.*" /></packageSource>
            </packageSourceMapping></configuration>
            """);

        // Act
        var warnings = new NuGetSourceMappingChecker().Check(child);

        // Assert
        warnings.Should().ContainSingle().Which.MappingFiles.Should().Contain(parent).And.Contain(childConfig);
    }

    [TestMethod]
    public void Honors_a_cleared_inherited_mapping()
    {
        // Arrange
        WriteConfig(Sources(), Mapping("Shared.*", "Shared.*"));
        string child = CreateChildDirectory();

        File.WriteAllText(Path.Combine(child, "NuGet.Config"), """
            <configuration><packageSourceMapping>
              <clear />
              <packageSource key="public"><package pattern="*" /></packageSource>
              <packageSource key="private"><package pattern="Private.*" /></packageSource>
            </packageSourceMapping></configuration>
            """);

        // Act
        var warnings = new NuGetSourceMappingChecker().Check(child);

        // Assert
        warnings.Should().BeEmpty();
    }

    [TestMethod]
    public void Reports_the_config_that_cleared_all_inherited_mappings()
    {
        // Arrange
        WriteConfig(Sources(), Mapping("Shared.*", "Shared.*"));
        string child = CreateChildDirectory();
        string childConfig = Path.Combine(child, "NuGet.Config");

        File.WriteAllText(childConfig, """
            <configuration><packageSourceMapping><clear /></packageSourceMapping></configuration>
            """);

        // Act
        var warnings = new NuGetSourceMappingChecker().Check(child);

        // Assert
        warnings.Should().ContainSingle().Which.MappingFiles.Should().Contain(childConfig);
    }

    [TestMethod]
    public void Recognizes_the_nuget_v2_endpoint()
    {
        // Arrange
        WriteConfig("""
            <packageSources><clear />
              <add key="public" value="https://www.nuget.org/api/v2/" />
              <add key="private" value="https://private.example.test/v3/index.json" />
            </packageSources>
            """);

        // Act
        var warnings = new NuGetSourceMappingChecker().Check(directory);

        // Assert
        warnings.Should().ContainSingle();
    }

    [TestMethod]
    public void A_shared_pattern_is_reported_even_when_another_source_maps_more_specific_prefixes()
    {
        // Arrange
        string coverage = string.Concat("abcdefghijklmnopqrstuvwxyz0123456789_"
            .Select(character => $"<package pattern=\"Shared.{character}*\" />"));

        WriteConfig(Sources(), $"""
            <packageSource key="public"><package pattern="Shared.*" /></packageSource>
            <packageSource key="private"><package pattern="Shared.*" /></packageSource>
            <packageSource key="third">{coverage}</packageSource>
            """);

        // Act
        var warnings = new NuGetSourceMappingChecker().Check(directory);

        // Assert
        warnings.Should().ContainSingle();
    }

    [TestMethod]
    public void Invalid_shared_prefix_does_not_cause_unbounded_search()
    {
        // Arrange
        WriteConfig(Sources(), Mapping("Shared..*", "Shared..*"));

        // Act
        var warnings = new NuGetSourceMappingChecker().Check(directory);

        // Assert
        warnings.Should().BeEmpty();
    }

    [TestMethod]
    public void Does_not_identify_a_source_by_its_name_alone()
    {
        // Arrange
        WriteConfig("""
            <packageSources><clear />
              <add key="nuget.org" value="https://example.test/v3/index.json" />
              <add key="another" value="https://other.example.test/v3/index.json" />
            </packageSources>
            """);

        // Act
        var warnings = new NuGetSourceMappingChecker().Check(directory);

        // Assert
        warnings.Should().BeEmpty();
    }

    /// <summary>
    /// Writes a NuGet.Config to the test directory. The <c>clear</c> elements keep the sources and mappings of the
    /// user-level and machine-wide configuration files out of the test.
    /// </summary>
    private string WriteConfig(string sources, string mapping = "", string extra = "")
    {
        string path = Path.Combine(directory, "NuGet.Config");

        File.WriteAllText(path,
            $"<configuration>{sources}<packageSourceMapping><clear />{mapping}</packageSourceMapping>{extra}</configuration>");

        return path;
    }

    private string CreateChildDirectory()
    {
        string child = Path.Combine(directory, "child");
        Directory.CreateDirectory(child);
        return child;
    }

    private static string Sources() => """
        <packageSources><clear />
          <add key="public" value="https://api.nuget.org/v3/index.json" />
          <add key="private" value="https://private.example.test/v3/index.json" />
        </packageSources>
        """;

    private static string Mapping(string publicPattern, string privatePattern) => $"""
        <packageSource key="public"><package pattern="{publicPattern}" /></packageSource>
        <packageSource key="private"><package pattern="{privatePattern}" /></packageSource>
        """;
}
