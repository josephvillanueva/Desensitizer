using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Desensitizer;

// Exact source evidence from document-control labels and grounded compound findings.
// A title or an ordinary organizational role alone is not identity evidence.
public static class DocumentIdentityContext
{
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(500);
    private const string CodeValue = @"[\p{L}][\p{L}\p{N}._/-]{3,95}";
    private static readonly HashSet<string> GenericTitleStarts = new(StringComparer.OrdinalIgnoreCase)
    {
        "Refund", "Payment", "Claims", "Claim", "User", "Account", "Passenger", "Employee", "Customer",
        "Management", "Document", "Business", "Functional", "Technical", "System", "Project", "Application",
        "Approval", "Access", "Data", "Inventory", "Payroll", "Report", "Reporting", "Requirements"
    };

    public static List<Candidate> Find(string text, IReadOnlyList<Candidate> groundedCandidates)
    {
        var result = new List<Candidate>();
        var codes = new List<string>();
        // Inline labels, two-line labels, and the flattened four-column Word
        // document-control table. Never treat revision dates/pages as codes.
        foreach (var pattern in new[]
        {
            @"(?im)^[ \t]*(?:Document Code|Document ID|Document Identifier)[ \t]*(?::[ \t]*|=[ \t]*|\r?\n[ \t]*)(?<value>"+CodeValue+@")[ \t]*(?=\r?$)",
            @"(?i)\bDocument Code\s+Document Title\s+Effectivity Date\s+Page\s+(?<value>"+CodeValue+@")(?![\p{L}\p{N}._/-])"
        })
        foreach (Match match in Regex.Matches(text, pattern, RegexOptions.None, Limit))
        {
            var value = match.Groups["value"].Value;
            if (!PrivateCode(value)) continue;
            codes.Add(value);
            result.Add(Finding(value, "IDENTIFIER", "Explicit document code", "Exact private document code from its document-control label. Revision dates, page numbers and versions are preserved."));
        }

        // The private code corroborates the distinctive title component. This
        // does not turn generic headings such as Refund Management System into
        // private system names merely because they are printed on a cover page.
        foreach (Match match in Regex.Matches(text,
            @"(?im)^[ \t]*(?:Business Requirements? Document|Functional Design Specifications?)[ \t]*\r?\n(?:[ \t]*\r?\n)*[ \t]*for[ \t]*(?:\r?\n(?:[ \t]*\r?\n)*)?(?<title>[^\r\n]{3,120})[ \t]*(?=\r?$)", RegexOptions.None, Limit))
        {
            var value = match.Groups["title"].Value.Trim();
            var words = Regex.Matches(value, @"[\p{L}\p{N}]+", RegexOptions.None, Limit).Cast<Match>().Select(m => m.Value).ToArray();
            if (words.Length < 2 || words.Length > 12 || GenericTitleStarts.Contains(words[0]) ||
                Regex.IsMatch(value, @"\b(?:shall|should|must|will|can|may)\b|\[[A-Z_]+_\d{3,}\]", RegexOptions.IgnoreCase, Limit)) continue;
            var first = words[0];
            if (first.Length < 3 || !codes.Any(code => CodeSupports(code, first))) continue;
            if (DocumentPrivacyPolicy.IsGeneric(value, "SYSTEM")) continue;
            result.Add(Finding(value, "SYSTEM", "Explicit private document title", "Cover title corroborated by the private document code. The document type and surrounding business rules are preserved."));
        }

        foreach (var candidate in groundedCandidates.Where(c => c.Category is "ORGANIZATION" or "VENDOR" or "DEPARTMENT"))
        {
            if (!candidate.Value.Contains('\n') || !Regex.IsMatch(text, DocumentPrivacyPolicy.Pattern(candidate.Value, true), RegexOptions.IgnoreCase, Limit)) continue;
            var lines = Regex.Split(candidate.Value.Trim(), @"\r?\n").Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
            if (lines.Length != 2 || !Regex.IsMatch(lines[0], @"^[A-Z][A-Z0-9]{1,11}$", RegexOptions.None, Limit)) continue;
            var unit = lines[1];
            var words = Regex.Matches(unit, @"[\p{L}]+", RegexOptions.None, Limit).Cast<Match>().Select(m => m.Value).ToArray();
            if (words.Length < 4 || words.Length > 10 || !Regex.IsMatch(unit, @"\b(?:Group|Division|Department|Unit|Team)$", RegexOptions.None, Limit) ||
                words.Any(w => w.Length > 1 && !char.IsUpper(w[0]) && w is not ("and" or "of" or "the")) ||
                Regex.IsMatch(unit, @"\b(?:shall|should|must|approval|workflow|process|requirements?|prepared|approved|reviewed)\b", RegexOptions.IgnoreCase, Limit) ||
                DocumentPrivacyPolicy.IsGeneric(unit, "DEPARTMENT")) continue;
            var exact = Regex.Match(text, DocumentPrivacyPolicy.Pattern(unit, true), RegexOptions.IgnoreCase, Limit);
            if (exact.Success)
                result.Add(Finding(exact.Value, "DEPARTMENT", "Grounded organizational unit", "Named unit printed within a grounded organization finding. The exact unit is reviewed separately so its other occurrences are covered."));
        }
        return result.GroupBy(c => c.Category + "|" + Project.Normalize(c.Value), StringComparer.Ordinal).Select(g => g.First()).ToList();
    }

    private static bool PrivateCode(string value) => value.Count(char.IsLetter) >= 3 && value.Any(char.IsDigit) &&
        value.IndexOfAny(new[] { '_', '-', '/', '.' }) >= 0 &&
        !Regex.IsMatch(value, @"^(?:FR|NFR|REQ|BR|TC|TEST)[_-]\d+(?:[._-]\d+)*$|^v?\d+(?:\.\d+)+$", RegexOptions.IgnoreCase, Limit) &&
        !DocumentPrivacyPolicy.IsGeneric(value, "IDENTIFIER");

    private static bool CodeSupports(string code, string first)
    {
        var components = Regex.Split(code, @"[._/-]+", RegexOptions.None, Limit);
        return components.Any(component => component.Length >= first.Length && component.StartsWith(first, StringComparison.OrdinalIgnoreCase) &&
            !Regex.IsMatch(component, @"^(?:BRD|FDS|SRS|DOC|SPEC|VER|VERSION)$", RegexOptions.IgnoreCase, Limit));
    }

    private static Candidate Finding(string value, string category, string source, string explanation) => new()
    { Value = value, Category = category, Source = source, Confidence = .95, Explanation = explanation };
}
