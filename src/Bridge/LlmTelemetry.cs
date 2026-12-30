using System.Diagnostics;

namespace DeadlockTranslate;
public sealed record LlmRequestView(string Id,DateTime At,string Direction,string Phase,int MaxTokens,bool ThinkingRequested,bool? ThinkingParameter,bool StreamingRequested,string Transport,int ContextCount,double ElapsedMs,int? InputTokens=null,int? OutputTokens=null,int? ReasoningTokens=null,string? FinishReason=null,double? FirstResponseMs=null,double? FirstContentMs=null);
public sealed class LlmTelemetry(DiagnosticLog? log=null) {
    private readonly DiagnosticLog? audit=log;
    private readonly object gate=new();// Oldest to newest, in the same critical section used by Trace.Finish.
    // Dictionary slot reuse cannot represent request order after eviction.
    private readonly List<Trace> items=new(64);
    public Trace Begin(Settings settings,bool outgoing,int contextCount,bool probe=false,string? category=null){lock(gate){if(items.Count==64){
            int firstFinished=items.FindIndex(t=>t.Terminal);
            items.RemoveAt(firstFinished<0?0:firstFinished);
        }
        var trace=new Trace(this,new(Guid.NewGuid().ToString("N")[..16],DateTime.UtcNow,category??(probe?"probe":outgoing?"outgoing":"incoming"),"queued",settings.LlmMaxTokens,settings.LlmThinkingEnabled,LlmRequestOptions.AppliedThinking(settings.LlmBaseUrl,settings.Model,settings.LlmThinkingApi,settings.LlmThinkingEnabled),settings.LlmStreaming,"pending",contextCount,0),settings.Model);items.Add(trace);return trace;}}
    public LlmRequestView[] Recent {get{lock(gate)return items.TakeLast(12).Reverse().Select(t=>t.Snapshot()).ToArray();}}
    public object Summary {get{lock(gate){var active=items.Where(t=>!t.Terminal).ToArray();return new{waiting=active.Count(t=>t.View.Phase is "queued" or "waiting"),thinking=active.Count(t=>t.View.Phase=="thinking"),generating=active.Count(t=>t.View.Phase=="generating"),validating=active.Count(t=>t.View.Phase=="validating")};}}}
    public sealed class Trace {
        private readonly LlmTelemetry owner;private readonly long started=Stopwatch.GetTimestamp();internal LlmRequestView View;internal bool Terminal;
        internal Trace(LlmTelemetry owner,LlmRequestView view,string model){this.owner=owner;View=view;Model=model;}
        public string Model {get;}
        public DeepSeekTokens Tokens {get;private set;}=new(null,null,null,null,null);
        public void ProviderUsage(DeepSeekTokens tokens){lock(owner.gate){if(!Terminal)Tokens=tokens;}}
        public string Id=>View.Id;
        public void Stage(string phase){lock(owner.gate){if(!Terminal)View=View with{Phase=phase is "queued" or "waiting" or "thinking" or "generating" or "validating"?phase:"waiting"};}}
        public void Response(string transport){lock(owner.gate){if(!Terminal)View=View with{Transport=transport=="stream"?"stream":"json",FirstResponseMs=View.FirstResponseMs??Stopwatch.GetElapsedTime(started).TotalMilliseconds};}}
        public void Content(){lock(owner.gate){if(!Terminal)View=View with{Phase="generating",FirstContentMs=View.FirstContentMs??Stopwatch.GetElapsedTime(started).TotalMilliseconds};}}
        public void Usage(int? input,int? output,int? reasoning,string? finish=null){lock(owner.gate){if(!Terminal)View=View with{InputTokens=input??View.InputTokens,OutputTokens=output??View.OutputTokens,ReasoningTokens=reasoning??View.ReasoningTokens,FinishReason=finish==null?View.FinishReason:ChatCompletionReader.SafeFinish(finish)};}}
        internal LlmRequestView Snapshot()=>Terminal?View:View with{ElapsedMs=Stopwatch.GetElapsedTime(started).TotalMilliseconds};
        public void Finish(string phase){lock(owner.gate){if(Terminal)return;Terminal=true;View=View with{Phase=phase is "done" or "cancelled"?phase:"failed",ElapsedMs=Stopwatch.GetElapsedTime(started).TotalMilliseconds};owner.audit?.Record("translation",LogKind.LlmUsage,new(Token:View.Id,Stage:"llm-usage",Provider:"quality",Count:View.ContextCount,ElapsedMs:View.ElapsedMs,Flag:View.Direction=="outgoing",InputTokens:View.InputTokens,OutputTokens:View.OutputTokens,ReasoningTokens:View.ReasoningTokens,MaxTokens:View.MaxTokens,FinishReason:View.FinishReason,FirstResponseMs:View.FirstResponseMs,FirstContentMs:View.FirstContentMs,Thinking:View.ThinkingParameter,Streaming:View.Transport=="stream"));}}
    }
}
