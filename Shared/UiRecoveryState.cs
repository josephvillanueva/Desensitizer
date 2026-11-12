using System;
using System.Collections.Generic;
using System.Linq;

namespace Desensitizer;

public enum UiRecoveryOperation { Scan, DeepCheck, Export }

public sealed record UiRecoveryRequest(UserIssue Issue, FileRecord? File);

// Window-local state only. It never changes a finding, a safety result or a saved project.
public sealed class UiRecoveryState
{
    private object? session;
    private bool bound;
    private readonly Queue<UiRecoveryRequest> pending = new();
    private UiRecoveryRequest? active;
    private readonly Dictionary<(UiRecoveryOperation Operation, string File), IssueKind> failures = new();

    public int PendingCount => pending.Count;

    public void Bind(object? currentSession)
    {
        if (bound && ReferenceEquals(session, currentSession)) return;
        Reset(currentSession);
    }

    public void Reset(object? currentSession)
    {
        session = currentSession;
        bound = true;
        pending.Clear();
        active = null;
        failures.Clear();
    }

    public void Enqueue(UserIssue issue, FileRecord? file)
    {
        bool Same(UiRecoveryRequest request) => request.Issue.Kind == issue.Kind &&
            string.Equals(request.File?.Id, file?.Id, StringComparison.Ordinal);
        if ((active != null && Same(active)) || pending.Any(Same)) return;
        pending.Enqueue(new UiRecoveryRequest(issue, file));
    }

    public UiRecoveryRequest? TakeNext()
    {
        if (active != null || pending.Count == 0) return null;
        active = pending.Dequeue();
        return active;
    }

    public bool IsCurrent(UiRecoveryRequest request) => ReferenceEquals(active, request);

    public void Complete(UiRecoveryRequest request)
    {
        if (IsCurrent(request)) active = null;
    }

    public bool RecordFailure(IssueKind kind, string? fileId)
    {
        var operation = kind switch
        {
            IssueKind.ScanIncomplete => UiRecoveryOperation.Scan,
            IssueKind.DeepIncomplete => UiRecoveryOperation.DeepCheck,
            IssueKind.ExportIncomplete or IssueKind.ExportFailed => UiRecoveryOperation.Export,
            _ => (UiRecoveryOperation?)null
        };
        if (!operation.HasValue) return false;
        var key = (operation.Value, fileId ?? "");
        var repeated = failures.TryGetValue(key, out var previous) && previous == kind;
        failures[key] = kind;
        return repeated;
    }

    public void Succeeded(UiRecoveryOperation operation, string? fileId) => failures.Remove((operation, fileId ?? ""));
}
