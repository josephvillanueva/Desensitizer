using System.Net;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Desensitizer;

internal static class TokenBoundaryTests
{
    private const string Section = "Elena [PERSON_001] Vale met Nora Finch. Approval remains due in 30 days.";
    private const string Prompt = "Review exact identifying source spans.";
    private static readonly string[] NativeFields =
    {
        "Personal names", "Private organization names", "Vendor names", "Named business projects",
        "Named internal systems", "Named business products", "Named organizational departments",
        "Identifying places or addresses", "URLs", "Email addresses", "Phone numbers",
        "Private account, employee, transaction or reference identifiers"
    };

    public static void Run(Action<string, bool> check)
    {
#if AI_APP
        foreach (var reviewer in new[] { "Qwen", "NuExtract", "Gemma" }) RunReviewer(check, reviewer);
#else
        RunReviewer(check, "Qwen");
#endif
    }

    private static void RunReviewer(Action<string, bool> check, string reviewer)
    {
        using (var handler = new Handler(i => Envelope(reviewer, i == 0 ? "Elena Vale" : "Nora Finch")))
        using (var client = Client(handler))
        using (var cache = new ExportReviewCache())
        {
            var result = cache.Review("boundary", Section, () => Review(client, reviewer, Section), default);
            check(reviewer + " token boundary: synthetic joined name triggers an independent literal-source request", handler.Requests.Count == 2);
            check(reviewer + " token boundary: returned finding is exact original source text", result.Count == 1 && result[0].Value == "Nora Finch" && Section.Contains(result[0].Value, StringComparison.Ordinal));
            check(reviewer + " token boundary: first request retains the established masked source", Input(reviewer, handler.Requests[0]).Contains(Regex.Replace(Section, @"\[[A-Z_]+_\d{3,}\]", " "), StringComparison.Ordinal));
            check(reviewer + " token boundary: fallback retains literal protected-token boundaries", Input(reviewer, handler.Requests[1]).Contains(Section, StringComparison.Ordinal));
            check(reviewer + " token boundary: fallback keeps model and sampling settings", handler.Requests.All(UnchangedSettings));
            cache.Review("boundary", Section, () => Review(client, reviewer, Section), default);
            check(reviewer + " token boundary: only successful grounded result is cached", handler.Requests.Count == 2 && cache.Count == 1 && cache.Hits == 1);
            if (reviewer == "NuExtract")
                check("NuExtract token boundary: fallback retains the native template and single user turn", handler.Requests.All(NativeRequest));
        }

        using (var handler = new Handler(_ => Envelope(reviewer, "Elena Vale")))
        using (var client = Client(handler))
        using (var cache = new ExportReviewCache())
        {
            var failure = Catch(() => cache.Review("rejected", Section, () => Review(client, reviewer, Section), default));
            check(reviewer + " token boundary: repeated invented joined spans fail within four requests", failure is InvalidDataException && handler.Requests.Count == 4);
            check(reviewer + " token boundary: rejected joined span never becomes a successful empty cache result", cache.Count == 0);
            var outcome = new LocalReviewResult();
            if (failure != null) outcome.FailedSections.Add(new SectionFailure { Reviewer = reviewer, SectionIndex = 1, SectionCount = 1, Reason = LocalReviewResult.SafeReason(failure) });
            check(reviewer + " token boundary: failed fallback remains incomplete and private", !outcome.Complete && outcome.Warning.Contains("must not be released") && !outcome.Warning.Contains("Elena") && !outcome.Warning.Contains("Nora"));
        }

        using (var handler = new Handler(i => Envelope(reviewer, i % 2 == 0 ? "Elena Vale" : "Elena [PERSON_001] Vale")))
        using (var client = Client(handler))
        {
            var failure = Catch(() => Review(client, reviewer, Section));
            check(reviewer + " token boundary: a literal composite containing a protected token stays blocked", failure is InvalidDataException && handler.Requests.Count == 4);
        }

        using (var handler = new Handler(i => Envelope(reviewer, i == 0 ? "Elena Vale" : "[PERSON_001]")))
        using (var client = Client(handler))
        {
            var result = Review(client, reviewer, Section);
            check(reviewer + " token boundary: an existing token alone is not returned as a new identifier", result.Count == 0 && handler.Requests.Count == 2);
        }

        const string ordinary = "Nora Finch approves within 30 days. [PERSON_001] has already been protected.";
        using (var handler = new Handler(_ => Envelope(reviewer, "Nora Finch")))
        using (var client = Client(handler))
        {
            var result = Review(client, reviewer, ordinary);
            check(reviewer + " token boundary: normal literal findings do not add a request", result.Single().Value == "Nora Finch" && handler.Requests.Count == 1);
            check(reviewer + " token boundary: normal request prompt is unchanged", reviewer == "NuExtract" ? NativeRequest(handler.Requests[0]) : Instructions(reviewer, handler.Requests[0]) == Prompt);
        }
    }

    private static List<Candidate> Review(HttpClient client, string reviewer, string section)
    {
        var method = typeof(LocalAiReview).GetMethod("ReviewSection", BindingFlags.NonPublic | BindingFlags.Static)!;
#if AI_APP
        var definitionType = typeof(LocalAiReview).GetNestedType("ReviewerDefinition", BindingFlags.NonPublic)!;
        var definition = Activator.CreateInstance(definitionType, true)!;
        definitionType.GetProperty("Name")!.SetValue(definition, reviewer);
        definitionType.GetProperty("Prompt")!.SetValue(definition, Prompt);
        definitionType.GetProperty("Source")!.SetValue(definition, "AI " + reviewer);
        // ReviewSection appends reviewer.Prompt to this context on its first call.
        object?[] arguments = { client, definition, section, CancellationToken.None, "", 0 };
#else
        object?[] arguments = { client, section, CancellationToken.None, Prompt, 0 };
#endif
        try { return (List<Candidate>)method.Invoke(null, arguments)!; }
        catch (TargetInvocationException exception) when (exception.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    private static string Envelope(string reviewer, string value)
    {
        string content;
        if (reviewer == "NuExtract")
        {
            var fields = NativeFields.ToDictionary(field => field, _ => Array.Empty<string>());
            fields["Personal names"] = new[] { value };
            content = JsonSerializer.Serialize(fields);
        }
        else content = JsonSerializer.Serialize(new { entities = new[] { new { value, category = "PERSON" } } });
        return reviewer == "Gemma"
            ? JsonSerializer.Serialize(new { content, stop_type = "eos", truncated = false })
            : JsonSerializer.Serialize(new { choices = new[] { new { message = new { content }, finish_reason = "stop" } } });
    }

    private static string Input(string reviewer, string body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        return reviewer == "Gemma" ? root.GetProperty("prompt").GetString()! : root.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString()!;
    }

    private static string Instructions(string reviewer, string body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (reviewer != "Gemma") return root.GetProperty("messages")[0].GetProperty("content").GetString()!;
        var prompt = root.GetProperty("prompt").GetString()!;
        const string prefix = "<start_of_turn>user\n";
        return prompt[prefix.Length..prompt.IndexOf("\n\nDOCUMENT:", StringComparison.Ordinal)];
    }

    private static bool UnchangedSettings(string body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        return root.GetProperty("temperature").GetDouble() == 0 && !root.GetProperty("stream").GetBoolean()
            && (root.TryGetProperty("max_tokens", out var maximum) ? maximum.GetInt32() : root.GetProperty("n_predict").GetInt32()) == 1600;
    }

    private static bool NativeRequest(string body)
    {
        using var document = JsonDocument.Parse(body);
        var messages = document.RootElement.GetProperty("messages");
        return messages.GetArrayLength() == 1 && messages[0].GetProperty("role").GetString() == "user"
            && messages[0].GetProperty("content").GetString()!.StartsWith("# Template:\n", StringComparison.Ordinal);
    }

    private static HttpClient Client(Handler handler) => new(handler) { BaseAddress = new Uri("http://127.0.0.1:1") };
    private static Exception? Catch(Action action) { try { action(); return null; } catch (Exception failure) { return failure; } }

    private sealed class Handler(Func<int, string> response) : HttpMessageHandler
    {
        public List<string> Requests { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Requests.Add(await request.Content!.ReadAsStringAsync(token));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response(Requests.Count - 1)) };
        }
    }
}
