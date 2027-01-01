namespace DeadlockTranslate;

// Last guard on the desktop's shared HTTP pipeline, including setup and connection tests.
// The model URL is still selected and validated by the original model configuration.
internal sealed class ModelTranslationTransport(HttpMessageHandler inner, ConfigStore? store) : DelegatingHandler(inner)
{
    // The single-argument form is the restrictive transport for isolated clients.
    internal ModelTranslationTransport(HttpMessageHandler inner) : this(inner, null) { }
    private static readonly string[] DisabledHosts =
        ["edge.microsoft.com", "bing.com", "microsofttranslator.com", "translator.azure.cn", "mymemory.translated.net"];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        string host = request.RequestUri?.IdnHost.TrimEnd('.') ?? "";
        if ((store == null || store.ApiOnly) && DisabledHosts.Any(name => string.Equals(host, name, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(ConfigStore.DisabledTranslator);
        if (host.Equals("api.mymemory.translated.net", StringComparison.OrdinalIgnoreCase) &&
            (store?.Current.ChatProvider != "mymemory" || request.Method != HttpMethod.Get ||
             request.RequestUri is not { Scheme: "https", IsDefaultPort: true, AbsolutePath: "/get" }))
            throw new InvalidOperationException("MyMemory 仅供已启用的免费聊天翻译使用。");
        return base.SendAsync(request, cancel);
    }
}
