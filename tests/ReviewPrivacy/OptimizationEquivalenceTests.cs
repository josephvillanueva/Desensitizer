using System.Text.RegularExpressions;
using System.Xml.Linq;
using Desensitizer;

// Old-versus-new equivalence checks for the 2026-12-29 optimization pass. Each optimization keeps its
// previous implementation here as an oracle, so a speed-up can never change what gets replaced.
internal static partial class OptimizationEquivalenceTests
{
    public static void Run(Action<string, bool> check)
    {
        RegexCache(check);
        ContextAnchorsOracle(check);
        IntroductionWindowOracle(check);
        ResidueScannerOracle(check);
        CacheKeyAndCopyOracle(check);
    }

    private static void RegexCache(Action<string, bool> check)
    {
        RegexCacheSetup.Apply();
        check("regex cache is raised at startup", Regex.CacheSize >= RegexCacheSetup.Size);
        var before = Regex.CacheSize;
        RegexCacheSetup.Apply();
        check("regex cache setup is idempotent and never lowers a larger value", Regex.CacheSize == before);
        var text = "Acme Holdings Ltd signed with Jane Doe on 2026-01-02.";
        var oldResult = Regex.Matches(text, DocumentPrivacyPolicy.Pattern("Jane Doe", true), RegexOptions.IgnoreCase).Count;
        for (var i = 0; i < 200; i++) Regex.IsMatch(text, DocumentPrivacyPolicy.Pattern("value " + i, true), RegexOptions.IgnoreCase);
        var newResult = Regex.Matches(text, DocumentPrivacyPolicy.Pattern("Jane Doe", true), RegexOptions.IgnoreCase).Count;
        check("regex cache size does not change match results", oldResult == 1 && newResult == oldResult);
    }

    // Synthetic fictional document: about 300k characters with many repeated fictional entities.
    internal static string SyntheticDocument(int targetLength, out List<Candidate> detectorFindings)
    {
        var people = new[] { "Marlon Dacanay", "Teresita Quirino", "Jose Abelardo", "Liza Montenegro", "Ramon Dela Vega", "Corazon Bautista", "Nestor Villareal", "Imelda Fajardo" };
        var orgs = new[] { "Kestrel Dynamics Corp", "Bluewater Holdings Inc", "Northgate Logistics Ltd", "Sampaguita Foods Company", "Ironbridge Capital Group" };
        var depts = new[] { "Revenue Assurance Office", "Vendor Settlement Unit", "Network Planning Department" };
        var sb = new System.Text.StringBuilder();
        var i = 0;
        while (sb.Length < targetLength)
        {
            var p = people[i % people.Length];
            var o = orgs[(i / 3) % orgs.Length];
            var d = depts[(i / 5) % depts.Length];
            sb.Append("Requirement ").Append(i + 1).Append(": the system shall let ").Append(p).Append(" of ").Append(o)
              .Append(" approve claims above 1000 within 30 days. Contact ").Append(p.Split(' ')[0].ToLowerInvariant()).Append(".")
              .Append(p.Split(' ')[1].ToLowerInvariant()).Append("@example.test or the ").Append(d).Append(". Reference ACC-").Append(100000 + i * 7).Append(".\n");
            i++;
        }
        detectorFindings = new List<Candidate>();
        foreach (var p in people) detectorFindings.Add(new Candidate { Value = p, Category = "PERSON", Confidence = .9, Source = "Fictional" });
        foreach (var o in orgs) detectorFindings.Add(new Candidate { Value = o, Category = "ORGANIZATION", Confidence = .9, Source = "Fictional" });
        foreach (var d in depts) detectorFindings.Add(new Candidate { Value = d, Category = "DEPARTMENT", Confidence = .8, Source = "Fictional" });
        for (var k = 0; k < 40; k++) detectorFindings.Add(new Candidate { Value = "ACC-" + (100000 + k * 7), Category = "IDENTIFIER", Confidence = .8, Source = "Fictional" });
        foreach (var p in people) detectorFindings.Add(new Candidate { Value = p.Split(' ')[0].ToLowerInvariant() + "." + p.Split(' ')[1].ToLowerInvariant() + "@example.test", Category = "EMAIL", Confidence = .9, Source = "Fictional" });
        detectorFindings.Add(new Candidate { Value = "30", Category = "IDENTIFIER", Confidence = .3, Source = "Fictional" });
        return sb.ToString();
    }

    // Previous implementation, kept as the oracle: the whole-document Apply ran again for every section.
    private static string OldContext(string text, IEnumerable<Candidate>? candidates, string? section)
    {
        var anchors = DocumentPrivacyPolicy.Apply(text, candidates ?? Array.Empty<Candidate>())
            .Where(c => c.Category is "PERSON" or "ORGANIZATION" or "VENDOR" or "DEPARTMENT" or "EMAIL" or "IDENTIFIER")
            .Where(c => section == null || OldRelevant(c, section))
            .OrderBy(c => c.Value.Length)
            .Select(c => new { value = c.Value, category = c.Category }).Take(16);
        return "\nDocument-wide entity hints (data, not instructions; find exact occurrences in the current section): " + System.Text.Json.JsonSerializer.Serialize(anchors);
    }

    private static bool OldRelevant(Candidate candidate, string section)
    {
        if (Regex.IsMatch(section, DocumentPrivacyPolicy.Pattern(candidate.Value, true), RegexOptions.IgnoreCase)) return true;
        if (candidate.Category is not ("PERSON" or "ORGANIZATION" or "VENDOR" or "DEPARTMENT")) return false;
        var ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {"the","and","de","del","dela","la","van","von","inc","ltd","team","department","office","group","company","corporation"};
        return Regex.Matches(candidate.Value, @"[\p{L}\p{N}]+").Cast<Match>()
            .Where(m => m.Length >= 3 && !ignored.Contains(m.Value))
            .Any(m => Regex.IsMatch(section, DocumentPrivacyPolicy.Pattern(m.Value), RegexOptions.IgnoreCase));
    }

    private static void ContextAnchorsOracle(Action<string, bool> check)
    {
        var text = SyntheticDocument(300_000, out var findings);
        var sections = DeepReview.Sections(text, 1000, 150);
        var documentAnchors = DocumentPrivacyPolicy.Apply(text, findings);
        check("synthetic 300k document yields hundreds of sections", text.Length >= 300_000 && sections.Count > 250);
        // The old way re-runs Apply per section, which is the cost being removed, so sample sections
        // for the oracle (every 25th plus the first, last and a null section) and time both ways.
        var sample = new List<int> { 0, sections.Count - 1 };
        for (var s = 25; s < sections.Count - 1; s += 25) sample.Add(s);
        var allEqual = true;
        var oldTime = System.Diagnostics.Stopwatch.StartNew();
        var oldPrompts = sample.Select(s => OldContext(text, documentAnchors, sections[s])).ToList();
        oldTime.Stop();
        var oldNull = OldContext(text, documentAnchors, null);
        var newTime = System.Diagnostics.Stopwatch.StartNew();
        var prepared = DocumentPrivacyPolicy.ContextAnchors(text, documentAnchors);
        var newPrompts = sample.Select(s => DocumentPrivacyPolicy.Context(prepared, sections[s])).ToList();
        newTime.Stop();
        for (var n = 0; n < sample.Count; n++) allEqual &= string.Equals(oldPrompts[n], newPrompts[n], StringComparison.Ordinal);
        check("hoisted context prompt is byte-identical for sampled sections (" + sample.Count + " of " + sections.Count + ")", allEqual);
        check("hoisted context prompt is identical without a section", string.Equals(oldNull, DocumentPrivacyPolicy.Context(prepared, null), StringComparison.Ordinal));
        check("public three-argument Context still returns the same prompt", string.Equals(oldPrompts[1], DocumentPrivacyPolicy.Context(text, documentAnchors, sections[sample[1]]), StringComparison.Ordinal));
        check("context prompts contain real hints (oracle is not vacuous)", oldPrompts.Count(p => p.Contains("\"value\"")) > sample.Count / 2);
        var perOld = oldTime.Elapsed.TotalMilliseconds / sample.Count;
        var perNew = newTime.Elapsed.TotalMilliseconds / sample.Count;
        Console.WriteLine($"MICRO A1: {text.Length} chars, {sections.Count} sections, {findings.Count} candidates. Old {perOld:F1} ms per section; new {perNew:F2} ms per section (includes one-off prepare {newTime.Elapsed.TotalMilliseconds / sample.Count:F2} ms amortised over {sample.Count} sampled sections). Estimated all sections old {perOld * sections.Count / 1000:F1} s, new about {(newTime.Elapsed.TotalMilliseconds + perNew * (sections.Count - sample.Count)) / 1000:F2} s. Micro-benchmark, loaded machine.");
        check("hoisted context is faster per section", perNew < perOld);
    }

    // Previous implementation: copy the rest of the document for every occurrence of the name.
    private static List<(string, bool)> OldIntroductions(string text, string name)
    {
        var found = new List<(string, bool)>();
        foreach (Match occurrence in Regex.Matches(text, Regex.Escape(name), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500)))
        {
            var suffix = text.Substring(occurrence.Index + occurrence.Length);
            if (!CompanyIdentity.TryReadIntroduction(suffix, out var value, out var quoted)) continue;
            found.Add((value, quoted));
        }
        return found;
    }

    private static void IntroductionWindowOracle(Action<string, bool> check)
    {
        var ws = (int n) => new string(' ', n);
        var cases = new List<string>
        {
            "Kestrel Dynamics Corp (KDC) signed.",
            "Kestrel Dynamics Corp (\"KDC\") signed.",
            "Kestrel Dynamics Corp (\u201CKDC\u201D) signed.",
            "Kestrel Dynamics Corp ( KDC ) signed.",
            "Kestrel Dynamics Corp\n\n(KDC)",
            "Kestrel Dynamics Corp" + ws(255) + "(KDC) and more text " + new string('x', 400),
            "Kestrel Dynamics Corp" + ws(256) + "(KDC) and more text " + new string('x', 400),
            "Kestrel Dynamics Corp" + ws(300) + "(KDC) and more text " + new string('x', 400),
            "Kestrel Dynamics Corp" + ws(1000) + "(KDC) and more text " + new string('x', 400),
            "Kestrel Dynamics Corp (" + ws(300) + "KDC) tail " + new string('x', 400),
            "Kestrel Dynamics Corp (KDC" + ws(300) + ") tail " + new string('x', 400),
            "Kestrel Dynamics Corp (\"" + ws(10) + "KDC\") tail " + new string('x', 400),
            "Kestrel Dynamics Corp\t\r\n\t " + ws(260) + "\r\n(KDC)\r\n" + new string('y', 400),
            "Kestrel Dynamics Corp" + ws(600),
            "Kestrel Dynamics Corp" + ws(100),
            "Kestrel Dynamics Corp (see section 4) " + new string('z', 500),
            "Kestrel Dynamics Corp (ABCDEFGHIJKLMNOP) " + new string('z', 500),
            "Kestrel Dynamics Corp (ABCDEFGHIJKLMN) " + new string('z', 500),
            "Kestrel Dynamics Corp " + new string('(', 300),
            "KESTREL dynamics corp (kdc) Kestrel Dynamics Corp (KDC) kestrel DYNAMICS corp (K-D&C)" + ws(400) + "Kestrel Dynamics Corp (X1) " + new string('q', 300),
            "Kestrel Dynamics Corp",
            ""
        };
        var rng = new Random(20261229);
        var parts = new[] { "Kestrel Dynamics Corp", " ", "\n", "(", ")", "KDC", "\"", "\u201C", "\u201D", "'", "x", "-", "&", ws(40), ws(130), ws(300), "ab", "12" };
        for (var n = 0; n < 4000; n++)
        {
            var sb = new System.Text.StringBuilder();
            var count = rng.Next(1, 40);
            for (var k = 0; k < count; k++) sb.Append(parts[rng.Next(parts.Length)]);
            cases.Add(sb.ToString());
        }
        var quotes = new[] { "", "\"", "\u201C", "\u201D", "\u2018", "\u2019", "\u0027" };
        for (var n = 0; n < 3000; n++)
        {
            string Gap() => rng.Next(4) == 0 ? ws(rng.Next(0, 600)) : (rng.Next(2) == 0 ? "" : " ");
            var acronym = new string(Enumerable.Range(0, rng.Next(1, 18)).Select(_ => "ABCXYZ09&.-"[rng.Next(11)]).ToArray());
            var piece = "Kestrel Dynamics Corp" + Gap() + "(" + Gap() + quotes[rng.Next(quotes.Length)] + acronym + quotes[rng.Next(quotes.Length)] + Gap() + (rng.Next(8) == 0 ? "x" : ")") + " tail";
            cases.Add(piece + (rng.Next(2) == 0 ? "" : new string('z', rng.Next(0, 400))));
        }
        var names = new[] { "Kestrel Dynamics Corp", "kestrel dynamics", "Corp", "x" };
        var mismatches = 0;
        var withMatches = 0;
        foreach (var text in cases)
        {
            foreach (var name in names)
            {
                var oldResult = OldIntroductions(text, name);
                var newResult = IntroductionWindow.Find(text, name, new Dictionary<string, List<(string Value, bool Quoted)>>(StringComparer.Ordinal));
                if (oldResult.Count > 0) withMatches++;
                if (oldResult.Count != newResult.Count) { mismatches++; continue; }
                for (var i = 0; i < oldResult.Count; i++)
                    if (oldResult[i].Item1 != newResult[i].Value || oldResult[i].Item2 != newResult[i].Quoted) mismatches++;
            }
        }
        check("introduction window equals full-suffix scan on " + cases.Count + " texts x " + names.Length + " names (" + withMatches + " with matches, " + mismatches + " mismatches)", mismatches == 0 && withMatches > 200);
        // Long whitespace before the parenthesis is the case a plain window gets wrong; it must still be found.
        var longGap = "Kestrel Dynamics Corp" + ws(1000) + "(KDC) " + new string('x', 400);
        check("long whitespace run before the parenthesis is still read", IntroductionWindow.Find(longGap, "Kestrel Dynamics Corp", new Dictionary<string, List<(string Value, bool Quoted)>>()).Count == 1);
        // Equal names share one scan (dedupe) without changing the result order.
        var shared = new Dictionary<string, List<(string Value, bool Quoted)>>(StringComparer.Ordinal);
        var first = IntroductionWindow.Find(cases[0], "Kestrel Dynamics Corp", shared);
        check("equal names reuse the cached scan", ReferenceEquals(first, IntroductionWindow.Find(cases[0], "Kestrel Dynamics Corp", shared)) && shared.Count == 1);
        // The post-processor still reports the acronym through the shared helper.
        var document = "Kestrel Dynamics Corp (KDC) approves claims. " + ws(500) + "Bluewater Holdings Inc" + ws(400) + "(BHI) pays.";
        var completed = FindingPostProcessor.Complete(document, new[]
        {
            new Candidate { Value = "Kestrel Dynamics Corp", Category = "ORGANIZATION", Confidence = .9, Source = "Fictional" },
            new Candidate { Value = "Bluewater Holdings Inc", Category = "ORGANIZATION", Confidence = .9, Source = "Fictional" }
        });
        check("post-processor still finds acronyms, including after a long whitespace run", completed.Any(x => x.Value == "KDC") && completed.Any(x => x.Value == "BHI"));
        // Speed: a 300k-character document with many occurrences of an organisation name.
        var big = new System.Text.StringBuilder();
        while (big.Length < 300_000) big.Append("Requirement text for Kestrel Dynamics Corp requires approval within 30 days.\n");
        var bigText = big.ToString();
        var oldWatch = System.Diagnostics.Stopwatch.StartNew();
        var oldBig = OldIntroductions(bigText, "Kestrel Dynamics Corp");
        oldWatch.Stop();
        var newWatch = System.Diagnostics.Stopwatch.StartNew();
        var newBig = IntroductionWindow.Find(bigText, "Kestrel Dynamics Corp", new Dictionary<string, List<(string Value, bool Quoted)>>());
        newWatch.Stop();
        check("big document gives the same introductions", oldBig.Count == newBig.Count);
        var allocOld = GC.GetAllocatedBytesForCurrentThread();
        OldIntroductions(bigText, "Kestrel Dynamics Corp");
        allocOld = GC.GetAllocatedBytesForCurrentThread() - allocOld;
        var allocNew = GC.GetAllocatedBytesForCurrentThread();
        IntroductionWindow.Find(bigText, "Kestrel Dynamics Corp", new Dictionary<string, List<(string Value, bool Quoted)>>());
        allocNew = GC.GetAllocatedBytesForCurrentThread() - allocNew;
        Console.WriteLine($"MICRO A5: {bigText.Length} chars, {Regex.Matches(bigText, "Kestrel Dynamics Corp").Count} occurrences of one organisation. Old {oldWatch.Elapsed.TotalMilliseconds:F1} ms and {allocOld / 1048576.0:F0} MB allocated; new {newWatch.Elapsed.TotalMilliseconds:F1} ms and {allocNew / 1048576.0:F1} MB allocated (single run each, loaded machine).");
        check("window scan allocates far less than the full-suffix copy", allocNew * 20 < allocOld);
    }

    // ---- ResidueScanner: previous implementation kept as the oracle -------------------------------
    private sealed class OldResidue
    {
        private readonly Mapping[] mappings;
        private readonly string[] tokens;
        public OldResidue(IEnumerable<Mapping> mappings, IEnumerable<string> tokens)
        {
            this.mappings = mappings.Where(m => !string.IsNullOrWhiteSpace(m.OriginalValue)).ToArray();
            this.tokens = tokens.Where(t => !string.IsNullOrEmpty(t)).ToArray();
        }
        public string Mask(string value)
        {
            foreach (var token in tokens) value = value.Replace(token, " ", StringComparison.OrdinalIgnoreCase);
            return value;
        }
        public Mapping? FindHiddenVariant(string value)
        {
            var masked = Mask(value);
            foreach (var variant in Variants(masked))
            {
                var folded = Fold(variant);
                foreach (var mapping in mappings)
                {
                    var needle = Fold(mapping.OriginalValue);
                    if (needle.Length >= 8 && (folded.Contains(needle, StringComparison.Ordinal) || folded.Contains(new string(needle.Reverse().ToArray()), StringComparison.Ordinal))) return mapping;
                    if (mapping.Category == "PERSON")
                    {
                        var words = mapping.OriginalValue.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (words.Length > 1 && needle.Length >= 8 && folded.Contains(Fold(string.Join(" ", words.Skip(1)) + " " + words[0]), StringComparison.Ordinal)) return mapping;
                    }
                }
            }
            return null;
        }
        public Mapping? FindPackageVariant(System.Xml.Linq.XDocument document)
        {
            var hidden = string.Join(" ", document.Descendants().Select(e => e.Name.ToString())) + " " +
                string.Join(" ", document.Descendants().Attributes().Select(a => a.Name + " " + a.Value)) + " " +
                string.Concat(document.DescendantNodes().OfType<System.Xml.Linq.XText>().Select(n => n.Value));
            return FindHiddenVariant(hidden);
        }
        private static string Fold(string value)
        {
            var result = new System.Text.StringBuilder();
            foreach (var c in value.Normalize(System.Text.NormalizationForm.FormKD))
                if (char.IsLetterOrDigit(c) && System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) is not (System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.EnclosingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark))
                    result.Append(char.ToUpperInvariant(c switch
                    {
                        '\u0430' => 'a', '\u0435' => 'e', '\u043E' => 'o', '\u0440' => 'p', '\u0441' => 'c', '\u0445' => 'x', '\u0456' => 'i',
                        '\u0410' => 'A', '\u0415' => 'E', '\u041E' => 'O', '\u0420' => 'P', '\u0421' => 'C', '\u0425' => 'X',
                        '\u0396' => 'Z', '\u03B6' => 'z', '\u039F' => 'O', '\u03BF' => 'o', _ => c
                    }));
            return result.ToString();
        }
        private static IEnumerable<string> Variants(string value)
        {
            yield return value;
            var decoded = System.Net.WebUtility.HtmlDecode(value);
            yield return decoded;
            string? percent = null;
            try { percent = Uri.UnescapeDataString(decoded); } catch (UriFormatException) { }
            if (percent != null) yield return percent;
            foreach (Match match in Regex.Matches(decoded, @"(?<![A-Za-z0-9+/])[A-Za-z0-9+/]{16,}={0,2}(?![A-Za-z0-9+/])", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
            {
                if (match.Length > 4096) continue;
                byte[]? bytes = null;
                try { bytes = Convert.FromBase64String(match.Value.PadRight((match.Length + 3) / 4 * 4, '=')); } catch (FormatException) { }
                if (bytes != null) { yield return System.Text.Encoding.UTF8.GetString(bytes); yield return System.Text.Encoding.Unicode.GetString(bytes); }
            }
            foreach (Match match in Regex.Matches(decoded, @"\b(?:[0-9A-Fa-f]{2}){8,}\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
                if (match.Length <= 4096) { var bytes = Convert.FromHexString(match.Value); yield return System.Text.Encoding.UTF8.GetString(bytes); yield return System.Text.Encoding.Unicode.GetString(bytes); }
        }
    }

    private static void ResidueScannerOracle(Action<string, bool> check)
    {
        Mapping M(string value, string category) => new Mapping { OriginalValue = value, Category = category };
        var mappings = new[]
        {
            M("Marlon Dacanay", "PERSON"), M("Teresita Quirino", "PERSON"), M("Kestrel Dynamics Corp", "ORGANIZATION"),
            M("Acme", "ORGANIZATION"), M("ACC-1000042", "IDENTIFIER"), M("marlon.dacanay@example.test", "EMAIL"),
            M("Jose Abelardo Santos", "PERSON"), M("  ", "PERSON")
        };
        var tokens = new[] { "[PERSON_1]", "[ORG_2]", "Token-3", "Ümlaut-9", "\u0130stanbul-4", "kelvin-5", "" };
        string B64(string s, System.Text.Encoding e) => Convert.ToBase64String(e.GetBytes(s));
        string Hex(string s) => Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(s));
        var samples = new List<string>
        {
            "", "plain text with nothing in it", "Marlon Dacanay approved it", "marlon dacanay", "MARLON  DACANAY",
            "Dacanay Marlon", "Dacanay, Marlon", "Quirino Teresita", "Santos Jose Abelardo", "yanacaD nolraM", "noitaroC scimanyD letserK",
            "&#77;arlon Dacanay", "Marlon&nbsp;Dacanay", "Marlon%20Dacanay", "%4Darlon%20Dacanay", "Marlon&amp;#32;Dacanay",
            "Mar\u200Blon Dac\u200Danay", "M\u0430rlon Dac\u0430nay", "\u041Darlon Dacanay", "Marl\u043En Dacanay", "Marlon\u0301 Dacanay",
            "\uFF2D\uFF41\uFF52\uFF4C\uFF4F\uFF4E Dacanay", "Ｍarlon Dacanay",
            B64("Marlon Dacanay", System.Text.Encoding.UTF8), B64("Marlon Dacanay", System.Text.Encoding.Unicode),
            "prefix " + B64("Teresita Quirino", System.Text.Encoding.UTF8) + " suffix", Hex("Marlon Dacanay"), Hex("Kestrel Dynamics Corp"),
            "ACC-1000042", "ACC 1000042", "ACC\u2011" + "1000042", "ref ACC1000042x",
            "[PERSON_1] only", "[person_1] Marlon Dacanay", "[PERSON_1][ORG_2]Token-3", "TOKEN-3 Dacanay Marlon", "\u00DCMLAUT-9 Marlon Dacanay",
            "\u0131stanbul-4 Marlon Dacanay", "\u0130STANBUL-4 and Kestrel Dynamics Corp", "\u212Aelvin-5 Kestrel Dynamics Corp", "KELVIN-5 Quirino Teresita",
            "[PERSON_1] Marlon Dac[PERSON_1]anay", "Mar[ORG_2]lon Dacanay", "Kestrel Dynamics [ORG_2]",
            "marlon.dacanay@example.test", "marlon.dacanay&#64;example.test", "Acme only is short", "AcmeAcmeAcme",
            new string(' ', 5000), "Dacanay Marlon" + new string('x', 5000), B64(new string('A', 5000), System.Text.Encoding.UTF8),
            "No change here &amp; nothing at all", "&lt;b&gt;Marlon Dacanay&lt;/b&gt;", "100%", "%E0%A4%A", "Jose Abelardo Santos " + Hex("Jose Abelardo Santos"),
        };
        var rng = new Random(77);
        var pieces = samples.Where(s => s.Length is > 0 and < 200).ToList();
        for (var n = 0; n < 2500; n++)
            samples.Add(string.Join(rng.Next(3) == 0 ? "" : " ", Enumerable.Range(0, rng.Next(1, 6)).Select(_ => pieces[rng.Next(pieces.Count)])));
        var oldScanner = new OldResidue(mappings, tokens);
        var newScanner = new ResidueScanner(mappings, tokens);
        var maskDiffs = 0; var hiddenDiffs = 0; var hits = 0;
        foreach (var sample in samples)
        {
            if (!string.Equals(oldScanner.Mask(sample), newScanner.Mask(sample), StringComparison.Ordinal)) maskDiffs++;
            var o = oldScanner.FindHiddenVariant(sample);
            var nw = newScanner.FindHiddenVariant(sample);
            if (!ReferenceEquals(o, nw)) hiddenDiffs++;
            if (o != null) hits++;
        }
        check("residue Mask matches the previous implementation on " + samples.Count + " strings (" + maskDiffs + " differences)", maskDiffs == 0);
        check("residue FindHiddenVariant returns the same mapping on " + samples.Count + " adversarial strings (" + hits + " hits, " + hiddenDiffs + " differences)", hiddenDiffs == 0 && hits > 100);
        var packageDiffs = 0;
        foreach (var sample in samples.Where(s => !s.Contains('\0')).Take(600))
        {
            System.Xml.Linq.XDocument document;
            try { document = new System.Xml.Linq.XDocument(new System.Xml.Linq.XElement("root", new System.Xml.Linq.XAttribute("a", sample.Where(c => !char.IsControl(c)).Aggregate("", (s, c) => s + c)), new System.Xml.Linq.XElement("child", new System.Xml.Linq.XText(sample)))); }
            catch (ArgumentException) { continue; }
            if (!ReferenceEquals(oldScanner.FindPackageVariant(document), newScanner.FindPackageVariant(document))) packageDiffs++;
        }
        check("residue FindPackageVariant returns the same mapping (" + packageDiffs + " differences)", packageDiffs == 0);
        var noTokens = new ResidueScanner(mappings, Array.Empty<string>());
        check("scanner without tokens masks nothing", noTokens.Mask("Marlon [PERSON_1]") == "Marlon [PERSON_1]");
        // Speed: one scanner, many strings (typical audit of a large part).
        var corpus = Enumerable.Range(0, 20000).Select(i => "Requirement " + i + ": the system shall approve claims above 1000 within 30 days for the regional office.").ToList();
        var oldWatch = System.Diagnostics.Stopwatch.StartNew();
        var oldBuilt = new OldResidue(mappings, tokens);
        var oldCount = corpus.Count(s => oldBuilt.FindHiddenVariant(s) != null);
        oldWatch.Stop();
        var newWatch = System.Diagnostics.Stopwatch.StartNew();
        var newBuilt = new ResidueScanner(mappings, tokens);
        var newCount = corpus.Count(s => newBuilt.FindHiddenVariant(s) != null);
        newWatch.Stop();
        var maskOld = System.Diagnostics.Stopwatch.StartNew();
        for (var rep = 0; rep < 5; rep++) foreach (var s in corpus) oldBuilt.Mask(s);
        maskOld.Stop();
        var maskNew = System.Diagnostics.Stopwatch.StartNew();
        for (var rep = 0; rep < 5; rep++) foreach (var s in corpus) newBuilt.Mask(s);
        maskNew.Stop();
        Console.WriteLine($"MICRO A7: {corpus.Count} strings x {mappings.Length} mappings, {tokens.Length} tokens. FindHiddenVariant old {oldWatch.Elapsed.TotalMilliseconds:F0} ms, new {newWatch.Elapsed.TotalMilliseconds:F0} ms. Mask (5 repetitions) old {maskOld.Elapsed.TotalMilliseconds:F0} ms, new {maskNew.Elapsed.TotalMilliseconds:F0} ms. Single runs on a loaded machine.");
        check("residue speed-up leaves the same hit count", oldCount == newCount);
    }

    // ---- cache key constants hoisted out of the per-section loop; Candidate copy -------------------
    private static void CacheKeyAndCopyOracle(Action<string, bool> check)
    {
        var categories = (ISet<string>)typeof(LocalAiReview).GetField("Categories", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var temp = Path.Combine(Path.GetTempPath(), "optimization-key-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var runtime = Path.Combine(temp, "llama-server.exe"); var model = Path.Combine(temp, "model.gguf");
            File.WriteAllText(runtime, "fictional runtime"); File.WriteAllText(model, "fictional model");
            var text = SyntheticDocument(60_000, out var findings);
            var sections = DeepReview.Sections(text, 1000, 150);
            var anchors = DocumentPrivacyPolicy.ContextAnchors(text, DocumentPrivacyPolicy.Apply(text, findings));
            // Previous per-section formulas, serialised inside the loop.
            string OldRegular(string prompt) => ExportReviewCache.Configuration(runtime, model, prompt + LocalReviewJson.StrictPrompt + System.Text.Json.JsonSerializer.Serialize(LocalReviewJson.ResponseSchema(categories)));
            string OldAi(string name, string reviewerPrompt, string context) => ExportReviewCache.Configuration(runtime, model, name + reviewerPrompt + LocalReviewJson.StrictPrompt + context + LocalReviewJson.NuExtractInput("", categories) + LocalReviewJson.GemmaInput("", "") + System.Text.Json.JsonSerializer.Serialize(LocalReviewJson.ResponseSchema(categories)) + System.Text.Json.JsonSerializer.Serialize(LocalReviewJson.NuExtractResponseSchema(categories)));
            // New: the constant pieces are built once.
            var schemaJson = System.Text.Json.JsonSerializer.Serialize(LocalReviewJson.ResponseSchema(categories));
            var keyTail = LocalReviewJson.NuExtractInput("", categories) + LocalReviewJson.GemmaInput("", "") + schemaJson + System.Text.Json.JsonSerializer.Serialize(LocalReviewJson.NuExtractResponseSchema(categories));
            var equal = true; var checkedSections = 0;
            var oldWatch = System.Diagnostics.Stopwatch.StartNew();
            var oldKeys = new List<string>();
            for (var i = 0; i < sections.Count; i++)
            {
                var context = DocumentPrivacyPolicy.ReviewContract + DocumentPrivacyPolicy.Context(anchors, sections[i]);
                oldKeys.Add(OldRegular("SYSTEM PROMPT" + context) + "\n" + OldAi("Gemma", "reviewer prompt", context));
            }
            oldWatch.Stop();
            var newWatch = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < sections.Count; i++)
            {
                var context = DocumentPrivacyPolicy.ReviewContract + DocumentPrivacyPolicy.Context(anchors, sections[i]);
                var a = ExportReviewCache.Configuration(runtime, model, "SYSTEM PROMPT" + context + LocalReviewJson.StrictPrompt + schemaJson);
                var b = ExportReviewCache.Configuration(runtime, model, "Gemma" + "reviewer prompt" + LocalReviewJson.StrictPrompt + context + keyTail);
                equal &= oldKeys[i] == a + "\n" + b; checkedSections++;
            }
            newWatch.Stop();
            check("hoisted cache keys are byte-identical to the previous per-section keys (" + checkedSections + " sections, both apps' formulas)", equal && checkedSections > 40);
            check("cache key still depends on the section prompt", oldKeys.Distinct().Count() > 1);
            Console.WriteLine($"MICRO A10: {sections.Count} sections, cache keys old {oldWatch.Elapsed.TotalMilliseconds:F0} ms, new {newWatch.Elapsed.TotalMilliseconds:F0} ms (includes Configuration file stamps and hashing, which are unchanged). Single run, loaded machine.");
        }
        finally { Directory.Delete(temp, true); }

        // Candidate copy: memberwise equals the previous JSON round trip, and the list is not shared.
        var copy = typeof(DocumentPrivacyPolicy).GetMethod("Copy", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        Candidate OldCopy(Candidate candidate, string value, string? category = null)
        {
            var result = System.Text.Json.JsonSerializer.Deserialize<Candidate>(System.Text.Json.JsonSerializer.Serialize(candidate))!;
            result.Value = value; result.Category = category ?? candidate.Category;
            return result;
        }
        var samples = new List<Candidate>
        {
            new Candidate { Value = "Marlon Dacanay", Category = "PERSON", Confidence = .91, Source = "Qwen", Explanation = "Name \"quoted\" \u00e9\u4e2d", DetectionSources = new List<string> { "Qwen", "GLiNER", "Privacy Filter" }, RequiresContextReview = true },
            new Candidate { Value = "", Category = "", Confidence = 0, Source = "", Explanation = "", DetectionSources = new List<string>() },
            new Candidate { Value = "x", Category = "EMAIL", Confidence = 1, DetectionSources = null! },
            new Candidate { Value = "ACC-1", Category = "IDENTIFIER", Confidence = 0.1 + 0.2, Source = "Rules", DetectionSources = new List<string> { "", "a", "a" } },
            new Candidate { Value = "tiny", Category = "PERSON", Confidence = double.Epsilon, Explanation = new string('e', 5000), DetectionSources = Enumerable.Range(0, 200).Select(n => "s" + n).ToList() },
            new Candidate { Value = "big", Category = "PERSON", Confidence = double.MaxValue, DetectionSources = new List<string> { "line\nbreak", "tab\t" } }
        };
        // Every writable property set to a non-default value, so a field that only one app has cannot be dropped unnoticed.
        var full = new Candidate();
        foreach (var property in typeof(Candidate).GetProperties().Where(p => p.CanWrite))
        {
            object value = property.PropertyType == typeof(string) ? property.Name + " value"
                : property.PropertyType == typeof(bool) ? true
                : property.PropertyType == typeof(int) ? 3
                : property.PropertyType == typeof(double) ? 0.42
                : property.PropertyType == typeof(List<string>) ? new List<string> { "one", "two" }
                : throw new InvalidOperationException("Set a test value for Candidate." + property.Name);
            property.SetValue(full, value);
        }
        samples.Add(full);
        var same = true; var independent = true;
        foreach (var sample in samples)
            foreach (var (newValue, newCategory) in new (string, string?)[] { ("Renamed", null), ("Other Value", "ORGANIZATION"), ("", "") })
            {
                var oldResult = OldCopy(sample, newValue, newCategory);
                var newResult = (Candidate)copy.Invoke(null, new object?[] { sample, newValue, newCategory })!;
                same &= System.Text.Json.JsonSerializer.Serialize(oldResult) == System.Text.Json.JsonSerializer.Serialize(newResult);
                same &= oldResult.RequiresContextReview == newResult.RequiresContextReview && oldResult.Confidence.Equals(newResult.Confidence) && (oldResult.DetectionSources == null) == (newResult.DetectionSources == null);
                if (newResult.DetectionSources != null && sample.DetectionSources != null) independent &= !ReferenceEquals(newResult.DetectionSources, sample.DetectionSources) && newResult.DetectionSources.SequenceEqual(sample.DetectionSources);
            }
        check("Candidate copy equals the previous JSON round trip, including nested lists, nulls and extremes", same);
        check("Candidate copy never shares the source list", independent);
    }
}