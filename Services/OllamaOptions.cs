namespace HrAssistantDemo.Services;

/// <summary>
/// Configuration options for the Ollama local LLM runtime.
/// Bound from the "Ollama" section in appsettings.json.
/// </summary>
public class OllamaOptions
{
    /// <summary>
    /// Base URL of the Ollama API server.
    /// </summary>
    public string Endpoint { get; init; } = "http://localhost:11434";

    /// <summary>
    /// Model identifier to use for chat completion.
    /// </summary>
    public string ChatModel { get; init; } = "llama3.1:8b";

    /// <summary>
    /// Maximum seconds to wait for a model response before cancelling the request.
    /// </summary>
    public int TimeoutSeconds { get; init; } = 60;
}

/// <summary>
/// Behaviour options for the HR assistant.
/// Bound from the "HrAssistant" section in appsettings.json.
/// </summary>
public class HrAssistantOptions
{
    /// <summary>
    /// Maximum number of employees injected into the LLM context per query.
    /// </summary>
    public int TopK { get; init; } = 10;

    /// <summary>
    /// Maximum tokens the model may generate in a single response.
    /// </summary>
    public int MaxTokens { get; init; } = 512;

    /// <summary>
    /// Lower values produce more deterministic output.
    /// </summary>
    public double Temperature { get; init; } = 0.1;

    /// <summary>
    /// Nucleus sampling threshold.
    /// </summary>
    public double TopP { get; init; } = 0.9;

    /// <summary>
    /// System prompt injected at the start of every conversation.
    /// Defined in appsettings.json; this default is intentionally empty.
    /// </summary>
    public string SystemPrompt { get; init; } = string.Empty;
}