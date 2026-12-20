namespace DeadlockTranslate;

internal static class TermsEndpoints
{
    internal static void MapTermsEndpoints(this WebApplication app,
        ConfigStore config,
        Terms terms,
        JobEngine engine,
        DiagnosticLog audit)
    {
        app.MapGet("/api/terms", (HttpContext ctx) =>
        {
            var version = terms.ReadVersioned();
            ctx.Response.Headers.ETag = version.Tag;
            return Results.Ok(version.Items);
        });
        app.MapPost("/api/terms/preview", (TermPreviewInput input) => Results.Json(terms.Preview(input, config.Current)));
        app.MapPut("/api/terms", (Term[] value, HttpContext ctx) =>
        {
            var tag = ctx.Request.Headers.IfMatch.ToString();
            if (tag.Length == 0) return Results.Json(new { error = "此设置页版本过旧，请重新打开后保存词库" }, statusCode: 428);
            string savedTag;
            try
            {
                if (!terms.TrySave(value, tag, out savedTag)) return Results.Conflict(new { error = "另一窗口已保存词库，请合并后重试" });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                audit.Record("backend", LogKind.RequestRejected, new(FailureType: ex.GetType().Name, HttpStatus: 500));
                return Results.Json(new { error = "无法写入本机词库。请检查数据目录的写入权限、文件占用及磁盘空间后重试。" }, statusCode: 500);
            }
            ctx.Response.Headers.ETag = savedTag;
            engine.ClearCache();
            return Results.Ok(new { count = value.Length });
        });
    }
}
