using System.IO.Compression;
using System.Xml.Linq;
using Desensitizer;

internal static class DocumentIdentityTests
{
    public static void Run(Action<string, bool> check)
    {
        List<Candidate> Complete(string text, params Candidate[] seed) => FindingPostProcessor.Complete(text, seed);
        bool Has(IEnumerable<Candidate> candidates, string value, string category) => candidates.Any(c => c.Value == value && c.Category == category);
        const string code = "FDS_NACRE_v2.1";
        const string title = "Nacre Claims System";
        const string unit = "Cloud Solutions and Engineering Group";
        var cover = "Functional Design Specification\nfor\n\n" + title + "\n\nDocument Code: " + code + "\nThe system shall approve claims within 30 days.";
        var coverFindings = Complete(cover);
        check("document label finds private code without a model", Has(coverFindings, code, "IDENTIFIER"));
        check("code corroborates exact private cover title", Has(coverFindings, title, "SYSTEM"));
        check("document type and whole requirement are preserved", !coverFindings.Any(c => c.Value.Contains("Specification") || c.Value.Contains("shall") || c.Value == "30"));
        check("two-line label finds exact document code", Has(Complete("Document Identifier\nSRS_KELP_23.4"), "SRS_KELP_23.4", "IDENTIFIER"));
        var flat = "Document Code\nDocument Title\nEffectivity Date\nPage\nBRD_ARC_v1.2\nBusiness Requirement Document\nfor ARC Routing System\n1/3/2026\n24";
        var flatFindings = Complete(flat);
        check("flattened document-control table finds code", Has(flatFindings, "BRD_ARC_v1.2", "IDENTIFIER"));
        check("flattened document-control title retains acronym span", Has(flatFindings, "ARC Routing System", "SYSTEM"));
        check("document-control dates pages and versions are not codes", !flatFindings.Any(c => c.Value is "1/3/2026" or "24" or "1.2"));
        check("version-only document code remains structural", !Complete("Document Code: v3.2").Any());
        check("requirement identifiers stay business structure", !Complete("Document Code: FR-12001\nDocument ID: REQ-5200\nFR-34001: Approval required").Any());
        check("unlabelled private-shaped text is not inferred as document code", !Complete("See version FDS_NACRE_v2.1 in the release notes.").Any(c => c.Value == code));
        check("generic cover title remains readable", !Complete("Business Requirement Document\nfor\nRefund Management System\nDocument Code: BRD_RMS_v3.1").Any(c => c.Value == "Refund Management System"));
        check("matching ordinary feature word is insufficient name evidence", !Complete("Business Requirement Document\nfor\nREFUND Management System\nDocument Code: BRD_REFUND_v3.1").Any(c => c.Category == "SYSTEM"));
        check("uncorroborated named-looking title is not invented", !Complete("Functional Design Specification\nfor\nNacre Claims System\nDocument Code: FDS_OTHER_v2.1").Any(c => c.Value == title));
        check("document label does not consume next heading", !Complete("Document Code\nDocument Title\nVersion\n1.0").Any());
        var units = "AMBR\n" + unit + "\n\nReviewed by:\n" + unit;
        var seed = new Candidate { Value = "AMBR\n" + unit, Category = "VENDOR", Confidence = .7, Source = "Fictional model finding" };
        var unitFindings = Complete(units, seed);
        check("grounded compound contributes exact separately occurring unit", Has(unitFindings, unit, "DEPARTMENT"));
        check("unit recovery requires actual compound occurrence", !Complete(unit, seed).Any(c => c.Value == unit));
        check("generic department label is not promoted from compound", !Complete("AMBR\nInformation Technology Department", new Candidate() { Value = "AMBR\nInformation Technology Department", Category = "VENDOR" }).Any(c => c.Category == "DEPARTMENT"));
        check("multiline requirement is not a named unit", !Complete("AMBR\nApproval Workflow and Review Group", new Candidate() { Value = "AMBR\nApproval Workflow and Review Group", Category = "ORGANIZATION" }).Any(c => c.Category == "DEPARTMENT"));
        var second = Complete(cover, coverFindings.ToArray());
        check("repeated postprocessing retains exact cover title and code", Has(second, title, "SYSTEM") && Has(second, code, "IDENTIFIER"));
        var protectedText = "Functional Design Specification\nfor\n[SYSTEM_001]\nDocument Code: [IDENTIFIER_001]\n";
        check("already protected document controls do not invent new identifiers", !Complete(protectedText).Any());
        var oldCode = new Candidate { Value = code, Category = "PROJECT", Confidence = 0 };
        var oldCodeResult = DocumentPrivacyPolicy.Apply(cover, new[] { oldCode });
        check("saved exact document-code category survives additive detection", Has(oldCodeResult, code, "PROJECT") && !Has(oldCodeResult, code, "IDENTIFIER"));
        var oldUnit = new Candidate { Value = unit, Category = "VENDOR", Confidence = 0 };
        var oldUnitResult = DocumentPrivacyPolicy.Apply(units, new[] { seed, oldUnit });
        check("saved exact named-unit category survives additive detection", Has(oldUnitResult, unit, "VENDOR") && !Has(oldUnitResult, unit, "DEPARTMENT"));
        check("new detection can still classify a document code as an identifier", Has(Complete(cover, oldCode), code, "IDENTIFIER"));
        WordTableRoundtrip(check, Complete, Has);
    }

    private static void WordTableRoundtrip(Action<string, bool> check,
        Func<string, Candidate[], List<Candidate>> complete,
        Func<IEnumerable<Candidate>, string, string, bool> has)
    {
        var folder = Path.Combine(Path.GetTempPath(), "DocumentIdentity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var source = Path.Combine(folder, "source.docx");
            var output = Path.Combine(folder, "protected.docx");
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            XElement P(string text) => new(w + "p", new XElement(w + "r", new XElement(w + "t", text)));
            XElement Cell(string text) => new(w + "tc", P(text));
            var body = new XElement(w + "body",
                P("Business Requirement Document"), P("for"), P("VELOR Asset System"),
                new XElement(w + "tbl",
                    new XElement(w + "tr", new[] { "Document Code", "Document Title", "Effectivity Date", "Page" }.Select(Cell)),
                    new XElement(w + "tr", new[] { "BRD_VELOR_v1.1", "Business Requirement Document for VELOR Asset System", "2/4/2026", "12" }.Select(Cell))),
                new XElement(w + "tbl", new XElement(w + "tr", Cell("Rule"), Cell("Value")),
                    new XElement(w + "tr", Cell("Approval deadline"), Cell("30 days")),
                    new XElement(w + "tr", Cell("User Access Matrix"), Cell("Keep business roles readable"))));
            using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
            {
                void Entry(string name, string text) { using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write(text); }
                Entry("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
                Entry("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
                Entry("word/document.xml", new XDocument(new XElement(w + "document", body)).ToString(SaveOptions.DisableFormatting));
            }
            var text = DocumentProcessor.ReadText(source);
            var findings = complete(text, Array.Empty<Candidate>());
            check("actual Word table extraction retains code/title evidence", has(findings, "BRD_VELOR_v1.1", "IDENTIFIER") && has(findings, "VELOR Asset System", "SYSTEM"));
            var selected = findings.Where(c => c.Category is "IDENTIFIER" or "SYSTEM").ToList();
            var mappings = selected.Select((c, i) => new Mapping { OriginalValue = c.Value, NormalizedValue = Project.Normalize(c.Value), Category = c.Category, Token = "[" + c.Category + "_" + (i + 1).ToString("000") + "]", Approved = true }).ToList();
            DocumentProcessor.Desensitize(source, output, mappings);
            var after = DocumentProcessor.ReadText(output);
            check("Word export removes exact private title and code", !after.Contains("VELOR Asset System") && !after.Contains("BRD_VELOR_v1.1"));
            check("Word export preserves table business content quantities and labels", after.Contains("Approval deadline") && after.Contains("30 days") && after.Contains("User Access Matrix") && after.Contains("Document Code") && after.Contains("2/4/2026") && after.Contains("12"));
            PreservationAudit.AssertPreserved(source, output, mappings);
            // An older project may have accepted exactly the same private code
            // as PROJECT. New supplemental detection must not drop that token.
            var legacy = mappings.Select(m => new Mapping { OriginalValue = m.OriginalValue, NormalizedValue = m.NormalizedValue,
                Category = m.Category == "IDENTIFIER" ? "PROJECT" : m.Category, Token = m.Token, Approved = true }).ToList();
            var legacyOutput = Path.Combine(folder, "legacy-protected.docx");
            DocumentProcessor.Desensitize(source, legacyOutput, legacy);
            var legacyText = DocumentProcessor.ReadText(legacyOutput);
            check("legacy exact approved code exports without policy-drop bypass", !legacyText.Contains("BRD_VELOR_v1.1") && legacyText.Contains("30 days") && legacyText.Contains("User Access Matrix"));
            PreservationAudit.AssertPreserved(source, legacyOutput, legacy);
            using var archive = ZipFile.OpenRead(output);
            using var stream = archive.GetEntry("word/document.xml")!.Open();
            var document = XDocument.Load(stream);
            check("Word export preserves native table and cell structure", document.Descendants(w + "tbl").Count() == 2 && document.Descendants(w + "tc").Count() == 14);
        }
        finally { Directory.Delete(folder, true); }
    }
}
