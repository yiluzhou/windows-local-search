using Microsoft.ML.OnnxRuntime;

namespace LocalSearch.AI.Onnx;

/// <summary>Creates CPU-only ONNX Runtime sessions tuned for background work on desktop PCs.</summary>
public static class OnnxSessions
{
    public static InferenceSession Create(string modelPath, int intraOpThreads)
    {
        if (!File.Exists(modelPath))
        {
            throw new FileNotFoundException("Model file not found.", modelPath);
        }

        using var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            IntraOpNumThreads = Math.Max(1, intraOpThreads),
            InterOpNumThreads = 1,
            EnableMemoryPattern = true,
        };
        // Don't burn CPU in spin-waits between runs: this is a background indexer.
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        options.AddSessionConfigEntry("session.inter_op.allow_spinning", "0");
        options.AppendExecutionProvider_CPU(1); // 1 = use arena allocator
        return new InferenceSession(modelPath, options);
    }
}
