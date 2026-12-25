using System.Globalization;
using Vilco.Domain.DesignAssets;

namespace Vilco.Application.DesignAssets;

public static class FileNames
{
    /// <summary>
    /// Produces a display name only. Storage keys never contain user input. The extension is
    /// replaced with the one matching the detected content.
    /// </summary>
    public static string Sanitize(string? fileName, string detectedExtension)
    {
        var leaf = (fileName ?? string.Empty).Replace('\\', '/').Split('/')[^1];
        var safe = new string([.. leaf.Where(IsAllowed)]).Trim(' ', '.');
        var dot = safe.LastIndexOf('.');
        var stem = (dot > 0 ? safe[..dot] : safe).Trim(' ', '.');
        if (stem.Length == 0)
        {
            stem = "design";
        }

        var maxStem = DesignAsset.FileNameMaxLength - detectedExtension.Length;
        return (stem.Length > maxStem ? stem[..maxStem] : stem) + detectedExtension;
    }

    // Format characters include bidirectional overrides, which can disguise an extension.
    private static bool IsAllowed(char character) =>
        !char.IsControl(character)
        && char.GetUnicodeCategory(character) is not (UnicodeCategory.Format or UnicodeCategory.Surrogate)
        && !"<>:\"|?*".Contains(character);
}
