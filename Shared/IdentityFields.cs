using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Desensitizer;

// A mailbox corroborates a name only when both components are printed in
// the document. Never synthesize names from an address or join table cells.
internal static class IdentityFields
{
    private const string Word = @"\p{Lu}[\p{L}\p{M}'\u2019-]{1,39}";
    private const string Family = @"(?:(?:de|del|dela|delos|la|las|los|van|von|der|di|da)[ \t]+){0,3}" + Word;
    // A second given name must be followed by an initial. This prevents
    // swallowing the next heading or role after a two-word name.
    private const string Given = Word + @"(?:(?:[ \t]+" + Word + @")?[ \t]+\p{Lu}\.)?";
    private static Regex Pattern(string expression) => new(expression,
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline, TimeSpan.FromSeconds(2));

    private static readonly Regex Person = Pattern(
        @"(?:^[ \t]*|(?i:\b(?:contact|notify|allow|author|prepared by|signed by|approved by|reviewed by|attention|name|employee|to|from|cc))(?:[ \t]*[:=][ \t]*|[ \t]+))" +
        @"(?<value>(?<given>" + Given + @")[ \t]+(?<family>" + Family + @")|(?<family>" + Family + @"),[ \t]+(?<given>" + Given + @"))(?![\w'\u2019@-])");

    // Require an explicit company label or the start of a line, and a legal
    // suffix. A title-cased phrase or an acronym on its own is insufficient.
    private static readonly Regex Legal = Pattern(
        @"^[ \t]*(?:(?i:prepared for|company|vendor|supplier|client|organization)(?:[ \t]*[:=][ \t]*|[ \t]+))?" +
        @"(?<value>" + Word + @"(?:[ \t]+(?:" + Word + @"|&|and|de)){0,5}?,?[ \t]+" +
        @"(?i:Co\.,?[ \t]+Ltd\.?|Corp\.?|Corporation|Inc\.?|Incorporated|LLC|LLP|Ltd\.?|GmbH|PLC|OPC))(?=[ \t]*(?:\r?$|[(:,;])|[ \t]+[a-z])");
    // Require an explicit, matching alias in the same sentence. A heading
    // such as "Project Manager" or an arbitrary capitalized word is not enough.
    private static readonly Regex ProjectAlias = Pattern(
        @"\b(?<full>Project[ \t]+(?<code>\p{Lu}[\p{L}\p{M}\d-]{3,39}))[ \t]*\((?i:also called|also known as|aka)[ \t]+\k<code>\)");

    private static readonly Regex NonName = Pattern(
        @"(?i:\b(?:team|desk|service|support|admin|manager|owner|approver|reviewer|system|user|approval|workflow|request|access|accounts?|payment|customer|contact|mailbox|help|project|department|office|operations|finance|sales|technical|human resources)\b)");

    public static IEnumerable<Candidate> Find(string text, IEnumerable<Candidate> emails)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var email in emails)
        {
            var local = email.Value.Split('@')[0].Split('+')[0];
            var pair = local.Split('.', '_');
            if (pair.Length == 2 && pair.All(x => x.Length >= 2 && x.All(c => char.IsLetter(c) || c == '-')))
                names.Add(Key(pair[0]) + "." + Key(pair[1]));
        }
        if (names.Count != 0)
        {
            foreach (Match match in Person.Matches(text))
            {
                var first = match.Groups["given"].Value.Split(' ', '\t')[0];
                var family = match.Groups["family"].Value;
                var value = match.Groups["value"].Value;
                if (!names.Contains(Key(first) + "." + Key(family)) || NonName.IsMatch(value)
                    || DocumentPrivacyPolicy.IsGeneric(value, "PERSON") || ReviewNoise.IsRoleOnly(value)) continue;
                yield return new Candidate { Value = value, Category = "PERSON", Confidence = .89,
                    Explanation = "Printed name corroborated by the given name and surname in a local email address." };
            }
        }
        foreach (Match match in ProjectAlias.Matches(text))
        {
            var code = match.Groups["code"].Value;
            if (NonName.IsMatch(code) || DocumentPrivacyPolicy.IsGeneric(code, "PROJECT")
                || ReviewNoise.IsRoleOnly(code) || PublicTechnologyPolicy.IsPublicTechnology(code)) continue;
            foreach (var value in new[] { match.Groups["full"].Value, code })
                yield return new Candidate { Value = value, Category = "PROJECT", Confidence = .90,
                    Explanation = "Project name and its explicitly repeated short form. Review both before export." };
        }
        foreach (Match match in Legal.Matches(text))
        {
            var value = match.Groups["value"].Value;
            if (DocumentPrivacyPolicy.IsGeneric(value, "ORGANIZATION") || ReviewNoise.IsRoleOnly(value)) continue;
            yield return new Candidate { Value = value, Category = "ORGANIZATION", Confidence = .91,
                Explanation = "Printed organization name with a legal suffix." };
        }
    }

    private static string Key(string value) =>
        new(value.Normalize(NormalizationForm.FormD).Where(char.IsLetter).ToArray());
}
