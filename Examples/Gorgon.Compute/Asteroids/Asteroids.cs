// Gorgon.
// Copyright (C) 2026 Michael Winsor
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
// THE SOFTWARE.
// 
// Created: December 6, 2026 11:47:03 PM
//

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Windows.Forms;
using Gorgon.Core;
using Gorgon.Examples.Properties;
using Gorgon.Graphics;
using Gorgon.Graphics.Core;
using Gorgon.Math;
using Gorgon.Timing;

namespace Gorgon.Examples;

/// <summary>
/// The renderer used to draw the asteroids.
/// </summary>
/// <remarks>
/// The whole asteroid field is drawn with 2 GPU calls per frame: a dispatch call that runs the compute shader, and an execute call that draws what the compute shader asked for. The rest
/// of this class sets those 2 calls up, and feeds them a small block of render data each frame.
///
/// Setting up (Create):
///
/// - The asteroid model (AsteroidModel) holds the one mesh every asteroid uses: a vertex buffer, an index buffer holding all 3 levels of detail, and the noise texture used to shape and
///   color each asteroid.
/// - The asteroid field is a structured buffer with one Asteroid entry per asteroid. It is filled once, and only ever read after that.
/// - The execute buffer is where the compute shader writes the draw commands. It has room for one 24 byte command per asteroid, plus a counter that the compute shader uses to count the
///   commands it writes. We take 2 views of it: one for the commands and one for the counter, so the compute shader can write to both.
/// - The dispatch call runs the compute shader with one thread per asteroid. It's told which buffers the compute shader uses, so Gorgon can place the barriers between it and the
///   execute call.
/// - The execute call is created with CreateGpuRendering, which means both the commands and the number of commands come from the GPU. It's told the vertex buffer and noise texture the
///   vertex shader reads.
/// - Every shader finds its resources through the handles in the render data (bindless), so none of them need to be bound to slots.
///
/// Each frame (Render):
///
/// 1. Build the view/projection matrix from the camera, and the 6 frustum planes from it (unless the culling is frozen). Put them, the camera position and the time into the render data.
/// 2. Clear the execute buffer's counter to 0, so the compute shader starts writing at the first command.
/// 3. Write the render data as constants, and dispatch the compute shader. Each thread culls its asteroid, and if it's visible, picks a level of detail and writes a command for it.
/// 4. Set up the render target, clear it, and run the execute call. The GPU runs as many commands as the counter says, so only the visible asteroids are drawn, and the CPU never reads
///    anything back.
///
/// The CPU's work is the same every frame no matter how many asteroids there are, or how many of them can be seen.
/// </remarks>
internal class Asteroids : IDisposable
{
    /// <summary>
    /// The total number of asteroids.
    /// </summary>
    private const int AsteroidCount = 16384;

    /// <summary>
    /// The render region size in 3D space.
    /// </summary>
    public const float RegionSize = 200.0f;

    /// <summary>
    /// The planes for the camera frustum.
    /// </summary>
    [InlineArray(6)]
    private struct FrustumPlanes
    {
        /// <summary>
        /// The frustum plane list.
        /// </summary>
        public Plane Plane;
    }

    /// <summary>
    /// The index buffer ranges for the levels of detail.
    /// </summary>
    [InlineArray(3)]
    internal struct Lod
    {
        /// <summary>
        /// The index buffer starting index, and count.
        /// </summary>
        /// <remarks>
        /// Vector 4 because HLSL expects 16 byte fields.
        /// </remarks>
        public Vector4 StartAndCount;
    }


    /// <summary>
    /// Per-frame data to send to the GPU.
    /// </summary>
    /// <remarks>
    /// This must match the RenderData structure in the shader byte for byte. HLSL packs constant buffers in 16 byte rows: a value never crosses into the next row, and every element of an array
    /// starts a new row. That is why there is a padding field, and why the level of detail entries are 16 bytes each even though only 2 values are used.
    /// </remarks>
    [StructLayout(LayoutKind.Sequential)]
    private struct RenderData
    {
        /// <summary>
        /// The view/projection matrix.
        /// </summary>
        public Matrix4x4 WorldViewProjection;
        /// <summary>
        /// The handle for the vertex buffer.
        /// </summary>
        public int VertexBufferHandle;
        /// <summary>
        /// The handle for the noise lookup texture.
        /// </summary>
        public int NoiseTextureHandle;
        /// <summary>
        /// The handle for the asteroid field buffer.
        /// </summary>
        public int AsteroidFieldHandle;
        /// <summary>
        /// The handle for the execute buffer commands.
        /// </summary>
        public int CommandsHandle;

        /// <summary>
        /// The handle for the execute buffer counters.
        /// </summary>
        public int CountersHandle;
        /// <summary>
        /// The total number of asteroids.
        /// </summary>
        public int AsteroidCount;
        /// <summary>
        /// The time, in seconds.
        /// </summary>
        public float Time;
        /// <summary>
        /// Padding for HLSL.
        /// </summary>
        public int Padding;

        /// <summary>
        /// The camera position.
        /// </summary>
        public Vector4 CameraPosition;

        /// <summary>
        /// The list of frustum planes.
        /// </summary>
        public FrustumPlanes Planes;

        /// <summary>
        /// The index buffer levels of detail.
        /// </summary>
        public Lod Lod;

        /// <summary>
        /// The near and far limits for LOD, measured in multiples of an asteroid's radius and a flag to indicate whether LODs should be tinted.
        /// </summary>
        public Vector4 NearFarLodTint;
    }

    private readonly GorgonGraphics _graphics;
    private readonly GorgonSwapChain _swapChain;
    private GorgonDepthStencilView _swapDepth;
    private readonly GorgonComputePsoFactory _computePsoFactory;
    private readonly GorgonGraphicsPsoFactory _graphicsPsoFactory;    
    private readonly GorgonStructuredBufferView _asteroidField;
    private readonly AsteroidModel _asteroidModel;
    private RenderData _renderData;
    private readonly GorgonIndexedExecuteCall _executeCall;
    private readonly GorgonDispatchCall _dispatchCall;
    private readonly GorgonExecuteBuffer _executeBuffer;
    private readonly GorgonRawBufferRwView _commandsView;
    private readonly GorgonRawBufferRwView _counterView;
    private readonly GorgonBoundingFrustum _frustum;

    /// <summary>
    /// Property to return the camera interface.
    /// </summary>
    public GorgonPerspectiveCamera Camera
    {
        get;
    }

    /// <summary>
    /// Property to set or return whether the culling for the scene should use the last frustum from the camera.
    /// </summary>
    /// <remarks>
    /// This allows us to view the area where the asteroids are culled from the last camera view.
    /// </remarks>
    public bool FreezeCulling
    {
        get;
        set;
    }

    /// <summary>
    /// Property to set or return a flag that tints the various levels of details.
    /// </summary>
    public bool LodTinting
    {
        get => !_renderData.NearFarLodTint.Z.EqualsEpsilon(0);
        set => _renderData.NearFarLodTint = new Vector4(_renderData.NearFarLodTint.X, _renderData.NearFarLodTint.Y, value ? 1.0f : 0.0f, _renderData.NearFarLodTint.W);
    }

    /// <summary>
    /// Function to dispose of managed and unmanaged objects.
    /// </summary>
    /// <param name="disposing"><b>true</b> to dispose of managed and unmanaged objects, <b>false</b> to only dispose of unmanaged.</param>
    private void Dispose(bool disposing)
    {
        if (disposing)
        {
            _executeCall.Dispose();
            _executeBuffer.Dispose();
            _asteroidField.Dispose();
            _asteroidModel.Dispose();
            _graphicsPsoFactory.Dispose();
            _computePsoFactory.Dispose();
            _swapDepth.Dispose();
            _swapChain.Dispose();
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Function to resize the display used for rendering.
    /// </summary>
    public void ResizeDisplay(int width, int height)
    {
        if ((width < 4) || (height < 4))
        {
            return;
        }

        _swapDepth.Dispose();

        _swapChain.Resize(width, height);
        _swapDepth = GorgonDepthStencilView.CreateDepthStencilView(_graphics, "Asteroids Depth/Stencil", BufferFormat.D24_UNorm_S8_UInt, width, height);
        Camera.ViewDimensions = new Vector2(width, height);
    }

    /// <summary>
    /// Function to perform rendering.
    /// </summary>
    public void Render()
    {
        ref Matrix4x4 viewProjection = ref _renderData.WorldViewProjection;

        ref readonly Matrix4x4 view = ref Camera.GetViewMatrix();
        ref readonly Matrix4x4 proj = ref Camera.GetProjectionMatrix();

        Matrix4x4 viewProj = Matrix4x4.Multiply(view, proj);

        // The compute shader culls the asteroids against the 6 planes of the camera's view. While the culling is frozen, we keep the planes from the last frame before it was frozen,
        // so we can fly around and see what was culled.
        //
        // The planes are built from the view/projection matrix as it is. The shader gets a transposed copy, because HLSL reads matrices in column order.
        if (!FreezeCulling)
        {
            _frustum.Update(in viewProj);
        }
        viewProjection = Matrix4x4.Transpose(viewProj);

        // The vertex shader spins each asteroid using the time, so the asteroid field never has to be updated on the CPU.
        _renderData.Time = GorgonTiming.SecondsSinceStart;

        for (int i = 0; i < 6; ++i)
        {
            _renderData.Planes[i] = _frustum.Planes[i];
        }

        // The level of detail always follows the camera, even while the culling is frozen.
        _renderData.CameraPosition = new Vector4(Camera.Position, 0);

        _swapChain.WaitForFrameLatency();

        GorgonCommandList list = _graphics.GetCommandList("Asteroid List");

        // First, the compute shader writes the draw commands.
        //
        // The counter in the execute buffer counts the commands the compute shader writes, so it must start at 0 every frame. Then we send our render data, and run one compute
        // shader thread for each asteroid.
        list.ClearReadWriteView(_counterView, Vector128<int>.Zero)
            .WriteConstant(0, _renderData)
            .Dispatch(_dispatchCall);

        // Then we draw them.
        //
        // The execute call runs the commands the compute shader wrote. The number of commands comes from the counter, so the CPU never needs to know how many asteroids are visible. Gorgon
        // places the barriers needed between the compute shader writing the execute buffer and the execute call reading it.
        //
        // The presenter tells the list that our swap chain will be presenting at the end of the command submission.
        list.AddPresenter(_swapChain)
            .SetRenderTarget(_swapChain, _swapDepth)
            .SetScissorRectangle(new GorgonRectangle(0, 0, _swapChain.Width, _swapChain.Height))
            .SetViewport(new GorgonViewport(0, 0, _swapChain.Width, _swapChain.Height))
            .ClearRenderTarget(_swapChain, GorgonColors.Black)
            .ClearDepth(_swapDepth, 1.0f)
            .Execute(_executeCall);

        GorgonExample.BlitLogo(list);

        _graphics.Submit(list);
    }

    /// <summary>
    /// Function to load and compile the shaders.
    /// </summary>
    /// <param name="graphics">The graphics interface for the application.</param>
    /// <returns>A dictionary containing the shaders loaded into the application.</returns>
    private static Dictionary<string, GorgonShader> LoadShaders(GorgonGraphics graphics)
    {
        Dictionary<string, GorgonShader> result = new(StringComparer.OrdinalIgnoreCase);
        string shaderSource = Resources.Shaders;
        CompileFlags flags = graphics.IsInDebugMode ? CompileFlags.Debug : CompileFlags.OptimizationLevel3;

        using GorgonShaderCompiler compiler = new(graphics);

        result["VS"] = compiler.Compile(shaderSource, "VS", ShaderType.VertexShader, flags: flags);
        result["PS"] = compiler.Compile(shaderSource, "PS", ShaderType.PixelShader, flags: flags);
        result["CS"] = compiler.Compile(shaderSource, "CS", ShaderType.ComputeShader, flags: flags);

        return result;
    }

    /// <summary>
    /// Function to generate the asteroid field.
    /// </summary>
    /// <param name="graphics">The graphics interface for the application.</param>
    /// <returns>A buffer filled with data about the asteroids.</returns>
    private static GorgonStructuredBufferView CreateAsteroids(GorgonGraphics graphics)
    {        
        Asteroid[] asteroids = new Asteroid[AsteroidCount];
        GorgonStructuredBufferView buffer = GorgonStructuredBufferView.CreateStructuredBuffer<Asteroid>(graphics, "Asteroid Field Buffer", AsteroidCount);

        static float GetRandomRange() => GorgonRandom.RandomSingle() * 2.0f - 1.0f;

        static bool AsteroidsTouching(Vector3 currentPosition, float radius, Asteroid[] currentRoids, int index)
        {
            for (int i = 0; i < index; ++i)
            {
                ref readonly Asteroid asteroid = ref currentRoids[i];
                float minDistance = radius * 2 + asteroid.Radius * 2;

                if (Vector3.DistanceSquared(currentPosition, asteroid.Position) < (minDistance * minDistance))
                {
                    return true;
                }
            }

            return false;
        }

        // Scatter the asteroids at random through the region, keeping a gap between each one and the asteroids already placed.
        //
        // Each asteroid also gets its own spin, and random offsets into the noise texture. The vertex shader uses those offsets to read a different part of the noise for each asteroid,
        // which gives every asteroid its own shape and colors from the same mesh.
        for (int i = 0; i < AsteroidCount; ++i)
        {
            Vector3 newPosition = new(GetRandomRange(), GetRandomRange(), GetRandomRange());
            newPosition *= RegionSize;
            float radius = (GorgonRandom.RandomSingle() * 2.0f).Max(0.25f);

            int collisionCount = 0;

            while ((AsteroidsTouching(newPosition, radius, asteroids, i)) && (collisionCount < 100))
            {
                // Ensures we don't get locked in here, if we can't find space after 100 tries, then give up.
                ++collisionCount;
                newPosition = new(GetRandomRange(), GetRandomRange(), GetRandomRange());
                newPosition *= RegionSize;
                radius = (GorgonRandom.RandomSingle() * 2.0f).Max(0.25f);
            }

            Asteroid asteroid = new(newPosition,
                                           radius, 
                                           Vector3.Normalize(new Vector3(GetRandomRange(), GetRandomRange(), GetRandomRange())), 
                                           GetRandomRange(), 
                                           new Vector3(GorgonRandom.RandomSingle() * 56, GorgonRandom.RandomSingle() * 56, GorgonRandom.RandomSingle() * 56),
                                           new Vector3(GorgonRandom.RandomSingle() * 55, GorgonRandom.RandomSingle() * 55, GorgonRandom.RandomSingle() * 55));
            asteroids[i] = asteroid;
        }

        // The field is uploaded once, and never changes after this.
        GorgonCommandList list = graphics.GetCommandList("Asteroid field upload")
                                         .CopyRange(asteroids, buffer.Buffer);

        graphics.Submit(list);
        graphics.WaitForGpu();

        return buffer;
    }

    /// <summary>
    /// Function to build a new asteroids renderer.
    /// </summary>
    /// <param name="graphics">The graphics interface to use.</param>
    /// <param name="form">The form used to display the rendered data.</param>
    /// <returns>A new instance of the <see cref="Asteroids"/> class.</returns>
    public static Asteroids Create(GorgonGraphics graphics, Form form)
    {
        GorgonGraphicsPsoBuilder psoBuilder = new(graphics);
        GorgonSwapChain swapChain = new(graphics, "Asteroids SwapChain", form.Handle, new GorgonSwapChainInfo(form.ClientSize.Width, form.ClientSize.Height, BufferFormat.R8G8B8A8_UNorm));
        GorgonDepthStencilView depth = GorgonDepthStencilView.CreateDepthStencilView(graphics, "Asteroids Depth/Stencil", BufferFormat.D24_UNorm_S8_UInt, swapChain.Width, swapChain.Height);
        GorgonGraphicsPsoFactory graphicsPsoFactory = new(graphics);
        GorgonComputePsoFactory computePsoFactory = new(graphics);

        IReadOnlyDictionary<string, GorgonShader> shaders = LoadShaders(graphics);

        AsteroidModel asteroid = new(graphics, 2.0f);

        GorgonStructuredBufferView asteroidField = CreateAsteroids(graphics);

        GorgonComputePso computePso = computePsoFactory.CreateOrGetPso("Asteroid Compute PSO", shaders["CS"]);

        psoBuilder.RasterizerState(GorgonRasterState.Default)
                  .DepthStencilState(GorgonDepthStencilState.DepthEnabled, depth.Format)
                  .OutputFormat(swapChain.Format)
                  .PixelShader(shaders["PS"]);

        GorgonGraphicsPso gfxPso = graphicsPsoFactory.CreateOrGetPso("Asteroid Gfx PSO", shaders["VS"], psoBuilder);

        // The execute buffer holds the draw commands that the compute shader writes.
        //
        // There is room for one command per asteroid, in case every asteroid is visible. Each command is 24 bytes:
        // - 4 bytes for the execute constant, which tells the vertex shader which asteroid it is drawing.
        // - 20 bytes for the indexed draw: the index count, the instance count, the start index, the base vertex, and the start instance.
        //
        // The buffer also holds 1 counter, which the compute shader increments for each command it writes. Read/write access is needed so the compute shader can write to it.
        GorgonExecuteBuffer executeBuffer = new(graphics, "Asteroids Execute Buffer", new GorgonExecuteBufferInfo(AsteroidCount, 24)
        {
            CounterCount = 1,
            HasReadWriteAccess = true
        });

        // The compute shader runs 64 threads per group, so we need enough groups to give every asteroid a thread.
        //
        // We tell the dispatch which buffers it uses so Gorgon can place the right barriers. The commands and the counter are both views of the execute buffer, so we only need to
        // assign the buffer once.
        GorgonDispatchCall dispatchCall = new(computePso, (AsteroidCount + 63) / 64, 1, 1);
        dispatchCall.AssignBuffer(new GorgonUsedBuffer(asteroidField, ShaderStage.Compute, BufferUsage.ReadOnly));
        dispatchCall.AssignBuffer(new GorgonUsedBuffer(executeBuffer, ShaderStage.Compute, BufferUsage.ReadWrite));

        // The execute call draws the commands with our asteroid mesh. CreateGpuRendering tells it that the commands, and the number of commands, are written by a shader on the GPU.
        // Each command sets 1 execute constant, starting at constant 0.
        //
        // The command execution count is the most commands the GPU will run. The real number is the lesser of this and the counter the compute shader fills in.
        GorgonIndexedExecuteCall executeCall = GorgonIndexedExecuteCall.CreateGpuRendering(gfxPso, executeBuffer, asteroid.IndexBuffer, 0, 1);
        executeCall.CommandExecutionCount = AsteroidCount;
        executeCall.AssignBuffer(new GorgonUsedBuffer(asteroid.VertexBuffer, ShaderStage.Vertex, BufferUsage.ReadOnly));
        executeCall.AssignTexture(new GorgonUsedTexture(asteroid.NoiseTexture, ShaderStage.Vertex, TextureUsage.ReadOnly));

        return new Asteroids(graphics, swapChain, depth, computePsoFactory, graphicsPsoFactory, asteroid, asteroidField, executeBuffer, executeCall, dispatchCall);
    }

    /// <summary>Initializes a new instance of the <see cref="Asteroids"/> class.</summary>
    /// <param name="graphics">The graphics interface for this renderer.</param>
    /// <param name="swapChain">The swap chain for displaying the rendering.</param>
    /// <param name="depth">The depth buffer to use.</param>
    /// <param name="computePsoFactory">The factory for compute PSOs.</param>
    /// <param name="graphicsPsoFactory">The factory for graphics PSOs.</param>
    /// <param name="asteroid">The asteroid model.</param>
    /// <param name="asteroidField">The asteroid field.</param>
    /// <param name="executeBuffer">The buffer for command execution.</param>
    /// <param name="executeCall">The execute call used to render the model.</param>
    /// <param name="dispatchCall">The dispatch call used to cull the objects.</param>
    private Asteroids(GorgonGraphics graphics, 
        GorgonSwapChain swapChain, 
        GorgonDepthStencilView depth, 
        GorgonComputePsoFactory computePsoFactory, 
        GorgonGraphicsPsoFactory graphicsPsoFactory, 
        AsteroidModel asteroid, 
        GorgonStructuredBufferView asteroidField, 
        GorgonExecuteBuffer executeBuffer,
        GorgonIndexedExecuteCall executeCall, 
        GorgonDispatchCall dispatchCall)
    {
        _graphics = graphics;
        _swapChain = swapChain;
        _swapDepth = depth;
        _computePsoFactory = computePsoFactory;
        _graphicsPsoFactory = graphicsPsoFactory;        
        _asteroidModel = asteroid;
        _asteroidField = asteroidField;

        // Asteroids closer than 60 times their radius use the most detailed mesh, those closer than 110 times their radius use the middle one, and the rest use the least detailed one.
        // Measuring relative to the radius means large asteroids keep their detail for longer, which hides the change between levels.
        _renderData.NearFarLodTint = new Vector4(60.0f, 110.0f, 0, 0);
        _renderData.VertexBufferHandle = asteroid.VertexBuffer.GetViewHandle();
        _renderData.NoiseTextureHandle = asteroid.NoiseTexture.GetViewHandle();
        _renderData.AsteroidFieldHandle = asteroidField.GetViewHandle();

        // The start index and index count of each level of detail in the index buffer. The compute shader copies these into the command for each asteroid.
        for (int i = 0; i < 3; ++i)
        {
            _renderData.Lod[i] = new(_asteroidModel.LodIndexRanges[i].Minimum, _asteroidModel.LodIndexRanges[i].Length, 0, 0);
        }

        _executeBuffer = executeBuffer;
        _commandsView = _executeBuffer.GetCommandsReadWriteView();
        _counterView = _executeBuffer.GetCountersReadWriteView();

        _renderData.CommandsHandle = _commandsView.GetViewHandle();
        _renderData.CountersHandle = _counterView.GetViewHandle();

        _renderData.AsteroidCount = AsteroidCount;

        _executeCall = executeCall;
        _dispatchCall = dispatchCall;

        Camera = new GorgonPerspectiveCamera(new Vector2(_swapChain.Width, _swapChain.Height))
        {            
            Position = new Vector3(0, 0, -3.0f)
        };
        // Convert an 80 degree horizontal field of view into the vertical field of view that the camera expects.
        Camera.Fov = 2.0f * ((80.0f / 2).ToRadians().Tan() / Camera.AspectRatio).ToDegrees();
        _frustum = new GorgonBoundingFrustum();
    }
}
