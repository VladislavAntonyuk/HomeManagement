namespace HomeManagement.Devices.Analytics.Reports;

public enum LlmProvider
{
    /// <summary>
    /// An RKLLM model on the NPU of a Rockchip board, run in this process.
    /// </summary>
    Rkllm,

    /// <summary>
    /// A server with an OpenAI-compatible API, e.g. Ollama or LM Studio on a PC.
    /// </summary>
    OpenAI
}

/// <summary>
/// The local language model that writes the analysis.
/// </summary>
public sealed class LlmOptions
{
    public const string SectionName = "Llm";

    /// <summary>
    /// When false, or when the model does not answer, the report has the facts only.
    /// </summary>
    public bool Enabled { get; set; } = true;

    public LlmProvider Provider { get; set; } = LlmProvider.Rkllm;

    /// <summary>
    /// The .rkllm model for <see cref="LlmProvider.Rkllm"/>. ~ is the home folder; setup-llm.sh links the downloaded model here.
    /// </summary>
    public string ModelPath { get; set; } = "~/rkllm/model.rkllm";

    /// <summary>
    /// The RKLLM runtime 1.3.1 for <see cref="LlmProvider.Rkllm"/>; setup-llm.sh downloads it.
    /// </summary>
    public string RuntimeLibrary { get; set; } = "~/rkllm/librkllmrt.so";

    /// <summary>
    /// Tokens of the prompt and the answer together. The facts take about 2000, the answer up to <see cref="MaxOutputTokens"/>.
    /// </summary>
    public int MaxContextLength { get; set; } = 4096;

    /// <summary>
    /// Memory left for the rest of the board while the model is loaded. The model is not loaded when there is less.
    /// </summary>
    public int MemoryReserveMb { get; set; } = 300;

    /// <summary>
    /// Reads the token embeddings from the model file instead of memory, which saves a few hundred megabytes.
    /// </summary>
    public bool EmbedFlash { get; set; } = true;

    /// <summary>
    /// Base address of the OpenAI-compatible API, ending with /v1, for <see cref="LlmProvider.OpenAI"/>.
    /// </summary>
    public string Endpoint { get; set; } = "http://localhost:11434/v1";

    /// <summary>
    /// The model name for <see cref="LlmProvider.OpenAI"/>.
    /// </summary>
    public string Model { get; set; } = "qwen3:1.7b";

    /// <summary>
    /// Local servers ignore the key, but the client needs one.
    /// </summary>
    public string ApiKey { get; set; } = "local";

    /// <summary>
    /// The NPU writes a few tokens a second and has to load the model first.
    /// </summary>
    public int TimeoutMinutes { get; set; } = 15;

    public int MaxOutputTokens { get; set; } = 300;

    public float Temperature { get; set; } = 0.3f;

    /// <summary>
    /// Appended to the prompt, e.g. /no_think for a Qwen3 model. Qwen3.5 has no such switch; the runtime turns its thinking off.
    /// </summary>
    public string PromptSuffix { get; set; } = string.Empty;

    /// <summary>
    /// What the model should know about the home, e.g. "Bluetti is a solar battery; the boiler heats water."
    /// </summary>
    public string? HomeDescription { get; set; }

    public static string ExpandHome(string path)
        => path.StartsWith("~/", StringComparison.Ordinal)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..])
            : path;
}
