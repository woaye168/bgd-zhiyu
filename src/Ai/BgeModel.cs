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
    private int _warmRequested;
    private volatile bool _singleOnly;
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

    // Avoid loading several GB on low-memory machines. Only one warm-up is scheduled for
    // a shared native session and failed warm-up never prevents a normal foreground query.
    public void Warm(bool reranker, CancellationToken ct)
    {
        var memory = GC.GetGCMemoryInfo();
        if (memory.TotalAvailableMemoryBytes < 8L << 30 ||
            memory.HighMemoryLoadThresholdBytes - memory.MemoryLoadBytes < 5L << 30 ||
            Interlocked.Exchange(ref _warmRequested, 1) != 0) return;
        _ = Task.Run(() => {
            try
            {
                lock (_gate)
                {
                    if (_session == null) Run("文档", reranker ? ["知识库文档"] : null, ct);
                }
            }
            catch (Exception) { Volatile.Write(ref _warmRequested, 0); }
        });
    }

    private float[] Run(string text, string[]? pairs, CancellationToken ct)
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
            var rows = new long[pairs?.Length ?? 1][];
            var masks = new long[rows.Length][];
            for (int i = 0; i < rows.Length; i++)
            {
                var encoded = _tokenizer!.Encode(text, true, pairs?[i], includeAttentionMask: true).First();
                rows[i] = encoded.Ids.Take(768).Select(id => (long)id).ToArray();
                masks[i] = encoded.AttentionMask.Take(rows[i].Length).Select(x => (long)x).ToArray();
                if (encoded.Ids.Count > rows[i].Length) rows[i][^1] = 2;
            }
            int width = rows.Max(row => row.Length);
            int[] shape = [rows.Length, width];
            var ids = rows.Length == 1 ? rows[0] : new long[width * rows.Length];
            var mask = rows.Length == 1 ? masks[0] : new long[ids.Length];
            if (rows.Length > 1)
            {
                Array.Fill(ids, 1L); // XLM-R padding token
                for (int i = 0; i < rows.Length; i++)
                {
                    rows[i].CopyTo(ids, i * width);
                    masks[i].CopyTo(mask, i * width);
                }
            }
            var inputs = new[]
            {
                NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(ids, shape)),
                NamedOnnxValue.CreateFromTensor("attention_mask", new DenseTensor<long>(mask, shape))
            };
            string output = pairs != null ? "logits" : "sentence_embedding";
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

    public float Score(string query, string passage, CancellationToken ct) => Run(query, [passage], ct)[0];

    public float[] ScoreBatch(string query, string[] passages, CancellationToken ct)
    {
        var scores = new float[passages.Length];
        // Limit padding overhead: batch only similarly sized short passages. Preserve input order.
        var order = Enumerable.Range(0, passages.Length).OrderBy(i => passages[i].Length).ToArray();
        for (int i = 0; i < order.Length;)
        {
            int count = 1;
            int length = passages[order[i]].Length + query.Length;
            while (!_singleOnly && count < 4 && i + count < order.Length &&
                passages[order[i + count]].Length + query.Length <= Math.Min(96, length * 1.5)) count++;
            if (count > 1)
            {
                try
                {
                    var batch = Run(query, order.Skip(i).Take(count).Select(j => passages[j]).ToArray(), ct);
                    if (batch.Length != count) throw new InvalidDataException();
                    for (int j = 0; j < count; j++) scores[order[i + j]] = batch[j];
                    i += count;
                    continue;
                }
                catch (Exception e) when (e is OnnxRuntimeException or InvalidDataException)
                {
                    _singleOnly = true; // Also support custom models with a fixed batch dimension.
                }
            }
            scores[order[i]] = Score(query, passages[order[i]], ct);
            i++;
        }
        return scores;
    }
}
