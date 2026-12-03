using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Witnix.Inference.Transcription;

namespace Witnix.Inference.Nvidia;

/// An ONNX model on a GPU through ONNX Runtime's DirectML provider, for what OpenVINO cannot
/// run on an NVIDIA GPU (the speaker embedder). DirectML ships with Windows and the package,
/// so nothing is downloaded. Static shapes, float32, one session.
public sealed class DmlModel : IStaticModel
{
    readonly InferenceSession session;
    readonly string[] inputNames;
    readonly string[] outputNames;
    readonly long[][] inputShapes;

    public string Device => "NVIDIA";

    /// adapter: the DXGI index of the GPU (DxgiAdapters.Nvidia()). Throws GpuBackendException.
    public DmlModel(string modelPath, int adapter, params long[][] inputShapes)
    {
        this.inputShapes = inputShapes;
        try
        {
            using var o = new SessionOptions
            {
                // what DirectML requires: no memory pattern, one node at a time
                EnableMemoryPattern = false,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            };
            o.AppendExecutionProvider_DML(adapter);
            session = new InferenceSession(modelPath, o);
        }
        catch (OnnxRuntimeException e)
        {
            throw new GpuBackendException($"DirectML failed to load {Path.GetFileName(modelPath)}: {e.Message}", e);
        }
        inputNames = [.. session.InputMetadata.Keys];
        outputNames = [.. session.OutputMetadata.Keys];
        if (inputNames.Length != inputShapes.Length)
            throw new GpuBackendException($"{Path.GetFileName(modelPath)} has {inputNames.Length} inputs, expected {inputShapes.Length}");
    }

    public void Infer(float[][] inputs, Span<float> output, int outputIndex = 0)
    {
        var values = new List<NamedOnnxValue>(inputs.Length);
        for (var i = 0; i < inputs.Length; i++)
            values.Add(NamedOnnxValue.CreateFromTensor(inputNames[i], new DenseTensor<float>(inputs[i], inputShapes[i].Select(d => (int)d).ToArray())));
        try
        {
            using var results = session.Run(values, [outputNames[outputIndex]]);
            var tensor = results.First().AsTensor<float>();
            if (tensor.Length != output.Length) throw new InvalidOperationException($"output has {tensor.Length} values, expected {output.Length}");
            if (tensor is DenseTensor<float> dense) dense.Buffer.Span.CopyTo(output);
            else
            {
                var k = 0;
                foreach (var x in tensor) output[k++] = x;
            }
        }
        catch (OnnxRuntimeException e)
        {
            throw new GpuBackendException($"DirectML failed: {e.Message}", e);
        }
    }

    public void Dispose() => session.Dispose();
}
