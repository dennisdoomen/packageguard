using System.Text.RegularExpressions;
using NuGet.Packaging.Licenses;

namespace PackageGuard.Core.Sbom;

/// <summary>
/// Turns a license as PackageGuard resolved it into the form SBOM formats expect, which only accept identifiers
/// and expressions from the SPDX license list as such.
/// </summary>
internal static partial class SpdxLicense
{
    /// <summary>
    /// Returns <paramref name="license"/> as a valid SPDX license expression, or <see langword="null"/> when it is
    /// not on the SPDX license list. A name that differs from an SPDX identifier only in its spaces, such as
    /// <c>CC BY-SA 4.0</c>, becomes that identifier.
    /// </summary>
    /// <remarks>
    /// An expression that combines a listed license with an unlisted one is not split up: the whole expression is
    /// treated as unlisted.
    /// </remarks>
    public static string? ToExpression(string license)
    {
        if (IsListed(license))
        {
            return license;
        }

        string identifier = ToIdentifier(license);
        return IsListed(identifier) ? identifier : null;
    }

    /// <summary>
    /// Returns the <c>LicenseRef-</c> identifier SPDX uses for a license that is not on the SPDX license list.
    /// </summary>
    public static string ToLicenseRef(string license) => "LicenseRef-" + ToIdentifier(license);

    /// <summary>
    /// Replaces every run of characters that SPDX does not allow in an identifier with a dash.
    /// </summary>
    private static string ToIdentifier(string license) => InvalidIdentifierCharacters().Replace(license.Trim(), "-");

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="expression"/> only uses licenses from the SPDX license list.
    /// </summary>
    private static bool IsListed(string expression)
    {
        try
        {
            return IsListed(NuGetLicenseExpression.Parse(expression));
        }
        catch (Exception ex) when (ex is NuGetLicenseExpressionParsingException or ArgumentException)
        {
            return false;
        }
    }

    private static bool IsListed(NuGetLicenseExpression expression) => expression switch
    {
        NuGetLicense license => license.IsStandardLicense,
        WithOperator withOperator => withOperator.License.IsStandardLicense,
        LogicalOperator logicalOperator => IsListed(logicalOperator.Left) && IsListed(logicalOperator.Right),
        _ => false
    };

    [GeneratedRegex("[^A-Za-z0-9.-]+")]
    private static partial Regex InvalidIdentifierCharacters();
}
