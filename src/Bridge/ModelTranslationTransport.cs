namespace DeadlockTranslate;

// Last guard on the desktop's shared HTTP pipeline, including setup and connection tests.
// The model URL is still selected and validated by the original model configuration.
internal sealed class ModelTranslationTransport(HttpMessageHandler inner, ConfigStore? store) : DelegatingHandler(inner)
{
    // The single-argument form is the restrictive transport for isolated clients.
    internal ModelTranslationTransport(HttpMessageHandler inner) : this(inner, null) { }
    private static readonly string[] DisabledHosts =
        ["edge.microsoft.com", "bing.com", "microsofttranslator.com", "translator.azure.cn"];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        string host = request.RequestUri?.IdnHost.TrimEnd('.') ?? "";
        if ((store == null || store.ApiOnly) && DisabledHosts.Any(name => string.Equals(host, name, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(ConfigStore.DisabledTranslator);
        return base.SendAsync(request, cancel);
    }
}
