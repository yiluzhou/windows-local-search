namespace LocalSearch.AI.Text;

/// <summary>
/// Thin wrapper over the Hugging Face Rust tokenizers (via Tokenizers.DotNet) so we load the exact
/// <c>tokenizer.json</c> the model was trained with. Thread-safe via a lock (encode is fast).
/// </summary>
public sealed class HfTokenizer : IDisposable
{
    private readonly Tokenizers.DotNet.Tokenizer _tokenizer;
    private readonly Lock _gate = new();

    public HfTokenizer(string tokenizerJsonPath)
    {
        if (!File.Exists(tokenizerJsonPath))
        {
            throw new FileNotFoundException("tokenizer.json not found.", tokenizerJsonPath);
        }

        _tokenizer = new Tokenizers.DotNet.Tokenizer(tokenizerJsonPath);
    }

    /// <summary>Encodes text including the tokenizer's configured special tokens (post-processor).</summary>
    public uint[] Encode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        lock (_gate)
        {
            return _tokenizer.Encode(text);
        }
    }

    public void Dispose() => _tokenizer.Dispose();
}
