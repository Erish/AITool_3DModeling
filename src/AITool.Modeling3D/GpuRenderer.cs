using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Controls;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace AITool.Modeling3D;

/// <summary>
/// Direct3D 11 GPU renderer for the viewport panes. One device is shared by
/// up to four SwapChainPanel surfaces (QuadView). Geometry is rebuilt into
/// dynamic vertex buffers each frame; shading, depth testing and
/// rasterization all run on the GPU.
/// </summary>
internal sealed class GpuRenderer : IDisposable
{
    internal struct GpuVertex
    {
        public Vector3 Position;
        public Vector3 Normal;
        public Vector4 Color;

        public GpuVertex(Vector3 position, Vector3 normal, Vector4 color)
        {
            Position = position;
            Normal = normal;
            Color = color;
        }
    }

    internal enum BatchKind
    {
        LitTriangles,       // depth write, optional backface culling
        UnlitTriangles,     // depth write
        Lines,              // depth test (less-equal), no depth write
        HighlightTriangles, // alpha blend, depth test, no depth write
        OverlayTriangles,   // no depth test, positions already in clip space
        OverlayLines,       // no depth test, positions already in clip space
    }

    internal sealed class Batch : IDisposable
    {
        public BatchKind Kind;
        public List<GpuVertex> Vertices = new();

        // Cached GPU vertex buffer: a batch shared by several panes
        // (QuadView) is uploaded once and drawn from the same buffer.
        internal ID3D11Buffer? Buffer;
        internal int BufferCapacity;
        internal int UploadedCount = -1;

        public void Dispose()
        {
            Buffer?.Dispose();
            Buffer = null;
            UploadedCount = -1;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Constants
    {
        public Matrix4x4 Mvp;
        public Vector4 LightDirection; // xyz = direction toward light, w = lit flag
        public Vector4 Params;         // x = ambient, y = diffuse strength
    }

    private const string ShaderSource = """
        cbuffer Constants : register(b0)
        {
            float4x4 Mvp;
            float4 LightDirection;
            float4 Params;
        };

        struct VSInput
        {
            float3 Position : POSITION;
            float3 Normal : NORMAL;
            float4 Color : COLOR;
        };

        struct VSOutput
        {
            float4 Position : SV_Position;
            float3 Normal : NORMAL;
            float4 Color : COLOR;
        };

        VSOutput VSMain(VSInput input)
        {
            VSOutput output;
            output.Position = mul(Mvp, float4(input.Position, 1.0));
            output.Normal = input.Normal;
            output.Color = input.Color;
            return output;
        }

        float4 PSMain(VSOutput input, bool isFrontFace : SV_IsFrontFace)
            : SV_Target
        {
            float3 color = input.Color.rgb;
            if (LightDirection.w > 0.5)
            {
                // Two-sided lighting on the GPU (no per-camera CPU flip).
                float3 normal = normalize(input.Normal) *
                    (isFrontFace ? 1.0 : -1.0);
                float diffuse = max(dot(normal, normalize(LightDirection.xyz)), 0.0);
                color *= Params.x + Params.y * diffuse;
            }
            return float4(color, input.Color.a);
        }
        """;

    private ID3D11Device _device = null!;
    private ID3D11DeviceContext _context = null!;
    private ID3D11VertexShader _vertexShader = null!;
    private ID3D11PixelShader _pixelShader = null!;
    private ID3D11InputLayout _inputLayout = null!;
    private ID3D11Buffer _constantBuffer = null!;
    private ID3D11RasterizerState _rasterizerCullNone = null!;
    private ID3D11RasterizerState _rasterizerCullBack = null!;
    private ID3D11DepthStencilState _depthDefault = null!;
    private ID3D11DepthStencilState _depthLessEqualNoWrite = null!;
    private ID3D11DepthStencilState _depthDisabled = null!;
    private ID3D11BlendState _blendAlpha = null!;
    private ID3D11BlendState _blendOpaque = null!;
    private bool _initialized;

    public bool IsAvailable => _initialized;
    public string? InitializationError { get; private set; }

    /// <summary>Name of the DXGI adapter actually rendering (diagnostics).</summary>
    public string AdapterName { get; private set; } = "(未初期化)";

    /// <summary>True when rendering fell back to the WARP software driver
    /// (CPU rasterization instead of the GPU).</summary>
    public bool IsSoftwareRenderer { get; private set; }

    public string DeviceInfo => IsSoftwareRenderer
        ? $"ソフトウェア描画 (WARP): {AdapterName}"
        : $"GPU: {AdapterName}";

    public bool Initialize()
    {
        if (_initialized) return true;
        try
        {
            var featureLevels = new[]
            {
                FeatureLevel.Level_11_1,
                FeatureLevel.Level_11_0,
                FeatureLevel.Level_10_1,
                FeatureLevel.Level_10_0,
            };
            // Pick the hardware adapter with the most dedicated VRAM
            // explicitly, so a dual-GPU machine does not silently render
            // on the integrated GPU (or worse, WARP). Enumeration is
            // best-effort: any failure falls back to the default adapter.
            IDXGIAdapter1? bestAdapter = null;
            try
            {
                var bestMemory = -1L;
                using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
                for (uint i = 0;
                     factory.EnumAdapters1(i, out var adapter).Success;
                     i++)
                {
                    var description = adapter.Description1;
                    var software =
                        description.Flags.HasFlag(AdapterFlags.Software);
                    var memory = unchecked(
                        (long)(ulong)description.DedicatedVideoMemory);
                    if (!software && memory > bestMemory)
                    {
                        bestAdapter?.Dispose();
                        bestAdapter = adapter;
                        bestMemory = memory;
                        AdapterName = description.Description;
                    }
                    else
                    {
                        adapter.Dispose();
                    }
                }
            }
            catch
            {
                bestAdapter?.Dispose();
                bestAdapter = null;
            }

            SharpGen.Runtime.Result result;
            try
            {
                result = bestAdapter != null
                    ? D3D11.D3D11CreateDevice(
                        bestAdapter,
                        DriverType.Unknown,
                        DeviceCreationFlags.BgraSupport,
                        featureLevels,
                        out _device,
                        out _context)
                    : D3D11.D3D11CreateDevice(
                        null,
                        DriverType.Hardware,
                        DeviceCreationFlags.BgraSupport,
                        featureLevels,
                        out _device,
                        out _context);
            }
            catch
            {
                result = D3D11.D3D11CreateDevice(
                    null,
                    DriverType.Hardware,
                    DeviceCreationFlags.BgraSupport,
                    featureLevels,
                    out _device,
                    out _context);
            }
            finally
            {
                bestAdapter?.Dispose();
            }
            if (result.Failure)
            {
                // Fall back to the software WARP driver (CPU rasterization).
                // This is surfaced via IsSoftwareRenderer / DeviceInfo
                // instead of failing silently.
                result = D3D11.D3D11CreateDevice(
                    null,
                    DriverType.Warp,
                    DeviceCreationFlags.BgraSupport,
                    featureLevels,
                    out _device,
                    out _context);
                result.CheckError();
                IsSoftwareRenderer = true;
            }

            // Report the adapter the device actually landed on
            // (best-effort diagnostics; never fail initialization for it).
            try
            {
                using var dxgiDevice = _device.QueryInterface<IDXGIDevice>();
                using var adapter = dxgiDevice.GetAdapter();
                var description = adapter.Description;
                AdapterName = description.Description;
                if (description.VendorId == 0x1414) // Microsoft WARP
                    IsSoftwareRenderer = true;
            }
            catch
            {
                // Keep the name from enumeration, if any.
            }

            var vertexShaderByteCode = Compiler.Compile(
                ShaderSource, "VSMain", "ViewportShader.hlsl", "vs_5_0").ToArray();
            var pixelShaderByteCode = Compiler.Compile(
                ShaderSource, "PSMain", "ViewportShader.hlsl", "ps_5_0").ToArray();
            _vertexShader = _device.CreateVertexShader(vertexShaderByteCode);
            _pixelShader = _device.CreatePixelShader(pixelShaderByteCode);
            _inputLayout = _device.CreateInputLayout(new[]
            {
                new InputElementDescription("POSITION", 0, Format.R32G32B32_Float, 0, 0),
                new InputElementDescription("NORMAL", 0, Format.R32G32B32_Float, 12, 0),
                new InputElementDescription("COLOR", 0, Format.R32G32B32A32_Float, 24, 0),
            }, vertexShaderByteCode);

            _constantBuffer = _device.CreateBuffer(new BufferDescription(
                (uint)Marshal.SizeOf<Constants>(),
                BindFlags.ConstantBuffer,
                ResourceUsage.Dynamic,
                CpuAccessFlags.Write));

            _rasterizerCullNone = _device.CreateRasterizerState(
                new RasterizerDescription(CullMode.None, FillMode.Solid));
            _rasterizerCullBack = _device.CreateRasterizerState(
                new RasterizerDescription(CullMode.Back, FillMode.Solid));

            _depthDefault = _device.CreateDepthStencilState(
                new DepthStencilDescription
                {
                    DepthEnable = true,
                    DepthWriteMask = DepthWriteMask.All,
                    DepthFunc = ComparisonFunction.Less,
                });
            _depthLessEqualNoWrite = _device.CreateDepthStencilState(
                new DepthStencilDescription
                {
                    DepthEnable = true,
                    DepthWriteMask = DepthWriteMask.Zero,
                    DepthFunc = ComparisonFunction.LessEqual,
                });
            _depthDisabled = _device.CreateDepthStencilState(
                new DepthStencilDescription { DepthEnable = false });

            _blendOpaque = _device.CreateBlendState(BlendDescription.Opaque);
            var blendDescription = BlendDescription.Opaque;
            blendDescription.RenderTarget[0] = new RenderTargetBlendDescription
            {
                BlendEnable = true,
                SourceBlend = Blend.SourceAlpha,
                DestinationBlend = Blend.InverseSourceAlpha,
                BlendOperation = BlendOperation.Add,
                SourceBlendAlpha = Blend.One,
                DestinationBlendAlpha = Blend.InverseSourceAlpha,
                BlendOperationAlpha = BlendOperation.Add,
                RenderTargetWriteMask = ColorWriteEnable.All,
            };
            _blendAlpha = _device.CreateBlendState(blendDescription);

            _initialized = true;
            return true;
        }
        catch (Exception ex)
        {
            InitializationError = ex.Message;
            return false;
        }
    }

    /// <summary>One SwapChainPanel surface (a viewport pane).</summary>
    internal sealed class Surface : IDisposable
    {
        private readonly GpuRenderer _renderer;
        private readonly SwapChainPanel _panel;
        private IDXGISwapChain1? _swapChain;
        private ID3D11RenderTargetView? _renderTargetView;
        private ID3D11Texture2D? _depthTexture;
        private ID3D11DepthStencilView? _depthStencilView;
        private int _width;
        private int _height;

        internal Surface(GpuRenderer renderer, SwapChainPanel panel)
        {
            _renderer = renderer;
            _panel = panel;
        }

        internal bool EnsureSize(int width, int height)
        {
            width = Math.Max(1, width);
            height = Math.Max(1, height);
            if (_swapChain != null && width == _width && height == _height)
                return true;
            try
            {
                ReleaseViews();
                if (_swapChain == null)
                {
                    CreateSwapChain(width, height);
                }
                else
                {
                    _swapChain.ResizeBuffers(0, (uint)width, (uint)height,
                        Format.Unknown, SwapChainFlags.None).CheckError();
                }
                _width = width;
                _height = height;
                CreateViews(width, height);
                return true;
            }
            catch (Exception ex)
            {
                _renderer.InitializationError = ex.Message;
                return false;
            }
        }

        private void CreateSwapChain(int width, int height)
        {
            var device = _renderer._device;
            using var dxgiDevice = device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgiDevice.GetAdapter();
            using var factory = adapter.GetParent<IDXGIFactory2>();
            var description = new SwapChainDescription1
            {
                Width = (uint)width,
                Height = (uint)height,
                Format = Format.B8G8R8A8_UNorm,
                Stereo = false,
                SampleDescription = new SampleDescription(1, 0),
                BufferUsage = Usage.RenderTargetOutput,
                BufferCount = 2,
                Scaling = Scaling.Stretch,
                SwapEffect = SwapEffect.FlipSequential,
                AlphaMode = AlphaMode.Ignore,
                Flags = SwapChainFlags.None,
            };
            _swapChain = factory.CreateSwapChainForComposition(device, description);

            var nativePanel = WinRT.CastExtensions.As<ISwapChainPanelNative>(_panel);
            var hr = nativePanel.SetSwapChain(_swapChain.NativePointer);
            if (hr != 0)
                throw new InvalidOperationException(
                    $"ISwapChainPanelNative.SetSwapChain failed: 0x{hr:X8}");
        }

        private void CreateViews(int width, int height)
        {
            var device = _renderer._device;
            using var backBuffer = _swapChain!.GetBuffer<ID3D11Texture2D>(0);
            _renderTargetView = device.CreateRenderTargetView(backBuffer);

            var depthDescription = new Texture2DDescription
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.D24_UNorm_S8_UInt,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.DepthStencil,
            };
            _depthTexture = device.CreateTexture2D(depthDescription);
            _depthStencilView = device.CreateDepthStencilView(_depthTexture);
        }

        private void ReleaseViews()
        {
            _renderTargetView?.Dispose();
            _renderTargetView = null;
            _depthStencilView?.Dispose();
            _depthStencilView = null;
            _depthTexture?.Dispose();
            _depthTexture = null;
            _renderer._context.OMSetRenderTargets(
                Array.Empty<ID3D11RenderTargetView>(), null);
            _renderer._context.Flush();
        }

        internal void Draw(Matrix4x4 mvp, IReadOnlyList<Batch> batches,
            bool backfaceCulling, Vector4 clearColor)
        {
            if (_swapChain == null || _renderTargetView == null ||
                _depthStencilView == null)
                return;
            var context = _renderer._context;
            context.OMSetRenderTargets(_renderTargetView, _depthStencilView);
            context.RSSetViewport(0, 0, _width, _height);
            context.ClearRenderTargetView(_renderTargetView,
                new Color4(clearColor.X, clearColor.Y, clearColor.Z, clearColor.W));
            context.ClearDepthStencilView(_depthStencilView,
                DepthStencilClearFlags.Depth, 1.0f, 0);

            context.IASetInputLayout(_renderer._inputLayout);
            context.VSSetShader(_renderer._vertexShader);
            context.PSSetShader(_renderer._pixelShader);
            context.VSSetConstantBuffer(0, _renderer._constantBuffer);
            context.PSSetConstantBuffer(0, _renderer._constantBuffer);

            foreach (var batch in batches)
            {
                if (batch.Vertices.Count == 0) continue;
                var overlay = batch.Kind is BatchKind.OverlayTriangles
                    or BatchKind.OverlayLines;
                var lit = batch.Kind == BatchKind.LitTriangles;
                _renderer.UpdateConstants(
                    overlay ? Matrix4x4.Identity : mvp, lit);
                context.RSSetState(backfaceCulling && lit
                    ? _renderer._rasterizerCullBack
                    : _renderer._rasterizerCullNone);
                context.OMSetDepthStencilState(batch.Kind switch
                {
                    BatchKind.LitTriangles or BatchKind.UnlitTriangles =>
                        _renderer._depthDefault,
                    BatchKind.Lines or BatchKind.HighlightTriangles =>
                        _renderer._depthLessEqualNoWrite,
                    _ => _renderer._depthDisabled,
                });
                context.OMSetBlendState(
                    batch.Kind == BatchKind.HighlightTriangles
                        ? _renderer._blendAlpha
                        : _renderer._blendOpaque);
                context.IASetPrimitiveTopology(
                    batch.Kind is BatchKind.Lines or BatchKind.OverlayLines
                        ? PrimitiveTopology.LineList
                        : PrimitiveTopology.TriangleList);
                context.IASetVertexBuffer(0,
                    _renderer.UploadVertices(batch),
                    (uint)Marshal.SizeOf<GpuVertex>());
                context.Draw((uint)batch.Vertices.Count, 0);
            }

            _swapChain.Present(0, PresentFlags.None);
        }

        public void Dispose()
        {
            ReleaseViews();
            _swapChain?.Dispose();
            _swapChain = null;
        }
    }

    private void UpdateConstants(Matrix4x4 mvp, bool lit)
    {
        var constants = new Constants
        {
            Mvp = mvp,
            LightDirection = new Vector4(
                Vector3.Normalize(new Vector3(-0.45f, 0.8f, -0.55f)),
                lit ? 1f : 0f),
            Params = new Vector4(0.32f, 0.68f, 0, 0),
        };
        var mapped = _context.Map(_constantBuffer, MapMode.WriteDiscard);
        try
        {
            Marshal.StructureToPtr(constants, mapped.DataPointer, false);
        }
        finally
        {
            _context.Unmap(_constantBuffer, 0);
        }
    }

    private ID3D11Buffer UploadVertices(Batch batch)
    {
        var vertices = batch.Vertices;
        if (batch.Buffer != null && batch.UploadedCount == vertices.Count)
            return batch.Buffer; // already uploaded (shared across panes)
        var stride = Marshal.SizeOf<GpuVertex>();
        if (batch.Buffer == null || batch.BufferCapacity < vertices.Count)
        {
            batch.Buffer?.Dispose();
            batch.BufferCapacity = Math.Max(4096, vertices.Count * 2);
            batch.Buffer = _device.CreateBuffer(new BufferDescription(
                (uint)(batch.BufferCapacity * stride),
                BindFlags.VertexBuffer,
                ResourceUsage.Dynamic,
                CpuAccessFlags.Write));
        }
        var mapped = _context.Map(batch.Buffer, MapMode.WriteDiscard);
        try
        {
            var destination = mapped.AsSpan<GpuVertex>(vertices.Count);
            System.Runtime.InteropServices.CollectionsMarshal
                .AsSpan(vertices).CopyTo(destination);
        }
        finally
        {
            _context.Unmap(batch.Buffer, 0);
        }
        batch.UploadedCount = vertices.Count;
        return batch.Buffer;
    }

    public void Dispose()
    {
        _blendAlpha?.Dispose();
        _blendOpaque?.Dispose();
        _depthDisabled?.Dispose();
        _depthLessEqualNoWrite?.Dispose();
        _depthDefault?.Dispose();
        _rasterizerCullBack?.Dispose();
        _rasterizerCullNone?.Dispose();
        _constantBuffer?.Dispose();
        _inputLayout?.Dispose();
        _pixelShader?.Dispose();
        _vertexShader?.Dispose();
        _context?.Dispose();
        _device?.Dispose();
    }

    /// <summary>
    /// Native interop interface from microsoft.ui.xaml.media.dxinterop.h.
    /// </summary>
    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("63aad0b8-7c24-40ff-85a8-640d944cc325")]
    private interface ISwapChainPanelNative
    {
        [PreserveSig]
        int SetSwapChain(IntPtr swapChain);
    }
}
