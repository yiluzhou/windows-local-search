using System.Text;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;

namespace LocalSearch.AI.Llm;

/// <summary>
/// CPU-only llama.cpp engine that turns one request into plan JSON. Runs inside the planner worker
/// process (crash isolation). The system-prompt prefix is evaluated once per day and its state reused.
/// Not thread-safe: one request at a time.
/// </summary>
public sealed class PlannerEngine : IDisposable
{
    private const int MaxGenerated = 220;
    private readonly TemplateFamily _family;
    private readonly LLamaWeights _weights;
    private readonly LLamaContext _ctx;
    private readonly LLamaBatch _batch = new();
    private readonly LLamaSeqId _seq = LLamaSeqId.Zero;
    private readonly DefaultSamplingPipeline _sampler;
    private DateOnly _prefixDay;
    private int _prefixLen;
    private bool _truncate;
    private LLamaContext.SequenceState? _state;

    static PlannerEngine()
    {
        // Never probe GPU backends: CPU (AVX2 when available) only.
        var avx = System.Runtime.Intrinsics.X86.Avx2.IsSupported ? AvxLevel.Avx2 : System.Runtime.Intrinsics.X86.Avx.IsSupported ? AvxLevel.Avx : AvxLevel.None;
        NativeLibraryConfig.All.WithCuda(false).WithVulkan(false).WithAvx(avx).WithAutoFallback(true)
            .WithLogCallback((_, _) => { }); // keep stdout clean: it carries the worker protocol
    }

    public PlannerEngine(string modelPath, TemplateFamily family, int threads)
    {
        _family = family;
        var p = new ModelParams(modelPath)
        {
            GpuLayerCount = 0,
            ContextSize = 4096,
            BatchSize = 2048,
            UBatchSize = 512,
            Threads = Math.Max(1, threads),
            BatchThreads = Math.Max(1, threads),
            SeqMax = 1,
        };
        _weights = LLamaWeights.LoadFromFile(p);
        _ctx = _weights.CreateContext(p);
        _sampler = new DefaultSamplingPipeline
        {
            Temperature = 0f,
            TopK = 1,
            TopP = 1f,
            MinP = 0f,
            RepeatPenalty = 1f,
            Seed = 42,
            Grammar = new Grammar(PlannerPrompt.Gbnf, "root"),
            GrammarOptimization = DefaultSamplingPipeline.GrammarOptimizationMode.Basic,
        };
    }

    /// <summary>Evaluates the system prompt once (slow on CPU) so later requests only pay for the query.</summary>
    public void Warm(DateOnly today) => EnsurePrefix(today);

    public string Plan(string query, DateOnly today, CancellationToken ct)
    {
        EnsurePrefix(today);
        if (_truncate)
        {
            _ctx.NativeHandle.MemorySequenceRemove(_seq, _prefixLen, -1);
        }
        else
        {
            _ctx.NativeHandle.MemoryClear(true);
            _ctx.LoadState(_state!, _seq);
        }

        var safe = query.Length > 400 ? query[..400] : query;
        var suffix = _ctx.Tokenize(PlannerPrompt.Suffix(_family, safe.Replace("<|", "< |", StringComparison.Ordinal)), false, special: true);
        DecodeAll(suffix, _prefixLen);
        _sampler.Reset();
        var decoder = new StreamingTokenDecoder(_ctx);
        var text = new StringBuilder();
        var pos = _prefixLen + suffix.Length;
        var logitsIndex = _batch.TokenCount - 1;
        for (var gen = 0; gen < MaxGenerated; gen++)
        {
            ct.ThrowIfCancellationRequested();
            var tok = _sampler.Sample(_ctx.NativeHandle, logitsIndex);
            if (tok.IsEndOfGeneration(_weights.Vocab))
            {
                break;
            }

            decoder.Add(tok);
            text.Append(decoder.Read());
            if (IsCompleteJson(text))
            {
                break;
            }

            _batch.Clear();
            _batch.Add(tok, pos++, _seq, true);
            logitsIndex = 0;
            if (_ctx.Decode(_batch) != DecodeResult.Ok)
            {
                throw new InvalidOperationException("decode failed");
            }
        }

        return text.ToString();
    }

    private void EnsurePrefix(DateOnly today)
    {
        if (_prefixDay == today && _prefixLen > 0)
        {
            return;
        }

        _ctx.NativeHandle.MemoryClear(true);
        var body = _ctx.Tokenize(PlannerPrompt.Prefix(_family, PlannerPrompt.SystemPrompt(today)), false, special: true);
        var bos = _weights.Vocab.BOS;
        var tokens = (_weights.Vocab.ShouldAddBOS || _family == TemplateFamily.MiniCpm) && bos.HasValue ? [bos.Value, .. body] : body;
        DecodeAll(tokens, 0);
        _prefixLen = tokens.Length;
        _state?.Dispose();
        _state = _ctx.GetState(_seq);

        // Probe whether KV truncation works (attention-only models); hybrid models need state restore.
        _batch.Clear();
        _batch.Add(tokens[^1], _prefixLen, _seq, true);
        _ctx.Decode(_batch);
        _ctx.NativeHandle.MemorySequenceRemove(_seq, _prefixLen, -1);
        _truncate = (int)_ctx.NativeHandle.MemorySequenceMaxPosition(_seq) == _prefixLen - 1;
        _prefixDay = today;
    }

    private void DecodeAll(LLamaToken[] tokens, int startPos)
    {
        const int chunk = 512;
        for (var i = 0; i < tokens.Length; i += chunk)
        {
            _batch.Clear();
            var n = Math.Min(chunk, tokens.Length - i);
            for (var j = 0; j < n; j++)
            {
                _batch.Add(tokens[i + j], startPos + i + j, _seq, i + j == tokens.Length - 1);
            }

            if (_ctx.Decode(_batch) != DecodeResult.Ok)
            {
                throw new InvalidOperationException("decode failed");
            }
        }
    }

    private static bool IsCompleteJson(StringBuilder sb)
    {
        if (sb.Length == 0 || sb[^1] != '}')
        {
            return false;
        }

        var depth = 0;
        var inStr = false;
        var esc = false;
        for (var i = 0; i < sb.Length; i++)
        {
            var c = sb[i];
            if (inStr)
            {
                if (esc)
                {
                    esc = false;
                }
                else if (c == '\\')
                {
                    esc = true;
                }
                else if (c == '"')
                {
                    inStr = false;
                }

                continue;
            }

            if (c == '"')
            {
                inStr = true;
            }
            else if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
            }
        }

        return depth == 0 && !inStr;
    }

    public void Dispose()
    {
        _state?.Dispose();
        _sampler.Dispose();
        _ctx.Dispose();
        _weights.Dispose();
    }
}
