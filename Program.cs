using HrAssistantDemo.Components;
using HrAssistantDemo.Services;
using Microsoft.SemanticKernel;

var builder = WebApplication.CreateBuilder(args);

// Blazor
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// Config bindings
builder.Services.Configure<OllamaOptions>(builder.Configuration.GetSection("Ollama"));
builder.Services.Configure<HrAssistantOptions>(builder.Configuration.GetSection("HrAssistant"));

// App services
builder.Services.AddSingleton<EmployeeRepository>();
builder.Services.AddSingleton<HrChatService>();

// Semantic Kernel + Ollama
builder.Services.AddSingleton<Kernel>(_ =>
{
    var cfg = builder.Configuration.GetSection("Ollama");
    var endpoint = cfg["Endpoint"] ?? "http://localhost:11434";
    var model = cfg["ChatModel"] ?? "llama3.1:8b";

    var kb = Kernel.CreateBuilder();
    kb.AddOllamaChatCompletion(modelId: model, endpoint: new Uri(endpoint));
    return kb.Build();
});

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseAntiforgery();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
