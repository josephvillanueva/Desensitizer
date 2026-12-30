using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Desensitizer;

// Keep only explicit, single-document links between two detected spellings.
// The full mapping owns the token. An edited or ambiguous declaration revokes it.
internal static class ProjectIdentity
{
    private static readonly Regex Declaration = new(
        @"\A[ \t]*\([ \t]*(?i:also called|also known as|aka)[ \t]+(?<code>\p{Lu}[\p{L}\p{M}\d-]{3,39})[ \t]*\)",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    internal static string? ReadAlias(Mapping mapping, string text, int end)
    {
        if (mapping.Category is not ("PROJECT" or "SYSTEM")) return null;
        var match = Declaration.Match(text.Substring(end, Math.Min(100, text.Length - end)));
        return match.Success ? match.Groups["code"].Value : null;
    }

    private static bool Related(string full, string code) =>
        full.StartsWith(code + " ", StringComparison.OrdinalIgnoreCase)
        || full.EndsWith(" " + code, StringComparison.OrdinalIgnoreCase);

    private static string? Document(Mapping m)
    {
        var docs = m.SourceFileIds.Concat(m.IdentityFileIds ?? new List<string>()).Distinct().ToList();
        return docs.Count == 1 && !string.IsNullOrWhiteSpace(docs[0]) && m.SourceFileIds.Contains(docs[0]) ? docs[0] : null;
    }

    private static bool Supported(Mapping full, Mapping alias)
    {
        var code = alias.OriginalValue;
        if (full.Category != alias.Category || !Related(full.OriginalValue, code)
            || !MappingTokenSafety.IsAutomaticAlias(full) || !MappingTokenSafety.IsAutomaticAlias(alias)
            || CompanyIdentity.IsCommonWord(code) || PublicTechnologyPolicy.IsPublicTechnology(code)
            || DocumentPrivacyPolicy.IsGeneric(code, alias.Category)) return false;
        var doc = Document(full);
        if (doc == null || Document(alias) != doc || alias.Occurrences?.Any(o => o.FileId == doc) != true) return false;
        var declarations = full.Occurrences?.Where(o => o.FileId == doc && o.DeclaredProjectAlias != null)
            .Select(o => o.DeclaredProjectAlias).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return declarations?.Count == 1 && string.Equals(declarations[0], code, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool Consistent(List<Mapping> group) =>
        group.Count == 2 && (Supported(group[0], group[1]) || Supported(group[1], group[0]));

    internal static void Consolidate(List<Mapping> mappings)
    {
        var items = mappings.Where(m => m.Category is "PROJECT" or "SYSTEM").ToList();
        if (items.Count < 2) return;
        foreach (var alias in items.Where(m => MappingTokenSafety.IsAutomaticAlias(m) && !m.OriginalValue.Contains(' ')))
        {
            var code = alias.OriginalValue;
            var candidates = items.Where(m => m != alias && (Related(m.OriginalValue, code)
                || m.Occurrences?.Any(o => string.Equals(o.DeclaredProjectAlias, code, StringComparison.OrdinalIgnoreCase)) == true)).ToList();
            var full = candidates.Count == 1 ? candidates[0] : null;
            if (full != null && Supported(full, alias)
                && !mappings.Any(m => m != full && m != alias && m.Token == full.Token))
                alias.Token = full.Token;
            else if (items.Any(m => m != alias && m.Token == alias.Token && Related(m.OriginalValue, code)))
                alias.Token = "[" + alias.Category + "_" + MappingTokenSafety.NextNumber(mappings, alias.Category).ToString("000") + "]";
        }
    }
}
