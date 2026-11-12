using System.Security.Cryptography;
using System.Text.Json;
using Desensitizer;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

// A name beside a username is two identifying components. Keeping the
// combined literal span is conservative, but it must not borrow a token whose
// restoration value lacks or changes the username. Fictional values only.
public static class CompositePersonTests
{
    private const string Name = "Elena A. Vale";
    private const string First = Name + "  Eavale";
    private const string Second = Name + "  ElenaVale";
    private const string FileId = "fictional-composite-document";
    private static Mapping Map(string value, string token) => new()
    {
        OriginalValue = value, NormalizedValue = Project.Normalize(value), Category = "PERSON", Token = token,
        SourceFileIds = new() { FileId }, Approved = true
    };

    public static void Run(Chk check)
    {
        check("Composite identity: name-only and name/username are not restoration aliases", !PersonIdentity.AreAliases(Name, First) && !PersonIdentity.AreAliases(First, Name));
        check("Composite identity: different usernames do not share one restoration value", !PersonIdentity.AreAliases(First, Second) && !PersonIdentity.AreAliases(Second, First));
        check("Composite identity: identical combined values remain aliases", PersonIdentity.AreAliases(First, First.ToUpperInvariant()));
        check("Composite identity: reversed simple names still match", PersonIdentity.AreAliases("Vale, Elena A.", Name));
        check("Composite identity: diacritic and honorific normalization still work", PersonIdentity.AreAliases("Dr. Eléna A. Vale", Name));
        check("Composite identity: a short name remains ambiguous", !PersonIdentity.AreAliases("Elena", Name));

        var project = Project.New("Fictional composite identity", "Fictional test phrase 2026!");
        project.Files.Add(new FileRecord { Id = FileId });
        var name = project.EnsureMapping(Name, "PERSON", true, sourceFileId: FileId);
        var first = project.EnsureMapping(First, "PERSON", true, sourceFileId: FileId);
        var second = project.EnsureMapping(Second, "PERSON", true, sourceFileId: FileId);
        project.ConsolidatePersonAliases();
        check("Composite identity: automatic allocation keeps each combined restoration value separate", new[] { name.Token, first.Token, second.Token }.Distinct().Count() == 3);
        var tokens = project.Mappings.Select(m => m.Token).ToArray();
        project.ConsolidatePersonAliases();
        check("Composite identity: fresh token assignment is stable", tokens.SequenceEqual(project.Mappings.Select(m => m.Token)));
        var preview = UiRehydratePreview.Analyze(string.Join(" ", tokens), project.Mappings);
        check("Composite identity: new distinct tokens pass restoration preview without aliases", preview.CanRestore && preview.ConflictingTokenCount == 0 && preview.AliasTokenCount == 0);

        var legacy = Project.New("Fictional legacy composite", "Fictional test phrase 2026!");
        legacy.Files.Add(new FileRecord { Id = FileId });
        legacy.Mappings.AddRange(new[] { Map(Name, "[PERSON_011]"), Map(First, "[PERSON_011]"), Map(Second, "[PERSON_011]") });
        var decisions = legacy.Mappings.Select(m => m.Decision).ToArray();
        legacy.ConsolidatePersonAliases();
        check("Composite legacy: conflicting saved tokens are never silently reassigned", legacy.Mappings.All(m => m.Token == "[PERSON_011]"));
        check("Composite legacy: consolidation preserves analyst decisions", decisions.SequenceEqual(legacy.Mappings.Select(m => m.Decision)));
        check("Composite legacy: incompatible component meanings are detected", PersonIdentity.HasLegacyCompositeTokenConflict(legacy.Mappings));
        preview = UiRehydratePreview.Analyze("[PERSON_011]", legacy.Mappings);
        check("Composite legacy: restoration blocks a token with lost username meaning", !preview.CanRestore && preview.ConflictingTokenCount == 1 && preview.AliasTokenCount == 0);
        check("Composite legacy: recovery guidance explains a fresh project without private values", preview.Warning.Contains("fresh project") && preview.Warning.Contains("usernames") && !preview.Warning.Contains(Name) && !preview.Warning.Contains("[PERSON_011]"));
        var reloaded = JsonSerializer.Deserialize<Project>(JsonSerializer.Serialize(legacy))!;
        reloaded.EnsureFileProvenance();
        check("Composite legacy: ordinary project-session normalization preserves historic tokens", reloaded.Mappings.All(m => m.Token == "[PERSON_011]") && !UiRehydratePreview.Analyze("[PERSON_011]", reloaded.Mappings).CanRestore);
        foreach (var protection in new[] { "manual", "keep", "context", "custom" })
        {
            var rows = new List<Mapping> { Map(Name, protection == "custom" ? "[CUSTOM_PERSON]" : "[PERSON_011]"), Map(First, protection == "custom" ? "[CUSTOM_PERSON]" : "[PERSON_011]") };
            rows[1].IsManual = protection == "manual"; rows[1].Ignored = protection == "keep"; rows[1].RequiresContextReview = protection == "context";
            var before = JsonSerializer.Serialize(rows);
            PersonIdentity.Consolidate(rows);
            check("Composite legacy: " + protection + " choice remains unchanged", JsonSerializer.Serialize(rows) == before);
            check("Composite legacy: " + protection + " composite conflict remains blocked", !UiRehydratePreview.Analyze(rows[0].Token, rows).CanRestore);
        }
        foreach (var suffix in new[] { "Eavale", "Eavale_", "Eavale.", "EV", "δοκιμή" })
        {
            var one = Name + "  " + suffix + "1"; var two = Name + "  " + suffix + "2";
            check("Composite numeric: distinct " + suffix + " suffixes retain identity components", !PersonIdentity.AreAliases(one, two));
            var fresh = Project.New("Fictional numbered usernames", "not saved");
            var left = fresh.EnsureMapping(one, "PERSON", true, sourceFileId: FileId);
            var right = fresh.EnsureMapping(two, "PERSON", true, sourceFileId: FileId);
            fresh.ConsolidatePersonAliases();
            check("Composite numeric: allocation keeps " + suffix + " suffixes separate", left.Token != right.Token);
            var numericLegacy = new List<Mapping> { Map(one, "[PERSON_031]"), Map(two, "[PERSON_031]") };
            PersonIdentity.Consolidate(numericLegacy);
            check("Composite numeric legacy: historical letters-only parsing preserves " + suffix + " token meanings", numericLegacy.All(m => m.Token == "[PERSON_031]") && PersonIdentity.HasLegacyCompositeTokenConflict(numericLegacy));
            check("Composite numeric legacy: incompatible " + suffix + " components block restoration", !UiRehydratePreview.Analyze("[PERSON_031]", numericLegacy).CanRestore);
        }
        check("Composite separator: dot and underscore usernames are not spelling aliases", !PersonIdentity.AreAliases(Name + " elena.vale", Name + " elena_vale"));
        RoundTrip(check, project, legacy);
    }

    private static void RoundTrip(Chk check, Project project, Project legacy)
    {
        var folder = Path.Combine(Path.GetTempPath(), "desensitizer-composite-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var numberedFirst = Name + "  Eavale_1"; var numberedSecond = Name + "  Eavale_2";
            project.EnsureMapping(numberedFirst, "PERSON", true, sourceFileId: FileId);
            project.EnsureMapping(numberedSecond, "PERSON", true, sourceFileId: FileId);
            project.ConsolidatePersonAliases();
            var source = Path.Combine(folder, "fictional-source.docx");
            var output = Path.Combine(folder, "fictional-protected.docx");
            var restored = Path.Combine(folder, "fictional-restored.docx");
            using (var document = WordprocessingDocument.Create(source, WordprocessingDocumentType.Document))
            {
                var main = document.AddMainDocumentPart();
                main.Document = new Document(new Body(
                    Paragraph("Release the refund within 30 days after approval."), Paragraph(Name), Paragraph(numberedFirst), Paragraph(numberedSecond),
                    new Table(new TableRow(new TableCell(Paragraph(First)), new TableCell(Paragraph("Amount <= 5000"))),
                              new TableRow(new TableCell(Paragraph(Second)), new TableCell(Paragraph("Status must be Approved"))))));
                main.Document.Save();
            }
            var hash = SHA256.HashData(File.ReadAllBytes(source));
            var text = DocumentProcessor.ReadText(source);
            DocumentProcessor.Desensitize(source, output, project.Mappings);
            var protectedText = DocumentProcessor.ReadText(output);
            check("Composite DOCX: every selected literal is protected without losing table/rule text", !protectedText.Contains(Name) && !protectedText.Contains("Eavale", StringComparison.OrdinalIgnoreCase) && !protectedText.Contains("ElenaVale", StringComparison.OrdinalIgnoreCase) && protectedText.Contains("Amount <= 5000") && protectedText.Contains("within 30 days"));
            check("Composite DOCX: each exact combined value receives its distinct token", project.Mappings.All(m => protectedText.Contains(m.Token)));
            var unknown = DocumentProcessor.Rehydrate(output, restored, project.Mappings);
            check("Composite DOCX: names and both adjacent username examples restore exactly", unknown == 0 && DocumentProcessor.ReadText(restored) == text);
            check("Composite DOCX: source bytes remain unchanged", hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(source))));

            var encrypted = Path.Combine(folder, "fictional-project.dsproj");
            ProjectStore.Save(encrypted, legacy);
            var loaded = ProjectStore.Load(encrypted, legacy.Passphrase);
            loaded.EnsureFileProvenance();
            check("Composite legacy: encrypted save/load retains original token meaning and the conflict", loaded.Mappings.All(m => m.Token == "[PERSON_011]") && !UiRehydratePreview.Analyze("[PERSON_011]", loaded.Mappings).CanRestore);
            var returned = Path.Combine(folder, "fictional-legacy-returned.txt");
            var destination = Path.Combine(folder, "fictional-legacy-restored.txt");
            File.WriteAllText(returned, "[PERSON_011] requested a refund.");
            File.WriteAllText(destination, "Existing destination must stay unchanged.");
            var originalBytes = File.ReadAllBytes(returned); var destinationBytes = File.ReadAllBytes(destination);
            Exception? error = null;
            try { DocumentProcessor.Rehydrate(returned, destination, loaded.Mappings); } catch (Exception caught) { error = caught; }
            check("Composite legacy: direct restoration API refuses incompatible components", error is InvalidDataException && !error.ToString().Contains(Name) && error.Message.Contains("fresh project"));
            check("Composite legacy: refused direct restoration leaves source and existing destination unchanged", originalBytes.SequenceEqual(File.ReadAllBytes(returned)) && destinationBytes.SequenceEqual(File.ReadAllBytes(destination)));
            check("Composite legacy: refused restoration leaves no temporary output", Directory.GetFiles(folder, "*.dstmp").Length == 0);
            var unrelated = Map("Marcus Rowan", "[PERSON_022]");
            File.WriteAllText(returned, unrelated.Token);
            DocumentProcessor.Rehydrate(returned, destination, loaded.Mappings.Concat(new[] { unrelated }));
            check("Composite legacy: absent conflicting token does not block unrelated restoration", File.ReadAllText(destination) == unrelated.OriginalValue);
        }
        finally { Directory.Delete(folder, true); }
    }

    private static Paragraph Paragraph(string value) => new(new Run(new Text(value) { Space = SpaceProcessingModeValues.Preserve }));
}
