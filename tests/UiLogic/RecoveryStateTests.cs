using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Desensitizer;

static class RecoveryStateTests
{
    public static void Run(CheckFn check)
    {
        var state=new UiRecoveryState();var first=new object();var second=new object();
        state.Bind(first);
        check("recovery: first export failure offers a retry",!state.RecordFailure(IssueKind.ExportFailed,"a"));
        check("recovery: same unresolved export failure escalates",state.RecordFailure(IssueKind.ExportFailed,"a"));
        check("recovery: other documents retain their first retry",!state.RecordFailure(IssueKind.ExportFailed,"b"));
        state.Succeeded(UiRecoveryOperation.DeepCheck,"b");
        check("recovery: another document's deep success does not erase export failures",state.RecordFailure(IssueKind.ExportFailed,"a"));
        state.Succeeded(UiRecoveryOperation.Export,"a");
        check("recovery: successful export starts a fresh retry history",!state.RecordFailure(IssueKind.ExportFailed,"a"));
        check("recovery: a different export failure gets its own first recovery",!state.RecordFailure(IssueKind.ExportIncomplete,"a"));
        check("recovery: only consecutive equivalent failures escalate",!state.RecordFailure(IssueKind.ExportFailed,"a"));
        check("recovery: scan failures are separate from export failures",!state.RecordFailure(IssueKind.ScanIncomplete,"a"));
        state.Succeeded(UiRecoveryOperation.Export,"a");
        check("recovery: export success does not erase unresolved scan failures",state.RecordFailure(IssueKind.ScanIncomplete,"a"));
        state.Succeeded(UiRecoveryOperation.Scan,"a");
        check("recovery: successful scan restores its first retry",!state.RecordFailure(IssueKind.ScanIncomplete,"a"));
        state.Bind(second);
        check("recovery: new project cannot inherit failures for the same file id",!state.RecordFailure(IssueKind.ScanIncomplete,"a"));
        state.Bind(second);
        check("recovery: rebinding the same project retains unresolved failures",state.RecordFailure(IssueKind.ScanIncomplete,"a"));
        state.Reset(second);
        check("recovery: explicit session reset clears history",!state.RecordFailure(IssueKind.ScanIncomplete,"a"));

        var file=new FileRecord { Id="a" };
        state.Enqueue(UiIssues.For(IssueKind.SaveFailed),file);
        state.Enqueue(UiIssues.For(IssueKind.SaveFailed),file);
        state.Enqueue(UiIssues.For(IssueKind.OutputConflict),file);
        check("recovery queue: duplicate pending issues coalesce but distinct issues remain",state.PendingCount==2);
        var request=state.TakeNext()!;
        check("recovery queue: first issue retains FIFO order",request.Issue.Kind==IssueKind.SaveFailed);
        check("recovery queue: one modal owns presentation at a time",state.TakeNext()==null);
        state.Enqueue(UiIssues.For(IssueKind.SaveFailed),file);
        check("recovery queue: duplicate active issues do not stack",state.PendingCount==1);
        state.Complete(request);
        var next=state.TakeNext()!;
        check("recovery queue: distinct queued issue follows completion",next.Issue.Kind==IssueKind.OutputConflict);
        state.Bind(first);
        check("recovery queue: project switch invalidates old modal ownership",!state.IsCurrent(next)&&state.PendingCount==0);
        state.Enqueue(UiIssues.For(IssueKind.ProjectOpenFailed),null);
        var current=state.TakeNext()!;
        state.Complete(next);
        check("recovery queue: stale completion cannot release a new session's popup",state.IsCurrent(current)&&state.TakeNext()==null);
        state.Complete(current);
        check("recovery queue: drained queue is idle",state.TakeNext()==null);
        check("recovery: fixed support issues do not become retry failures",!state.RecordFailure(IssueKind.ContextMismatch,"a"));

        var protectedError=new InvalidOperationException(UiIssues.ProtectedOutputMessage);
        check("output conflict: export recovery opens a new output choice",UiIssues.Failure(IssueKind.ExportFailed,protectedError).Action==IssueAction.Export);
        check("output conflict: restore recovery repeats restoration rather than export",UiIssues.Failure(IssueKind.RehydrateFailed,protectedError).Action==IssueAction.Rehydrate);
        check("output conflict: popup does not expose source paths",!UiIssues.For(IssueKind.OutputConflict).Explanation.Contains(":\\"));
    }

    private static object? Call(MainWindow window,string name,params object?[] args)=>typeof(MainWindow).GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,args);
    private static void Set(MainWindow window,string name,object? value)=>typeof(MainWindow).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(window,value);
    private static T Field<T>(MainWindow window,string name)=>(T)typeof(MainWindow).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!;

    public static void RunWindow(MainWindow window,Action<string,bool,string?> check,string work)
    {
        var first=Project.New("Fictional recovery one","Violet-Harbor-Lantern-42");
        var second=Project.New("Fictional recovery two","Violet-Harbor-Lantern-42");
        var file=new FileRecord { Id="recovery-file",SourcePath=Path.Combine(work,"recovery.txt") };
        first.Files.Add(file);second.Files.Add(file);

        List<(string Title,string Button)> Drain()
        {
            var seen=new List<(string,string)>();var frame=new DispatcherFrame();
            var deadline=DateTime.UtcNow.AddSeconds(5);var idle=0;var maxDialogs=0;
            var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(20) };
            timer.Tick+=(_,_)=>
            {
                var dialogs=window.OwnedWindows.OfType<IssueDialog>().ToArray();maxDialogs=Math.Max(maxDialogs,dialogs.Length);
                foreach(var dialog in dialogs)
                {
                    var buttons=(WrapPanel)((Border)((Grid)dialog.Content).Children[1]).Child;
                    seen.Add((dialog.Title,((Button)buttons.Children[1]).Content?.ToString()??""));
                    ((Button)buttons.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                var state=Field<UiRecoveryState>(window,"recoveryState");
                if(dialogs.Length==0&&state.PendingCount==0&&!Field<bool>(window,"showingIssue")&&!Field<bool>(window,"issueDispatchScheduled"))idle++;else idle=0;
                if(idle>=2||DateTime.UtcNow>=deadline){timer.Stop();frame.Continue=false;}
            };
            timer.Start();try{Dispatcher.PushFrame(frame);}finally{timer.Stop();}
            check("recovery window: popup drain finishes without stacked dialogs",idle>=2&&maxDialogs<=1,null);
            return seen;
        }

        Set(window,"_project",first);Call(window,"ResetIssueRecovery");
        Call(window,"QueueIssue",UiIssues.For(IssueKind.ScanIncomplete),file);
        Set(window,"_project",second);
        Call(window,"QueueIssue",UiIssues.For(IssueKind.ProjectOpenFailed),null);
        var switched=Drain();
        check("recovery window: a stale pending popup cannot swallow a new project's error",switched.Count==1&&switched[0].Title==UiIssues.For(IssueKind.ProjectOpenFailed).Title,null);

        Call(window,"ResetIssueRecovery");
        Call(window,"QueueIssue",UiIssues.For(IssueKind.SaveFailed),null);
        Call(window,"QueueIssue",UiIssues.For(IssueKind.SaveFailed),null);
        Call(window,"QueueIssue",UiIssues.For(IssueKind.OutputConflict),file);
        var queued=Drain();
        check("recovery window: distinct errors appear once each in order",queued.Count==2&&queued[0].Title==UiIssues.For(IssueKind.SaveFailed).Title&&queued[1].Title==UiIssues.For(IssueKind.OutputConflict).Title,null);

        Call(window,"QueueIssue",UiIssues.For(IssueKind.ExportFailed),file);
        var initial=Drain();
        Call(window,"QueueIssue",UiIssues.For(IssueKind.ExportFailed),file);
        var repeated=Drain();
        Field<UiRecoveryState>(window,"recoveryState").Succeeded(UiRecoveryOperation.Export,file.Id);
        Call(window,"QueueIssue",UiIssues.For(IssueKind.ExportFailed),file);
        var recovered=Drain();
        check("recovery window: unresolved repeat leads to support and later success restores Retry",initial.Single().Button=="Retry export"&&repeated.Single().Button=="Copy support info"&&recovered.Single().Button=="Retry export",null);

        Call(window,"LeaveProject");Set(window,"_project",second);
        Call(window,"QueueIssue",UiIssues.For(IssueKind.ExportFailed),file);
        var reopened=Drain();
        check("recovery window: leaving a project resets its recovery history",reopened.Single().Button=="Retry export",null);
        Call(window,"ResetIssueRecovery");Set(window,"_project",null);Set(window,"_path",null);
    }
}
