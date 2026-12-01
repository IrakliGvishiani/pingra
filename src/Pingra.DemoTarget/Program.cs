using Pingra.DemoTarget;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<DemoState>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<WebhookSink>();
builder.Services.Configure<SinkOptions>(builder.Configuration.GetSection(SinkOptions.SectionName));
builder.Services.AddProblemDetails();

var app = builder.Build();
app.UseStatusCodePages();
app.MapDemoEndpoints();
await app.RunAsync();
