using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Tokenizer = Tokenizers.HuggingFace.Tokenizer.Tokenizer;

namespace Zhiyu;

// Each model is loaded once per path, lazily, on a worker thread. A library owns
// a reference, never the process-wide model or another library's vectors.
internal sealed class BgeModel
{
    private static readonly Dictionary<string, BgeModel> Pool = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private readonly string _directory;
    private Tokenizer? _tokenizer;
    private InferenceSession? _session;
    private int _references;
    public string Version { get; }

    private BgeModel(string directory)
    {
        _directory = directory;
        Version = directory + string.Join('|', Directory.EnumerateFiles(directory, "model.onnx*")
            .Append(Path.Combine(directory, "tokenizer.json")).Order()
            .Select(path => File.GetLastWriteTimeUtc(path).Ticks));
    }

    public static BgeModel? Acquire(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !File.Exists(Path.Combine(directory, "model.onnx")) ||
            !File.Exists(Path.Combine(directory, "tokenizer.json"))) return null;
        directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        lock (Pool)
        {
            if (!Pool.TryGetValue(directory, out var model)) Pool[directory] = model = new(directory);
            model._references++;
            return model;
        }
    }

    public void Release()
    {
        lock (Pool)
        {
            if (--_references != 0) return;
            Pool.Remove(_directory);
        }
        // A native Run may still be finishing. Don't block the UI on it.
        _ = Task.Run(() =>
        {
            lock (_gate)
            {
                _session?.Dispose();
                _tokenizer?.Dispose();
            }
        });
    }

    private float[] Run(string text, string? pair, CancellationToken ct)
    {
        lock (_gate)
        {
            ct.ThrowIfCancellationRequested();
            if (_session == null)
            {
                _tokenizer ??= Tokenizer.FromFile(Path.Combine(_directory, "tokenizer.json"));
                using var options = new SessionOptions
                {
                    IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 6),
                    InterOpNumThreads = 1
                };
                _session = new InferenceSession(Path.Combine(_directory, "model.onnx"), options);
            }
            ct.ThrowIfCancellationRequested();
            // The tokenizer supplies XLM-R's <s>A</s></s>B</s> pair delimiters.
            var encoded = _tokenizer!.Encode(text, true, pair, includeAttentionMask: true).First();
            var ids = encoded.Ids.Take(768).Select(id => (long)id).ToArray();
            if (encoded.Ids.Count > ids.Length) ids[^1] = 2;
            int[] shape = [1, ids.Length];
            var inputs = new[]
            {
                NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(ids, shape)),
                NamedOnnxValue.CreateFromTensor("attention_mask", new DenseTensor<long>(
                    encoded.AttentionMask.Take(ids.Length).Select(x => (long)x).ToArray(), shape))
            };
            string output = pair != null ? "logits" : "sentence_embedding";
            using var result = _session.Run(inputs, [output]);
            return result.First().AsTensor<float>().ToArray();
        }
    }

    public float[] Embed(string text, CancellationToken ct)
    {
        var vector = Run(text, null, ct);
        float norm = MathF.Sqrt(vector.Sum(v => v * v));
        if (!float.IsFinite(norm) || norm == 0) throw new InvalidDataException();
        for (int i = 0; i < vector.Length; i++) vector[i] /= norm;
        return vector;
    }

    public float Score(string query, string passage, CancellationToken ct) => Run(query, passage, ct)[0];
}
