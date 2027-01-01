using Microsoft.Extensions.FileProviders;
using Microsoft.Net.Http.Headers;

namespace BreakingB.Api.Hosting;

/// <summary>
/// Sends the web app's scripts and styles as the build compressed them (src/web/compress.mjs, DSN-04), to a browser that
/// takes Brotli. Any other request, and a build without those files, is compressed as it is sent.
/// </summary>
public static class Compressed
{
    private const string Extension = ".br";

    public static void UseCompressedFiles(this WebApplication app)
    {
        var files = app.Environment.WebRootFileProvider;
        app.UseWhen(context => Has(context.Request, files), branch =>
        {
            branch.Use((context, next) =>
            {
                context.Request.Path += Extension;
                return next(context);
            });
            branch.UseStaticFiles(new StaticFileOptions
            {
                // .br says how the file is packed; its type is that of the file it was made from.
                ServeUnknownFileTypes = true,
                OnPrepareResponse = sent =>
                {
                    sent.Context.Response.ContentType = Type(sent.File.Name[..^Extension.Length]);
                    sent.Context.Response.Headers.ContentEncoding = "br";
                    sent.Context.Response.Headers.Vary = HeaderNames.AcceptEncoding;
                },
            });
        });
    }

    private static bool Has(HttpRequest request, IFileProvider files) =>
        Type(request.Path.Value ?? "") is not null
        && request.GetTypedHeaders().AcceptEncoding.Any(e => e.Value.Equals("br", StringComparison.OrdinalIgnoreCase) && e.Quality != 0)
        && files.GetFileInfo(request.Path.Value + Extension).Exists;

    private static string? Type(string name) =>
        name.EndsWith(".js", StringComparison.Ordinal) ? "text/javascript"
        : name.EndsWith(".css", StringComparison.Ordinal) ? "text/css"
        : null;
}
