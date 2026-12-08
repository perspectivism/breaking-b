var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();
builder.Services.AddProblemDetails();

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseDefaultFiles();
app.UseStaticFiles();

// Liveness is the process alone; readiness arrives with the first snapshot.
app.MapHealthChecks("/health/live");

// Unknown API paths are errors, never the web app.
app.Map("/api/{**path}", () => Results.NotFound());
app.MapFallbackToFile("index.html");

app.Run();

/// <summary>Visible to the in-process test host.</summary>
public partial class Program;
