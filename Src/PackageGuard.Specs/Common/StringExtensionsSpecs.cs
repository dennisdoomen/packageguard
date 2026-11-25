using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PackageGuard.Core.Common;

namespace PackageGuard.Specs.Common;

[TestClass]
public class StringExtensionsSpecs
{
    [TestMethod]
    [DataRow(null, true)]
    [DataRow("", true)]
    [DataRow(" ", false)]
    [DataRow("value", false)]
    public void Can_check_for_null_or_empty(string text, bool expected)
    {
        // Act
        bool isNullOrEmpty = text.IsNullOrEmpty();
        bool isNotNullOrEmpty = text.IsNotNullOrEmpty();

        // Assert
        isNullOrEmpty.Should().Be(expected);
        isNotNullOrEmpty.Should().Be(!expected);
    }
}
