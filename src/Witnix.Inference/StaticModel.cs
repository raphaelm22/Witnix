namespace Witnix.Inference;

/// A model with static float32 input shapes and one compiled instance on one device: OpenVINO
/// (Intel GPU, CPU) or ONNX Runtime with DirectML (NVIDIA GPU).
public interface IStaticModel : IDisposable
{
    /// "NVIDIA", "GPU" (Intel) or "CPU".
    string Device { get; }

    /// Runs the model on the given inputs (each sized to its static shape) and copies output
    /// `outputIndex` into `output`.
    void Infer(float[][] inputs, Span<float> output, int outputIndex = 0);
}
