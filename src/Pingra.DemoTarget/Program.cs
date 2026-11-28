using Pingra.DemoTarget;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<DemoState>();
builder.Services.AddProblemDetails();

var app = builder.Build();
app.UseStatusCodePages();
app.MapDemoEndpoints();
await app.RunAsync();
