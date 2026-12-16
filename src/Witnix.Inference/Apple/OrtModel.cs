using Microsoft.ML.OnnxRuntime;
using Witnix.Inference.Transcription;

namespace Witnix.Inference.Apple;

/// An ONNX model with static float32 shapes on a Mac, through ONNX Runtime: on the Apple GPU and
/// Neural Engine with CoreML ("GPU"), or on the CPU.
public sealed class OrtModel : IStaticModel
{
    readonly InferenceSession session;
    readonly RunOptions run = new();
    readonly string[] inputNames, outputNames;
    readonly long[][] inputShapes;

    public string Device { get; }

    public OrtModel(string modelPath, string device, string? cacheDir, params long[][] inputShapes)
    {
        Device = device;
        this.inputShapes = inputShapes;
        try
        {
            using var o = new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2),
            };
            if (device == "GPU")
            {
                var coreMl = new Dictionary<string, string> { ["ModelFormat"] = "MLProgram", ["MLComputeUnits"] = "ALL", ["RequireStaticInputShapes"] = "0" };
                // compiling takes seconds, so the compiled model is kept
                if (cacheDir is not null) coreMl["ModelCacheDirectory"] = Directory.CreateDirectory(Path.Combine(cacheDir, "coreml")).FullName;
                o.AppendExecutionProvider("CoreML", coreMl);
            }
            session = new InferenceSession(modelPath, o);
        }
        catch (OnnxRuntimeException e)
        {
            throw new GpuBackendException($"ONNX Runtime failed to load {Path.GetFileName(modelPath)}: {e.Message}", e);
        }
        inputNames = [.. session.InputMetadata.Keys];
        outputNames = [.. session.OutputMetadata.Keys];
        if (inputNames.Length != inputShapes.Length)
            throw new GpuBackendException($"{Path.GetFileName(modelPath)} has {inputNames.Length} inputs, expected {inputShapes.Length}");
    }

    public void Infer(float[][] inputs, Span<float> output, int outputIndex = 0)
    {
        var values = new OrtValue[inputs.Length];
        try
        {
            for (var i = 0; i < inputs.Length; i++) values[i] = OrtValue.CreateTensorValueFromMemory(inputs[i], inputShapes[i]);
            using var results = session.Run(run, inputNames, values, [outputNames[outputIndex]]);
            var data = results[0].GetTensorDataAsSpan<float>();
            if (data.Length != output.Length) throw new InvalidOperationException($"output has {data.Length} values, expected {output.Length}");
            data.CopyTo(output);
        }
        catch (OnnxRuntimeException e)
        {
            throw new GpuBackendException($"ONNX Runtime failed: {e.Message}", e);
        }
        finally
        {
            foreach (var v in values) v?.Dispose();
        }
    }

    public void Dispose()
    {
        run.Dispose();
        session.Dispose();
    }
}
