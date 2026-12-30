using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Desensitizer;

// Text replacement helpers for Open XML parts.
internal static class OoxmlText
{
    // Replaces inside text nodes that together form one string (the runs of a
    // paragraph, a shared string or a comment). A value split across runs is
    // found and replaced; the first run keeps the replacement and later runs lose
    // the covered characters. Same algorithm as the Word pipeline.
    public static void ReplaceInRuns(List<XElement> nodes, List<Mapping> map, bool forward)
    {
        if (nodes.Count == 0 || map.Count == 0) return;
        var markerPrefix = Guid.NewGuid().ToString("N") + "_";
        var paragraphMap = forward ? OccurrenceIdentity.ForParagraph(string.Concat(nodes.Select(n => n.Value)), map) : map;
        var replacements = paragraphMap.Select((mapping, index) => new
        {
            From = forward ? mapping.OriginalValue : mapping.Token,
            To = forward ? mapping.Token : mapping.OriginalValue,
            // Terminate the index so marker 1 cannot consume the start of marker 10.
            Marker = markerPrefix + index + "\uE001",
        }).ToList();
        foreach (var r in replacements) DocumentProcessor.ReplaceAcrossRuns(nodes, r.From, r.Marker, forward);
        foreach (var r in replacements) DocumentProcessor.ReplaceAcrossRuns(nodes, r.Marker, r.To, false);
    }

    // Excel uses && for a printed ampersand. Consume escaped pairs as part of
    // literal text, even when the next letter could start a formatting field.
    private static readonly Regex HeaderPart = new(
        @"(?<literal>(?:[^&]+|&&)+)|(?<style>&""[^""]*""|&K(?:[0-9A-Fa-f]{6}|[0-9A-Fa-f]{2}(?:[+-][0-9]{2}|\.[+-][0-9]{3}))|&\d+|&[BIUESXY])|&[LCRPNDTZFAG]|&",
        RegexOptions.CultureInvariant);

    // Section selectors route subsequent content. Returning to a section appends
    // to its previous text, even when another section was written in between.
    private static IEnumerable<List<Match>> PrintSections(IEnumerable<Match> parts)
    {
        var sections = new Dictionary<string, List<Match>>();
        var current = "&C";
        foreach (var part in parts)
        {
            if (part.Value is "&L" or "&C" or "&R")
            {
                current = part.Value;
                continue;
            }
            if (!sections.TryGetValue(current, out var section))
            {
                section = new List<Match>();
                sections.Add(current, section);
            }
            section.Add(part);
        }
        return sections.Values;
    }

    private static bool Literal(Match part) => part.Groups["literal"].Success;
    private static string Visible(Match part) => part.Value.Replace("&&", "&");

    public static string MapHeader(string text, List<Mapping> mappings, bool forward)
    {
        var parts = HeaderPart.Matches(text).Cast<Match>().ToArray();
        var literals = parts.Where(Literal).ToDictionary(part => part.Index, part => new XElement("t", Visible(part)));
        foreach (var section in PrintSections(parts))
        {
            var runs = new List<XElement>();
            void ApplyRuns()
            {
                if (runs.Count == 1)
                    runs[0].Value = FormatSupport.Apply(runs[0].Value, mappings, forward);
                else if (runs.Count > 1)
                    ReplaceInRuns(runs, mappings, forward);
                runs.Clear();
            }

            foreach (var part in section)
            {
                if (Literal(part)) runs.Add(literals[part.Index]);
                else if (!part.Groups["style"].Success) ApplyRuns(); // A dynamic field interrupts a name.
            }
            ApplyRuns();
        }
        return string.Concat(parts.Select(part => literals.TryGetValue(part.Index, out var node)
            ? node.Value.Replace("&", "&&") : part.Value));
    }

    public static IEnumerable<string> HeaderPieces(string text) =>
        HeaderPart.Matches(text).Cast<Match>().Where(Literal).Select(Visible);

    public static IEnumerable<string> HeaderSections(string text) =>
        PrintSections(HeaderPart.Matches(text).Cast<Match>())
            .Select(section => string.Concat(section.Where(Literal).Select(Visible)));

    public static string PlainHeader(string text) =>
        string.Join(" ", PrintSections(HeaderPart.Matches(text).Cast<Match>()).Select(section =>
            string.Concat(section.Select(part => Literal(part) ? Visible(part) : part.Groups["style"].Success ? "" : " ")).Trim())
            .Where(section => section.Length > 0));

    public static string Joined(IEnumerable<XElement> nodes) => string.Concat(nodes.Select(n => n.Value));

    // A line-safe form of text for the review text: line breaks and tabs become one space.
    public static string Flat(string value) =>
        value.IndexOfAny(new[] { '\r', '\n', '\t' }) < 0 ? value : Regex.Replace(value, @"[\r\n\t]+", " ").Trim();

    // Applies a change to the contents of every string literal in a formula and
    // leaves everything else, including quoted sheet names, exactly as written.
    public static string RewriteFormula(string formula, Func<string, string> change)
    {
        if (formula.IndexOf('"') < 0) return formula;
        var result = new StringBuilder();
        var i = 0;
        while (i < formula.Length)
        {
            var c = formula[i];
            if (c == '\'')
            {
                var start = i++;
                while (i < formula.Length)
                {
                    if (formula[i] == '\'') { if (i + 1 < formula.Length && formula[i + 1] == '\'') { i += 2; continue; } i++; break; }
                    i++;
                }
                result.Append(formula, start, i - start);
            }
            else if (c == '"')
            {
                i++;
                var content = new StringBuilder();
                var closed = false;
                while (i < formula.Length)
                {
                    if (formula[i] == '"') { if (i + 1 < formula.Length && formula[i + 1] == '"') { content.Append('"'); i += 2; continue; } i++; closed = true; break; }
                    content.Append(formula[i++]);
                }
                if (!closed) throw new System.IO.InvalidDataException("A formula has a text value without a closing quote. The file is damaged.");
                result.Append('"').Append(change(content.ToString()).Replace("\"", "\"\"")).Append('"');
            }
            else { result.Append(c); i++; }
        }
        return result.ToString();
    }

    // The string literals of a formula, decoded.
    public static List<string> Literals(string formula)
    {
        var found = new List<string>();
        RewriteFormula(formula, s => { found.Add(s); return s; });
        return found;
    }

    private static readonly Regex ExternalReference = new(@"'?\[\d+\][^!]*!", RegexOptions.CultureInvariant);

    // True when a formula points into another workbook ([1]Sheet1!A1).
    public static bool HasExternalReference(string formula)
    {
        // Blank the literals first so quoted text such as "[1]x!" is not mistaken for a link.
        var stripped = RewriteFormula(formula, _ => "");
        return ExternalReference.IsMatch(stripped);
    }
}
