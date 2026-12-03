using System.Runtime.InteropServices;
using static Witnix.Inference.OpenVino.OpenVinoRuntime;

namespace Witnix.Inference.OpenVino;

/// A model compiled by OpenVINO's C API with static input shapes (the GPU compiles once per
/// shape), and one infer request. Inputs and outputs are float32.
public sealed unsafe partial class OvModel : IStaticModel
{
    IntPtr core, model, compiled, request;
    readonly long[][] inputShapes;

    public string Device { get; }

    /// inputShapes: one static shape per input, in input order.
    public OvModel(string modelPath, string device, string? cacheDir, params long[][] inputShapes)
    {
        EnsureLoaded();
        Device = device;
        this.inputShapes = inputShapes;
        try
        {
            Check(CoreCreate(out core), "core_create");
            Check(ReadModel(core, modelPath, null, out model), "read_model");
            var partials = new PartialShape[inputShapes.Length];
            var indexes = new nuint[inputShapes.Length];
            try
            {
                for (var i = 0; i < inputShapes.Length; i++)
                {
                    indexes[i] = (nuint)i;
                    fixed (long* dims = inputShapes[i])
                        Check(PartialShapeCreateStatic(inputShapes[i].Length, dims, out partials[i]), "partial_shape_create_static");
                }
                fixed (nuint* idx = indexes)
                fixed (PartialShape* ps = partials)
                    Check(ReshapeByPortIndexes(model, idx, ps, (nuint)partials.Length), "model_reshape");
            }
            finally
            {
                for (var i = 0; i < partials.Length; i++) PartialShapeFree(ref partials[i]);
            }
            if (cacheDir is not null)
            {
                Directory.CreateDirectory(cacheDir);
                Check(CompileModel(core, model, OvDevices.Target(device), 2, out compiled, "CACHE_DIR", cacheDir), "compile_model");
            }
            else Check(CompileModel(core, model, OvDevices.Target(device), 0, out compiled, null, null), "compile_model");
            Check(CreateInferRequest(compiled, out request), "create_infer_request");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// Runs the model on the given inputs (each sized to its static shape) and copies output
    /// `outputIndex` into `output`.
    public void Infer(float[][] inputs, Span<float> output, int outputIndex = 0)
    {
        var handles = new GCHandle[inputs.Length];
        var tensors = new IntPtr[inputs.Length];
        try
        {
            for (var i = 0; i < inputs.Length; i++)
            {
                handles[i] = GCHandle.Alloc(inputs[i], GCHandleType.Pinned);
                Shape shape;
                fixed (long* dims = inputShapes[i])
                    Check(ShapeCreate(inputShapes[i].Length, dims, out shape), "shape_create");
                try
                {
                    Check(TensorCreateFromHostPtr(ElementF32, shape, handles[i].AddrOfPinnedObject(), out tensors[i]), "tensor_create");
                }
                finally
                {
                    ShapeFree(ref shape);
                }
                Check(SetInputTensorByIndex(request, (nuint)i, tensors[i]), "set_input_tensor");
            }
            Check(InferRequestInfer(request), "infer");
            Check(GetOutputTensorByIndex(request, (nuint)outputIndex, out var outTensor), "get_output_tensor");
            try
            {
                Check(TensorGetSize(outTensor, out var size), "tensor_get_size");
                if ((int)size != output.Length) throw new InvalidOperationException($"output has {size} values, expected {output.Length}");
                Check(TensorData(outTensor, out var data), "tensor_data");
                new ReadOnlySpan<float>((void*)data, (int)size).CopyTo(output);
            }
            finally
            {
                TensorFree(outTensor);
            }
        }
        finally
        {
            foreach (var t in tensors) if (t != IntPtr.Zero) TensorFree(t);
            foreach (var h in handles) if (h.IsAllocated) h.Free();
        }
    }

    public void Dispose()
    {
        if (request != IntPtr.Zero) { InferRequestFree(request); request = IntPtr.Zero; }
        if (compiled != IntPtr.Zero) { CompiledModelFree(compiled); compiled = IntPtr.Zero; }
        if (model != IntPtr.Zero) { ModelFree(model); model = IntPtr.Zero; }
        if (core != IntPtr.Zero) { CoreFree(core); core = IntPtr.Zero; }
    }

    const int ElementF32 = 4; // ov_element_type_e: DYNAMIC, BOOLEAN, BF16, F16, F32

    [StructLayout(LayoutKind.Sequential)]
    struct Shape
    {
        public long Rank;
        public long* Dims;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Dimension
    {
        public long Min, Max;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PartialShape
    {
        public Dimension Rank;
        public Dimension* Dims;
    }

    [LibraryImport(CLib, EntryPoint = "ov_core_create")]
    private static partial int CoreCreate(out IntPtr core);
    [LibraryImport(CLib, EntryPoint = "ov_core_free")]
    private static partial void CoreFree(IntPtr core);
    [LibraryImport(CLib, EntryPoint = "ov_core_read_model", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int ReadModel(IntPtr core, string modelPath, string? binPath, out IntPtr model);
    [LibraryImport(CLib, EntryPoint = "ov_model_free")]
    private static partial void ModelFree(IntPtr model);
    [LibraryImport(CLib, EntryPoint = "ov_partial_shape_create_static")]
    private static partial int PartialShapeCreateStatic(long rank, long* dims, out PartialShape shape);
    [LibraryImport(CLib, EntryPoint = "ov_partial_shape_free")]
    private static partial void PartialShapeFree(ref PartialShape shape);
    [LibraryImport(CLib, EntryPoint = "ov_model_reshape_by_port_indexes")]
    private static partial int ReshapeByPortIndexes(IntPtr model, nuint* portIndexes, PartialShape* shapes, nuint size);
    // varargs on Windows x64 pass like fixed arguments: one (key, value) pair declared explicitly
    [LibraryImport(CLib, EntryPoint = "ov_core_compile_model", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int CompileModel(IntPtr core, IntPtr model, string device, nuint propertyArgsSize, out IntPtr compiled, string? key, string? value);
    [LibraryImport(CLib, EntryPoint = "ov_compiled_model_free")]
    private static partial void CompiledModelFree(IntPtr compiled);
    [LibraryImport(CLib, EntryPoint = "ov_compiled_model_create_infer_request")]
    private static partial int CreateInferRequest(IntPtr compiled, out IntPtr request);
    [LibraryImport(CLib, EntryPoint = "ov_infer_request_free")]
    private static partial void InferRequestFree(IntPtr request);
    [LibraryImport(CLib, EntryPoint = "ov_shape_create")]
    private static partial int ShapeCreate(long rank, long* dims, out Shape shape);
    [LibraryImport(CLib, EntryPoint = "ov_shape_free")]
    private static partial int ShapeFree(ref Shape shape);
    [LibraryImport(CLib, EntryPoint = "ov_tensor_create_from_host_ptr")]
    private static partial int TensorCreateFromHostPtr(int type, Shape shape, IntPtr hostPtr, out IntPtr tensor);
    [LibraryImport(CLib, EntryPoint = "ov_tensor_free")]
    private static partial void TensorFree(IntPtr tensor);
    [LibraryImport(CLib, EntryPoint = "ov_tensor_get_size")]
    private static partial int TensorGetSize(IntPtr tensor, out nuint size);
    [LibraryImport(CLib, EntryPoint = "ov_tensor_data")]
    private static partial int TensorData(IntPtr tensor, out IntPtr data);
    [LibraryImport(CLib, EntryPoint = "ov_infer_request_set_input_tensor_by_index")]
    private static partial int SetInputTensorByIndex(IntPtr request, nuint index, IntPtr tensor);
    [LibraryImport(CLib, EntryPoint = "ov_infer_request_get_output_tensor_by_index")]
    private static partial int GetOutputTensorByIndex(IntPtr request, nuint index, out IntPtr tensor);
    [LibraryImport(CLib, EntryPoint = "ov_infer_request_infer")]
    private static partial int InferRequestInfer(IntPtr request);
}
