// Gorgon.
// Copyright (C) 2025 Michael Winsor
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
// Created: October 20, 2025 5:57:46 PM
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;
using Gorgon.Core;
using Gorgon.Diagnostics;
using Gorgon.Graphics.Core.Properties;
using Gorgon.Graphics.Imaging;
using Gorgon.Math;
using Gorgon.Native;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace Gorgon.Graphics.Core;

/// <summary>
/// A list of commands to send to the GPU.
/// </summary>
/// <remarks>
/// <para>
/// A command list records commands for the GPU, such as draws, clears and copies, and sends them to the GPU when it is submitted. Command lists are returned by <see cref="GorgonGraphics.GetCommandList"/>, 
/// recorded, and then passed to <see cref="GorgonGraphics.Submit(GorgonCommandList)"/> at the end of the frame. Once a command list is submitted, it stops recording (see <see cref="IsRecording"/>) and cannot 
/// be used again. A new command list is retrieved for the next frame.
/// </para>
/// <para>
/// The render targets, depth/stencil, viewports and scissor rectangles set on a command list are used by every draw and execute call recorded after them, until they are changed. Constants are used by every 
/// draw, dispatch and execute call recorded after them. Most methods return the command list, so calls can be chained (e.g. <c>list.SetRenderTarget(target).SetViewport(viewport)</c>).
/// </para>
/// <para>
/// Compute work recorded with <see cref="Dispatch(GorgonDispatchCall)"/> or <see cref="Execute(GorgonComputeExecuteCall)"/> runs on the graphics queue, in order with the draws. To run compute work on the 
/// compute queue, use a <see cref="GorgonComputeCommandList"/> instead.
/// </para>
/// <para>
/// Gorgon adds the barriers needed by the commands automatically, based on the resources that each command uses. The 
/// <see cref="SetBarrier(GorgonTextureCommon, BarrierSync, BarrierAccess, BarrierLayout, GorgonSubResourceRange?, bool)"/> and <see cref="Reset(ReadOnlySpan{IGorgonTextureView{GorgonTextureCommon}})"/> 
/// methods are available for cases that need explicit control.
/// </para>
/// <para>
/// <note type="warning">
/// <para>
/// A command list is <b>not</b> thread safe. Multiple command lists can be recorded on separate threads, as long as each command list is only used by one thread.
/// </para>
/// </note>
/// </para>
/// </remarks>
/// <seealso cref="GorgonGraphics"/>
/// <seealso cref="GorgonDrawCall"/>
/// <seealso cref="GorgonExecuteCall"/>
/// <seealso cref="GorgonComputeCommandList"/>
public sealed unsafe class GorgonCommandList
    : IGorgonNamedObject, IGorgonCopyMethodsFluent<GorgonCommandList>, IGorgonBarrierManagement<GorgonCommandList>
{
    private ComPtr<ID3D12GraphicsCommandList10> _list;
    private ComPtr<ID3D12CommandList> _baseList;
    private string _name;
    private readonly GorgonResourceCopier _resourceCopier;
    private readonly IGorgonResourceWriter _resourceWriter;
    private readonly CpuBufferAllocation[] _constantWriteData = new CpuBufferAllocation[GorgonGraphics.MaxRootCbvCount];
    private D3D12_CPU_DESCRIPTOR_HANDLE _depthStencilView;
    private bool _depthStencilChanged;
    private readonly GorgonRenderTargetView[] _renderTargetViews = new GorgonRenderTargetView[GorgonVideoAdapterInfo.MaxRenderTargetCount];
    private readonly D3D12_CPU_DESCRIPTOR_HANDLE[] _d3dRtvs = new D3D12_CPU_DESCRIPTOR_HANDLE[GorgonVideoAdapterInfo.MaxRenderTargetCount];
    private uint _rtvsCount;
    private bool _rtvsChanged;
    private readonly GorgonViewport[] _viewports = new GorgonViewport[D3D12.D3D12_VIEWPORT_AND_SCISSORRECT_OBJECT_COUNT_PER_PIPELINE];
    private readonly D3D12_VIEWPORT[] _d3dViewports = new D3D12_VIEWPORT[D3D12.D3D12_VIEWPORT_AND_SCISSORRECT_OBJECT_COUNT_PER_PIPELINE];
    private uint _viewportCount;
    private bool _viewportsChanged;
    private readonly GorgonRectangle[] _scissors = new GorgonRectangle[D3D12.D3D12_VIEWPORT_AND_SCISSORRECT_OBJECT_COUNT_PER_PIPELINE];
    private readonly RECT[] _d3dScissors = new RECT[D3D12.D3D12_VIEWPORT_AND_SCISSORRECT_OBJECT_COUNT_PER_PIPELINE];
    private uint _scissorCount;
    private bool _scissorsChanged;
    private readonly GpuDescriptorHeap _samplerDescriptors;
    private readonly GpuDescriptorHeap _viewDescriptors;
    private readonly MegaBufferPool _megaBuffer;
    private readonly VirtualTextureTilePool _textureTilePool;
    private readonly CpuResourceHeapPool _uploadHeaps;
    private CpuBufferHeap? _constantHeap;
    private GorgonIndexBuffer? _currentIndexBuffer;
    private GorgonGraphicsPso? _currentPso;
    private GorgonComputePso? _currentComputePso;
    private readonly HashSet<nint> _trackedResources = new(256);
    private uint _dirtyRootConstants;
    private readonly Queue<List<int>> _queryListIndexPool = [];
    private readonly Dictionary<GorgonQuery, List<int>> _activeQueries = [];
    private readonly Dictionary<GorgonQuery, List<int>> _endedQueries = [];
    private readonly StringBuilder _nameBuilder = new();
    private readonly List<ReadbackMemory> _readbacks = [];

    /// <summary>
    /// Property to set or return the allocator associated with the command list.
    /// </summary>
    internal CommandAllocator? Allocator
    {
        get;
        private set
        {
            if (ReferenceEquals(field, value))
            {
                return;
            }

            field?.HasCommandList = false;
            field = value;
            field?.HasCommandList = true;
        }
    }

    /// <summary>
    /// Property to return the manager for the barriers used by this command list.
    /// </summary>
    internal BarrierManager BarrierManager
    {
        get;
    }

    /// <summary>
    /// Property to return the D3D command list. 
    /// </summary>
    internal ref readonly ComPtr<ID3D12GraphicsCommandList10> D3DGraphicsCommandList => ref _list;

    /// <summary>
    /// Property to return the D3D command list. 
    /// </summary>
    internal ref readonly ComPtr<ID3D12CommandList> D3DCommandList => ref _baseList;

    /// <summary>
    /// Property to return the queue assigned to the command list.
    /// </summary>
    internal CommandQueue Queue
    {
        get;
    }

    /// <summary>
    /// Property to return the list of swap chains to use as presenters.
    /// </summary>
    internal List<(GorgonSwapChain SwapChain, int PresentInterval)> Presenters
    {
        get;
    } = [];

    /// <summary>
    /// Property to return the render targets assigned to this command list.
    /// </summary>
    /// <seealso cref="SetRenderTargets(ReadOnlySpan{GorgonRenderTargetView}, GorgonDepthStencilView?)"/>
    public ReadOnlySpan<GorgonRenderTargetView> RenderTargets => _renderTargetViews.AsSpan(0, (int)_rtvsCount);

    /// <summary>
    /// Property to return the viewports assigned to this command list.
    /// </summary>
    /// <seealso cref="SetViewports(ReadOnlySpan{GorgonViewport})"/>
    public ReadOnlySpan<GorgonViewport> Viewports => _viewports.AsSpan(0, (int)_viewportCount);

    /// <summary>
    /// Property to return the scissor rectangles assigned to this command list.
    /// </summary>
    /// <seealso cref="SetScissorRectangles(ReadOnlySpan{GorgonRectangle})"/>
    public ReadOnlySpan<GorgonRectangle> ScissorRectangles => _scissors.AsSpan(0, (int)_scissorCount);

    /// <summary>
    /// Property to return whether the command list is recording commands.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A command list records commands from the time it is returned by <see cref="GorgonGraphics.GetCommandList"/> until it is submitted. When this value is <b>false</b>, the command list cannot be used.
    /// </para>
    /// </remarks>
    /// <seealso cref="GorgonGraphics"/>
    public bool IsRecording
    {
        get;
        internal set;
    }

    /// <summary>
    /// Property to return the depth/stencil view assigned to this command list.
    /// </summary>
    /// <seealso cref="SetRenderTargets(ReadOnlySpan{GorgonRenderTargetView}, GorgonDepthStencilView?)"/>
    public GorgonDepthStencilView? DepthStencil
    {
        get;
        private set;
    }

    /// <summary>
    /// Property to return the graphics interface associated with this command list.
    /// </summary>
    public GorgonGraphics Graphics
    {
        get;
    }

    /// <inheritdoc/>
    public string Name
    {
        get => _name;
        private set
        {
            string name = GorgonGraphicsFactory.GenerateName(value, nameof(GorgonCommandList));

            if (string.Equals(name, _name, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _name = name;

            if (!D3DGraphicsCommandList.IsNull)
            {
                _nameBuilder.Length = 0;
                _nameBuilder.Append("D3D12 ");
                _nameBuilder.Append(Queue.Type.ToStringConstant());
                _nameBuilder.Append(' ');
                _nameBuilder.Append(_name);
                D3DGraphicsCommandList.SetD3DDebugName(_nameBuilder.ToString());
            }
        }
    }

    /// <summary>
    /// Function to create the native D3D 12 backing command list object.
    /// </summary>
    /// <returns>The COM pointer to the native command list object.</returns>
    private ComPtr<ID3D12GraphicsCommandList10> CreateNative()
    {
        ComPtr<ID3D12GraphicsCommandList10> result = default;

        Graphics.Log.Print($"Creating {nameof(GorgonCommandList)} '{Name}'...", LoggingLevel.Intermediate);

        Graphics.D3DDevice.Get()->CreateCommandList1(0, Queue.Type, D3D12_COMMAND_LIST_FLAGS.D3D12_COMMAND_LIST_FLAG_NONE, Win32.__uuidof<ID3D12GraphicsCommandList10>(), (void**)result.GetAddressOf())
            .ThrowIfFailed(GorgonResult.CannotCreate, Resources.GORGFX_ERR_CANNOT_CREATE_COMMAND_LIST);

        _nameBuilder.Length = 0;
        _nameBuilder.Append("D3D12 ");
        _nameBuilder.Append(Queue.Type);
        _nameBuilder.Append(' ');
        _nameBuilder.Append(_name);
        result.SetD3DDebugName(_nameBuilder.ToString());

        return result;
    }

    /// <summary>
    /// Function to assign an index buffer to the command list.
    /// </summary>
    /// <param name="indexBuffer">The index buffer to apply.</param>
    private void ApplyIndexBuffer(GorgonIndexBuffer? indexBuffer)
    {
        if (_currentIndexBuffer == indexBuffer)
        {
            return;
        }


        if (indexBuffer is null)
        {
            _list.Get()->IASetIndexBuffer(null);
            _currentIndexBuffer = null;
            return;
        }

        if (indexBuffer.IsDisposed)
        {
            throw new ObjectDisposedException(nameof(GorgonIndexBuffer), string.Format(Resources.GORGFX_ERR_BUFFER_DISPOSED, indexBuffer.Name));
        }

        TrackResource(indexBuffer);
        SetBarrier(indexBuffer, BarrierSync.IndexInput, BarrierAccess.IndexBuffer);

        D3D12_INDEX_BUFFER_VIEW view = new()
        {
            BufferLocation = indexBuffer.D3DResource.Get()->GetGPUVirtualAddress(),
            Format = indexBuffer.Use32BitIndices ? DXGI_FORMAT.DXGI_FORMAT_R32_UINT : DXGI_FORMAT.DXGI_FORMAT_R16_UINT,
            SizeInBytes = (uint)indexBuffer.SizeInBytes
        };

        _list.Get()->IASetIndexBuffer(&view);
        _currentIndexBuffer = indexBuffer;
    }

    /// <summary>
    /// Function to apply constant value writes.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ApplyConstantWrites(bool compute)
    {
        uint dirty = (compute ? (_dirtyRootConstants >> 16) : _dirtyRootConstants) & 0xffff;

        while (dirty != 0)
        {
            int index = BitOperations.TrailingZeroCount(dirty);
            ref CpuBufferAllocation allocation = ref _constantWriteData[index];

            if (!compute)
            {
                _list.Get()->SetGraphicsRootConstantBufferView((uint)index, allocation.GpuAddress);
            }
            else
            {
                _list.Get()->SetComputeRootConstantBufferView((uint)index, allocation.GpuAddress);
            }

            dirty &= (dirty - 1);
        }

        _dirtyRootConstants = compute ? (_dirtyRootConstants & 0xffff) : (_dirtyRootConstants & 0xffff0000);
    }

    /// <summary>
    /// Function to set the barriers for textures on a draw call.
    /// </summary>
    /// <param name="textures">The textures on the draw call.</param>
    private void ApplyTextureBarriers(List<GorgonUsedTexture> textures)
    {
        if (textures.Count == 0)
        {
            return;
        }

        for (int i = 0; i < textures.Count; ++i)
        {
            (GorgonTextureCommon? texture, ShaderStage shader, TextureUsage usage) = textures[i];

            if (texture is null)
            {
                continue;
            }

            if (texture.IsDisposed)
            {
                throw new ObjectDisposedException(texture.GetType().Name, string.Format(Resources.GORGFX_ERR_BUFFER_DISPOSED, texture.Name));
            }

            TrackResource(texture);

            BarrierSync sync = shader.ToSync();

            BarrierAccess access = usage switch
            {
                TextureUsage.ReadWrite => BarrierAccess.ReadWrite,
                _ => BarrierAccess.ShaderResource,
            };

            BarrierLayout layout = usage switch
            {
                TextureUsage.ReadWrite => BarrierLayout.ReadWrite,
                _ => BarrierLayout.ShaderResource,
            };

            SetBarrier(texture, sync, access, layout, textures[i].SubResources);
        }
    }

    /// <summary>
    /// Function to apply barriers to buffers used in a draw call.
    /// </summary>
    private void ApplyBufferBarriers(List<GorgonUsedBuffer> buffers)
    {
        // ExecuteIndirect does not use a shader stage, it's its own thing.
        static BarrierSync GetSyncForBuffer(BufferUsage usage, ShaderStage stage) => usage != BufferUsage.IndirectArguments ? stage.ToSync() : BarrierSync.ExecuteIndirect;
        static BarrierAccess GetAccessForBuffer(BufferUsage usage) => usage switch
        {
            BufferUsage.ConstantBuffer => BarrierAccess.ConstantBuffer,
            BufferUsage.ReadWrite => BarrierAccess.ReadWrite,
            BufferUsage.ReadOnlyAndReadWrite => BarrierAccess.ReadWrite | BarrierAccess.ShaderResource,
            BufferUsage.IndirectArguments => BarrierAccess.IndirectArgument,
            _ => BarrierAccess.ShaderResource,
        };

        // We need to validate that the buffers that are reading do not overlap their data regions with buffers that are writing.
        // Since we are using the MegaBuffer approach, this is a potential hazard. But, we also need to ensure that we're not trying to 
        // make a single non-UAV buffer (user facing, not mega buffer) with read access and write access simultaneously (e.g. SRV | COPY_DEST).
        static int Intersects(GorgonGpuBufferCommon buffer, int bufferIndex, BarrierSync sync, BarrierAccess access, IList<GorgonUsedBuffer> buffers)
        {
            ulong bufferStart = buffer.ResourceOffset;
            ulong bufferEnd = (ulong)buffer.SizeInBytes + buffer.ResourceOffset;

            for (int i = 0; i < buffers.Count; ++i)
            {
                if (bufferIndex == i)
                {
                    continue;
                }

                (GorgonGpuBufferCommon? otherBuffer, ShaderStage otherStage, BufferUsage otherUsage) = buffers[i];

                if ((otherBuffer is null) || (otherBuffer.ResourceID != buffer.ResourceID))
                {
                    continue;
                }

                BarrierSync otherSync = GetSyncForBuffer(otherUsage, otherStage);
                BarrierAccess otherAccess = GetAccessForBuffer(otherUsage);

                ulong otherEnd = (ulong)otherBuffer.SizeInBytes + otherBuffer.ResourceOffset;

                if ((bufferStart < otherEnd) && (otherBuffer.ResourceOffset < bufferEnd))
                {
                    // If they aren't changing the barrier, then we don't care.
                    if ((otherSync != sync) || (otherAccess != access))
                    {
                        return i;
                    }
                }
            }

            return -1;
        }

        BarrierSync megaSync = BarrierSync.None;
        BarrierAccess megaAccess = BarrierAccess.Common;

        for (int i = 0; i < buffers.Count; ++i)
        {
            (GorgonGpuBufferCommon? buffer, ShaderStage stage, BufferUsage usage) = buffers[i];

            if (buffer is null)
            {
                continue;
            }

            BarrierSync sync = GetSyncForBuffer(usage, stage);
            BarrierAccess access = GetAccessForBuffer(usage);

            if (buffer.IsDisposed)
            {
                throw new ObjectDisposedException(nameof(GorgonGpuBufferCommon), string.Format(Resources.GORGFX_ERR_BUFFER_DISPOSED, buffer.Name));
            }

            if (!buffer.IsMegaBufferResource)
            {
                // If this buffer is not from the mega buffer, then just set its barrier as-is.
                if (BarrierManager.AddBarrier(buffer, sync, access))
                {
                    TrackResource(buffer);
                }

                continue;
            }

            // Multiple buffers cannot be used with different states in the same memory range.
            // We'll check here to see if this buffer intersects any other buffers, and if it 
            // does, we'll throw an exception.
            if (Graphics.IsInDebugMode)
            {
                int collisionIndex = Intersects(buffer, i, sync, access, buffers);

                if (collisionIndex != -1)
                {
                    throw new GorgonException(GorgonResult.CannotExecute, string.Format(Resources.GORGFX_ERR_BUFFERS_AND_BARRIER_OVERLAP, buffer, sync, access,
                                                                                        buffers[collisionIndex].Buffer,
                                                                                        GetSyncForBuffer(buffers[collisionIndex].Usage, buffers[collisionIndex].Shader),
                                                                                        GetAccessForBuffer(buffers[collisionIndex].Usage)));
                }
            }

            // Otherwise, combine the access/sync patterns to we can use the mega buffer resource 
            // for whatever we have in mind.
            megaSync |= sync;
            megaAccess |= access;

            if (BarrierManager.AddBarrier(buffer, megaSync, megaAccess))
            {
                TrackResource(buffer);
            }
        }
    }

    /// <summary>
    /// Function to assign any pending render target views.
    /// </summary>
    private void ApplyRenderTargets()
    {
        if ((!_rtvsChanged) && (!_depthStencilChanged))
        {
            return;
        }

        D3D12_CPU_DESCRIPTOR_HANDLE dsvHandle = _depthStencilView;

        if (_rtvsCount != 0)
        {
            fixed (D3D12_CPU_DESCRIPTOR_HANDLE* rtvHandlePtr = &_d3dRtvs[0])
            {
                _list.Get()->OMSetRenderTargets(_rtvsCount, rtvHandlePtr, false, dsvHandle != D3D12_CPU_DESCRIPTOR_HANDLE.DEFAULT ? &dsvHandle : null);
            }
        }
        else
        {
            _list.Get()->OMSetRenderTargets(0, null, false, dsvHandle != D3D12_CPU_DESCRIPTOR_HANDLE.DEFAULT ? &dsvHandle : null);
        }

        _rtvsChanged = false;
        _depthStencilChanged = false;
    }

    /// <summary>
    /// Function to apply the PSO for the command list.
    /// </summary>
    /// <param name="pso">The pipeline state to apply.</param>
    private void ApplyPso(GorgonGraphicsPso pso)
    {
        ObjectDisposedException.ThrowIf(pso.D3DPso.IsNull, pso);

        if (_currentPso == pso)
        {
            return;
        }

        TrackResource(pso.D3DPso);

        _list.Get()->SetPipelineState((PID3D12PipelineState)pso.D3DPso.Get());
        _list.Get()->IASetPrimitiveTopology((D3D_PRIMITIVE_TOPOLOGY)pso.PrimitiveType);
        _currentPso = pso;
        _currentComputePso = null;
    }

    /// <summary>
    /// Function to apply the compute PSO for the command list.
    /// </summary>
    /// <param name="pso">The pipeline state to apply.</param>
    private void ApplyComputePso(GorgonComputePso pso)
    {
        ObjectDisposedException.ThrowIf(pso.D3DPso.IsNull, pso);

        if (_currentComputePso == pso)
        {
            return;
        }

        TrackResource(pso.D3DPso);

        _list.Get()->SetPipelineState((PID3D12PipelineState)pso.D3DPso.Get());
        _currentComputePso = pso;
        _currentPso = null;
    }

    /// <summary>
    /// Function to apply the viewports and scissor rectangles.
    /// </summary>
    private void ApplyViewSetup()
    {
        if (_viewportsChanged)
        {
            if (_viewportCount != 0)
            {
                fixed (D3D12_VIEWPORT* vpPtr = &_d3dViewports[0])
                {
                    _list.Get()->RSSetViewports(_viewportCount, vpPtr);
                }
            }
            else
            {
                _list.Get()->RSSetViewports(0, null);
            }

            _viewportsChanged = false;
        }

        if (!_scissorsChanged)
        {
            return;
        }

        if (_scissorCount != 0)
        {
            fixed (RECT* scissorPtr = &_d3dScissors[0])
            {
                _list.Get()->RSSetScissorRects(_scissorCount, scissorPtr);
            }
        }
        else
        {
            _list.Get()->RSSetScissorRects(0, null);
        }

        _scissorsChanged = false;
    }

    /// <summary>
    /// Function to clear a depth/stencil to the specified values.
    /// </summary>
    /// <param name="depthStencil">The depth/stencil view containing the texture to clear.</param>
    /// <param name="depthValue">The depth value to write.</param>
    /// <param name="stencilValue">The stencil value to write.</param>
    /// <param name="clearRects">[Optional] Defines a list of regions to clear on the depth/stencil texture.</param>
    /// <param name="flags">The flags to use for clearing the buffer.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    private GorgonCommandList ClearDepthStencil(GorgonDepthStencilView depthStencil, float depthValue, byte stencilValue, IReadOnlyList<GorgonRectangle>? clearRects, D3D12_CLEAR_FLAGS flags)
    {
        if (!depthStencil.FormatInfo.HasDepth)
        {
            return this;
        }

        if (!depthStencil.FormatInfo.HasStencil)
        {
            flags &= ~D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_STENCIL;
        }

        // Nothing to clear.
        if (flags == 0)
        {
            return this;
        }

        TrackResource(depthStencil.Texture);
        // Every plane of the view is covered: clearing a depth/stencil format writes the stencil plane too.
        GorgonSubResourceRange range = new(depthStencil.MipLevel, 1, depthStencil.ArrayIndex, depthStencil.ArrayCount, 0, Graphics.FormatSupport[depthStencil.Format].PlaneCount);

        SetBarrier(depthStencil.Texture, BarrierSync.DepthStencil, BarrierAccess.DepthStencilWrite, BarrierLayout.DepthStencilWrite, range, force: true);

        clearRects ??= [];

        if (clearRects.Count == 0)
        {
            _list.Get()->ClearDepthStencilView(depthStencil.GetCpuHandle(), flags, depthValue, stencilValue, 0, null);
        }
        else
        {
            RECT* rects = stackalloc RECT[clearRects.Count];

            for (int i = 0; i < clearRects.Count; ++i)
            {
                GorgonRectangle rect = clearRects[i];
                rects[i] = new RECT(rect.Left, rect.Top, rect.Right, rect.Bottom);
            }
            _list.Get()->ClearDepthStencilView(depthStencil.GetCpuHandle(), flags, depthValue, stencilValue, (uint)clearRects.Count, rects);
        }

        return this;
    }


    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool ValidateDrawCall(GorgonDrawCallCommon drawCall)
    {
        if (drawCall.Pso is null)
        {
            throw new ArgumentException(Resources.GORGFX_ERR_NEEDS_PSO, nameof(drawCall));
        }

        if (drawCall.InstanceCount < 1)
        {
            Graphics.Log.PrintWarning($"The draw call requires at least 1 instance value. The number of instances are {drawCall.InstanceCount}. Nothing will be drawn.", LoggingLevel.Simple);
            return false;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool ValidateDispatchCall(GorgonDispatchCall dispatchCall)
    {
        if (dispatchCall.Pso is null)
        {
            throw new ArgumentException(Resources.GORGFX_ERR_NEEDS_PSO, nameof(dispatchCall));
        }

        if ((dispatchCall.ThreadXGroupCount > D3D12.D3D12_CS_DISPATCH_MAX_THREAD_GROUPS_PER_DIMENSION) || (dispatchCall.ThreadYGroupCount > D3D12.D3D12_CS_DISPATCH_MAX_THREAD_GROUPS_PER_DIMENSION) || (dispatchCall.ThreadZGroupCount > D3D12.D3D12_CS_DISPATCH_MAX_THREAD_GROUPS_PER_DIMENSION))
        {
            throw new ArgumentException(string.Format(Resources.GORGFX_ERR_DISPATCH_THREADGROUP_COUNT_TOO_HIGH, D3D12.D3D12_CS_DISPATCH_MAX_THREAD_GROUPS_PER_DIMENSION, dispatchCall.ThreadXGroupCount, dispatchCall.ThreadYGroupCount, dispatchCall.ThreadZGroupCount), nameof(dispatchCall));
        }

        if ((dispatchCall.ThreadXGroupCount < 1) || (dispatchCall.ThreadYGroupCount < 1) || (dispatchCall.ThreadZGroupCount < 1))
        {
            Graphics.Log.PrintWarning($"The dispatch call requires at least 1 thread group count value for each dimension. The number of thread groups are {dispatchCall.ThreadXGroupCount}x{dispatchCall.ThreadYGroupCount}x{dispatchCall.ThreadZGroupCount}. Nothing will be executed.", LoggingLevel.Simple);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Function to validate the state of an execute call before it is executed.
    /// </summary>
    /// <param name="executeCall">The execute call to validate.</param>
    /// <exception cref="ObjectDisposedException">Thrown if the commands buffer is disposed.</exception>
    /// <exception cref="ArgumentException">Thrown if the range of commands to execute, or the counter index used for GPU rendering, is out of range.</exception>
    private static void ValidateExecuteCall(GorgonExecuteCallCommon executeCall)
    {
        if (executeCall.Commands.IsDisposed)
        {
            throw new ObjectDisposedException(nameof(GorgonExecuteBuffer), string.Format(Resources.GORGFX_ERR_BUFFER_DISPOSED, executeCall.Commands.Name));
        }

        if ((executeCall.CommandExecutionStartIndex < 0) || (executeCall.CommandExecutionCount < 0)
            || ((executeCall.CommandExecutionStartIndex + executeCall.CommandExecutionCount) > executeCall.CommandCount))
        {
            throw new ArgumentException(string.Format(Resources.GORGFX_ERR_EXECUTE_RANGE_INVALID, executeCall.CommandExecutionStartIndex, executeCall.CommandExecutionCount, executeCall.CommandCount),
                                        nameof(executeCall));
        }

        if (executeCall.Usage != ExecuteUsage.GpuRendering)
        {
            return;
        }

        if ((executeCall.CounterIndex < 0) || (executeCall.CounterIndex >= executeCall.CounterCount))
        {
            throw new ArgumentException(string.Format(Resources.GORGFX_ERR_EXECUTE_COUNTER_INDEX_INVALID, executeCall.CounterIndex, executeCall.CounterCount), nameof(executeCall));
        }
    }

    /// <summary>
    /// Function to validate the state of an execute call before it is executed.
    /// </summary>
    /// <param name="executeCall">The execute call to validate.</param>
    /// <exception cref="ObjectDisposedException">Thrown if the commands buffer is disposed.</exception>
    /// <exception cref="ArgumentException">Thrown if the range of commands to execute, or the counter index used for GPU rendering, is out of range.</exception>
    private static void ValidateExecuteCall(GorgonComputeExecuteCall executeCall)
    {
        if (executeCall.Commands.IsDisposed)
        {
            throw new ObjectDisposedException(nameof(GorgonExecuteBuffer), string.Format(Resources.GORGFX_ERR_BUFFER_DISPOSED, executeCall.Commands.Name));
        }

        if ((executeCall.CommandExecutionStartIndex < 0) || (executeCall.CommandExecutionCount < 0)
            || ((executeCall.CommandExecutionStartIndex + executeCall.CommandExecutionCount) > executeCall.CommandCount))
        {
            throw new ArgumentException(string.Format(Resources.GORGFX_ERR_EXECUTE_RANGE_INVALID, executeCall.CommandExecutionStartIndex, executeCall.CommandExecutionCount, executeCall.CommandCount),
                                        nameof(executeCall));
        }

        if (executeCall.Usage != ExecuteUsage.GpuRendering)
        {
            return;
        }

        if ((executeCall.CounterIndex < 0) || (executeCall.CounterIndex >= executeCall.CounterCount))
        {
            throw new ArgumentException(string.Format(Resources.GORGFX_ERR_EXECUTE_COUNTER_INDEX_INVALID, executeCall.CounterIndex, executeCall.CounterCount), nameof(executeCall));
        }
    }

    /// <summary>
    /// Function to clear a buffer read/write view with the specified integer values.
    /// </summary>
    /// <param name="view">The buffer read/write view to clear.</param>
    /// <param name="values">The values to fill the view with.</param>
    /// <returns>The fluent interface for the command list.</returns>
    private GorgonCommandList ClearBufferReadWriteView(GorgonShaderBufferRwView view, Vector128<int> values)
    {
        SetBarrier(view.Buffer, BarrierSync.ClearReadWriteView, BarrierAccess.ReadWrite, force: true);

        TrackResource(view.Buffer);

        D3D12_GPU_DESCRIPTOR_HANDLE gpuHandle = Graphics.Descriptors.GpuViewDescriptors.D3DGpuHandle;
        gpuHandle.Offset(view.GetViewHandle(), Graphics.Descriptors.GpuViewDescriptors.DescriptorSize);

        _list.Get()->ClearUnorderedAccessViewUint(gpuHandle, view.CpuAllocation.CpuHandle, (PID3D12Resource2)view.Buffer.D3DResource.Get(), (uint*)&values, 0, null);

        return this;
    }

    /// <summary>
    /// Function to present the swap chains added to the list.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Present()
    {
        for (int i = 0; i < Presenters.Count; ++i)
        {
            (GorgonSwapChain swapChain, int interval) = Presenters[i];
            swapChain.Present((uint)interval);
        }
    }

    /// <summary>
    /// Function to begin recordinf of the command list.
    /// </summary>
    /// <param name="currentFrame">The current frame for our in-flight frame values.</param>
    /// <param name="rootSignature">The global root signature for the application.</param>
    internal void BeginRecording(int currentFrame, ref readonly ComPtr<ID3D12RootSignature> rootSignature)
    {
        ResetState(Name, Allocator);

        // Wait for the next frame to become available.
        Queue.WaitForFence(Queue.FrameFenceValue[currentFrame]);

        // Signal any resources that are awaiting destruction.
        Queue.Tracker.Signal();

        // Any previous barriers on this command list should be voided.
        BarrierManager.Clear();

        // Ensure we have our heaps set prior to the root signature.
        ID3D12DescriptorHeap** heaps = stackalloc ID3D12DescriptorHeap*[2]
        {
            _samplerDescriptors.D3DHeap.Get(),
            _viewDescriptors.D3DHeap.Get()
        };

        _list.Get()->SetDescriptorHeaps(2, heaps);
        if (Queue.Type == D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT)
        {
            _list.Get()->SetGraphicsRootSignature(rootSignature.Get());
        }
        _list.Get()->SetComputeRootSignature(rootSignature.Get());
    }

    /// <summary>
    /// Function to commit and finalize any pending barriers.
    /// </summary>
    internal void CommitBarriers()
    {
        if (Presenters.Count != 0)
        {
            // Transition any presenters back to the common state before moving on.
            for (int i = 0; i < Presenters.Count; ++i)
            {
                SetBarrier(Presenters[i].SwapChain.Target.Texture, BarrierSync.None, BarrierAccess.None, BarrierLayout.Common, force: i == Presenters.Count - 1);
            }
        }
        else
        {
            BarrierManager.Submit(this);
        }

        BarrierManager.CopyCurrentToGlobal(Queue.Type);
    }

    /// <summary>
    /// Function to resolve any queries that are finished.
    /// </summary>
    private void ResolveCompletedQueries()
    {
        if (_endedQueries.Count == 0)
        {
            return;
        }

        foreach (KeyValuePair<GorgonQuery, List<int>> querySlots in _endedQueries)
        {
            List<int> indices = querySlots.Value;
            GorgonQuery query = querySlots.Key;

            uint recordSize = (uint)query.ReadResults.SizeInBytes / (uint)query.MaximumRecordCount;
            Span<int> sortedIndices = CollectionsMarshal.AsSpan(indices);
            sortedIndices.Sort();

            int runStart = 0;

            for (int i = 1; i <= sortedIndices.Length; ++i)
            {
                Queue.QueryTracker.AddResolvedQueryIndex(query, sortedIndices[i - 1]);

                // If there's no gap in the indices and we're not at the end of the list, continue,
                // otherwise we'll resolve the query range.
                if ((i != sortedIndices.Length) && (sortedIndices[i] == sortedIndices[i - 1] + 1))
                {
                    continue;
                }

                D3DGraphicsCommandList.Get()->ResolveQueryData(query.D3DQueryHeap.Get(), (D3D12_QUERY_TYPE)query.QueryType, (uint)sortedIndices[runStart], (uint)(i - runStart), (PID3D12Resource2)query.D3DReadbackBuffer.Get(), (uint)sortedIndices[runStart] * recordSize);
                runStart = i;
            }
        }
    }

    /// <summary>
    /// Function to record a resource used by this command list, so it can be tracked when the list is submitted.
    /// </summary>
    /// <typeparam name="T">The type of COM object to track.</typeparam>
    /// <param name="resource">The resource to track.</param>
    /// <remarks>
    /// <para>
    /// The reference is taken by <see cref="CommitTracking"/>, not here. Taking it here would need a lock and an AddRef (both are locked instructions), and a locked 
    /// instruction flushes the CPU write combining buffers, stalling every upload memory write that follows it in the draw loop.
    /// </para>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void TrackResource<T>(ComPtr<T> resource)
        where T : unmanaged, IUnknown.Interface
    {
        if (resource.IsNull)
        {
            return;
        }

        _trackedResources.Add((nint)resource.Get());
    }

    /// <inheritdoc cref="TrackResource{T}(ComPtr{T})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void TrackResource(GorgonGpuResource resource) => TrackResource(resource.D3DResource);

    /// <summary>
    /// Function to hand the resources recorded by this command list to the queue's resource tracker.
    /// </summary>
    internal void CommitTracking()
    {
        Queue.Tracker.TrackResources(_trackedResources);

        // Submit the queue that will be used for readback items on the list.
        for (int i = 0; i < _readbacks.Count; ++i)
        {
            _readbacks[i].Submit(Queue);
        }

        _trackedResources.Clear();
        _readbacks.Clear();
    }

    /// <summary>
    /// Function to close the list for recording.
    /// </summary>
    internal void Close()
    {
        ResolveCompletedQueries();

        _list.Get()->Close()
            .ThrowIfFailed(GorgonResult.CannotExecute, Resources.GORGFX_ERR_CANNOT_CLOSE_COMMAND_LIST, Name);

        IsRecording = false;
        Array.Clear(_constantWriteData);
    }

    /// <summary>
    /// Function called when a list is pulled from the pool.
    /// </summary>
    /// <param name="newName">The new name for the list.</param>
    /// <param name="allocator">The allocator used by the list.</param>
    internal void ResetState(string newName, CommandAllocator? allocator)
    {
        Name = newName;
        Allocator = allocator;
        Presenters.Clear();
        BarrierManager.Clear();
        _currentIndexBuffer = null;
        _currentPso = null;
        _currentComputePso = null;
        _constantHeap = null;
        _trackedResources.Clear();
        _dirtyRootConstants = 0;

        foreach (List<int> indices in _activeQueries.Values)
        {
            _queryListIndexPool.Enqueue(indices);
            indices.Clear();
        }

        foreach (List<int> indices in _endedQueries.Values)
        {
            _queryListIndexPool.Enqueue(indices);
            indices.Clear();
        }

        _activeQueries.Clear();
        _endedQueries.Clear();
        _readbacks.Clear();
    }

    /// <summary>
    /// Function to check for queries that have not been added to the end query list.
    /// </summary>
    internal void CheckOpenQueries()
    {
        if (_activeQueries.Count == 0)
        {
            return;
        }

        // Force the queries to end so the list can be closed without error (and hiding our error).
        int queryCount = _activeQueries.Count;
        foreach (KeyValuePair<GorgonQuery, List<int>> query in _activeQueries)
        {
            for (int i = 0; i < query.Value.Count; ++i)
            {
                D3DGraphicsCommandList.Get()->EndQuery(query.Key.D3DQueryHeap.Get(), (D3D12_QUERY_TYPE)query.Key.QueryType, (uint)query.Value[i]);
            }
        }

        _activeQueries.Clear();

        throw new GorgonException(GorgonResult.CannotExecute, string.Format(Resources.GORGFX_ERR_QUERIES_STILL_OPEN, queryCount, Name));
    }

    /// <summary>
    /// Function to release any disposable objects or native objects.
    /// </summary>
    internal void Dispose()
    {
        BarrierManager.Clear();
        _resourceCopier.Dispose();

        Graphics.Log.Print($"Destroying {nameof(GorgonCommandList)} '{Name}'...", LoggingLevel.Intermediate);
        Graphics.Log.Print($"Destroying D3D 12 {Queue.Type} '{Name}'", LoggingLevel.Verbose);

        _baseList.Dispose();
        _list.Dispose();
    }

    /// <summary>
    /// Function to resolve a multisampled texture into a single-sample texture.
    /// </summary>
    /// <param name="msaaTexture">The multisampled texture to read the sample data from.</param>
    /// <param name="output">The single-sample texture that will receive the resolved data.</param>
    /// <param name="sourceArrayIndex">[Optional] The array index on the multisampled texture to read from.</param>
    /// <param name="destinationArrayIndex">[Optional] The array index on the output texture to write into.</param>
    /// <param name="destinationMipLevel">[Optional] The mip level on the output texture to write into.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <exception cref="GorgonException">
    /// <para>Thrown if the <paramref name="msaaTexture"/> is not multisampled.</para>
    /// <para>Thrown if the <paramref name="output"/> texture is multisampled.</para>
    /// <para>Thrown if the <paramref name="msaaTexture"/> and <paramref name="output"/> textures do not have the same format.</para>
    /// <para>Thrown if the format of the <paramref name="msaaTexture"/> is not supported for resolving (e.g. if the format is typeless).</para>
    /// <para>Thrown if the <paramref name="output"/> texture is not a 2D texture.</para>
    /// <para>Thrown if the sub resources being resolved do not have the same width and height.</para>
    /// </exception>
    /// <remarks>
    /// <para>
    /// A multisampled texture stores several samples per pixel, and because of this it cannot be filtered when read by a shader. This method averages those samples down into a single value per pixel and 
    /// writes the result into the <paramref name="output"/> texture, which can then be used like any other texture. 
    /// </para>
    /// <para>
    /// Both textures must use the same format, and that format must be resolvable by the video adapter. This can be checked ahead of time with the 
    /// <see cref="GorgonBufferFormatSupport.CanResolveMultisample"/> property for the format.
    /// </para>
    /// <para>
    /// A single sub resource is resolved per call. The <paramref name="sourceArrayIndex"/> parameter selects the array index to read from, and the <paramref name="destinationArrayIndex"/> and 
    /// <paramref name="destinationMipLevel"/> parameters select the sub resource to write into. These values are clipped to the range available on their respective textures, so out of range values will not 
    /// cause an error. The sub resources must have the same width and height because no scaling or filtering is performed during the resolve. The data is always read from the first mip level of the 
    /// <paramref name="msaaTexture"/>, because a multisampled texture only has one mip level.
    /// </para>
    /// </remarks>
    /// <seealso cref="GorgonTexture"/>
    /// <seealso cref="GorgonMultisampleInfo"/>
    /// <seealso cref="GorgonBufferFormatSupport"/>
    public GorgonCommandList ResolveMsaaTexture(GorgonTextureCommon msaaTexture, GorgonTextureCommon output, short sourceArrayIndex = 0, short destinationArrayIndex = 0, short destinationMipLevel = 0)
    {
        if (msaaTexture.MultisampleInfo.Equals(GorgonMultisampleInfo.NoMultisampling))
        {
            throw new GorgonException(GorgonResult.CannotRead, string.Format(Resources.GORGFX_ERR_MSAA_NOT_MULTISAMPLED, msaaTexture.Name));
        }

        if (!output.MultisampleInfo.Equals(GorgonMultisampleInfo.NoMultisampling))
        {
            throw new GorgonException(GorgonResult.CannotWrite, string.Format(Resources.GORGFX_ERR_MSAA_TEXTURE_NOT_SUPPORTED, output.Name));
        }

        if (msaaTexture.Format != output.Format)
        {
            throw new GorgonException(GorgonResult.CannotRead, string.Format(Resources.GORGFX_ERR_MSAA_TEXTURE_FORMATS_NOT_SAME, msaaTexture.Name, msaaTexture.Format, output.Name, output.Format));
        }

        if (!Graphics.FormatSupport[msaaTexture.Format].CanResolveMultisample)
        {
            throw new GorgonException(GorgonResult.CannotRead, string.Format(Resources.GORGFX_ERR_MSAA_TEXTURE_FORMAT_NOT_RESOLVABLE, msaaTexture.Name, msaaTexture.Format));
        }

        if (msaaTexture.FormatInfo.IsTypeless)
        {
            throw new GorgonException(GorgonResult.CannotRead, string.Format(Resources.GORGFX_ERR_FORMAT_INVALID, msaaTexture.Format));
        }

        if (output.Type != TextureType.Texture2D)
        {
            throw new GorgonException(GorgonResult.CannotWrite, string.Format(Resources.GORGFX_ERR_MSAA_DEST_NOT_2D, output.Name));
        }

        int destSubResWidth = output.GetMipWidth(destinationMipLevel);
        int destSubResHeight = output.GetMipHeight(destinationMipLevel);

        if ((msaaTexture.Width != destSubResWidth) || (msaaTexture.Height != destSubResHeight))
        {
            throw new GorgonException(GorgonResult.CannotWrite, string.Format(Resources.GORGFX_MSAA_RESOLVE_SIZE_MISMATCH, msaaTexture.Name, msaaTexture.Width, msaaTexture.Height, output.Name, destSubResWidth, destSubResHeight));
        }

        // The GetSubResourceIndex method clips the input values to their minimums and maximums (minus one).
        // So we don't need to do that here.
        int sourceSubResourceIndex = msaaTexture.GetSubResourceIndex(0, sourceArrayIndex);
        int destSubResourceIndex = output.GetSubResourceIndex(destinationMipLevel, destinationArrayIndex);

        SetBarrier(msaaTexture, BarrierSync.Resolve, BarrierAccess.ResolveSource, BarrierLayout.ResolveSource);
        SetBarrier(output, BarrierSync.Resolve, BarrierAccess.ResolveDestination, BarrierLayout.ResolveDestination, force: true);

        _list.Get()->ResolveSubresource((PID3D12Resource2)output.D3DResource.Get(), (uint)destSubResourceIndex, (PID3D12Resource2)msaaTexture.D3DResource.Get(), (uint)sourceSubResourceIndex, (DXGI_FORMAT)msaaTexture.Format);

        return this;
    }

    /// <summary>
    /// Function to draw primitives using the vertices described by a draw call.
    /// </summary>
    /// <param name="drawCall">The draw call that describes what to draw, and the state used to draw it.</param>
    /// <remarks>
    /// <para type="draw">
    /// The draw uses the pipeline state object, resources and dynamic pipeline values on the <paramref name="drawCall"/>, along with the render targets, depth/stencil, viewports, scissor rectangles and 
    /// constants set on this command list. Gorgon adds the barriers needed for the resources assigned to the draw call (see <see cref="GorgonGraphicsCallCommon.AssignBuffers(ReadOnlySpan{GorgonUsedBuffer})"/> 
    /// and <see cref="GorgonGraphicsCallCommon.AssignTextures(ReadOnlySpan{GorgonUsedTexture})"/>) before the draw.
    /// </para>
    /// <para type="draw">
    /// Gorgon does not bind vertex buffers. The vertex shader reads its vertex data from buffers through their view handles, using the 
    /// <a href="https://learn.microsoft.com/windows/win32/direct3dhlsl/dx-graphics-hlsl-semantics#system-value-semantics" target="_blank">SV_VertexID</a> and 
    /// <a href="https://learn.microsoft.com/windows/win32/direct3dhlsl/dx-graphics-hlsl-semantics#system-value-semantics" target="_blank">SV_InstanceID</a> system values to find the data for the vertex and 
    /// instance being processed.
    /// </para>
    /// <para>
    /// This draws <see cref="GorgonDrawCall.VertexCount"/> vertices for each of the <see cref="GorgonDrawCallCommon.InstanceCount"/> instances. The 
    /// <a href="https://learn.microsoft.com/windows/win32/direct3dhlsl/dx-graphics-hlsl-semantics#system-value-semantics" target="_blank">SV_VertexID</a> and 
    /// <a href="https://learn.microsoft.com/windows/win32/direct3dhlsl/dx-graphics-hlsl-semantics#system-value-semantics" target="_blank">SV_InstanceID</a> values in the vertex shader start at 0, and do not 
    /// include the <see cref="GorgonDrawCall.StartVertex"/> or the <see cref="GorgonDrawCallCommon.StartInstance"/>. A vertex shader that needs those values reads them through the 
    /// <a href="https://microsoft.github.io/hlsl-specs/proposals/0015-extended-command-info/" target="_blank">SV_StartVertexLocation</a> and 
    /// <a href="https://microsoft.github.io/hlsl-specs/proposals/0015-extended-command-info/" target="_blank">SV_StartInstanceLocation</a> system values (shader model 6.8, see 
    /// <see cref="GorgonVideoAdapterInfo.SupportsExtendedCommandInfo"/>), or receives them through a constant. Negative start values are treated as 0.
    /// </para>
    /// <para>
    /// If the vertex count or the instance count is less than 1, nothing is drawn, and a warning is written to the log.
    /// </para>
    /// </remarks>
    /// <seealso cref="GorgonDrawCall"/>
    /// <seealso cref="Draw(GorgonIndexedDrawCall)"/>
    public void Draw(GorgonDrawCall drawCall)
    {
        if (!ValidateDrawCall(drawCall))
        {
            return;
        }

        if (drawCall.VertexCount < 1)
        {
            Graphics.Log.PrintWarning($"The draw call requires at least 1 vertex in its vertex count. The number of vertices are {drawCall.VertexCount}. Nothing will be drawn.", LoggingLevel.Simple);
            return;
        }

        // Apply pending barrier calls.
        ApplyBufferBarriers(drawCall.UsedBuffers);
        ApplyTextureBarriers(drawCall.UsedTextures);
        ApplyConstantWrites(false);
        ApplyRenderTargets();
        ApplyPso(drawCall.Pso);
        ApplyViewSetup();

        BarrierManager.Submit(this);

        _list.Get()->DrawInstanced((uint)drawCall.VertexCount, (uint)drawCall.InstanceCount, (uint)drawCall.StartVertex.Max(0), (uint)drawCall.StartInstance.Max(0));
    }

    /// <summary>
    /// Function to draw primitives using the indices described by an indexed draw call.
    /// </summary>
    /// <param name="drawCall">The indexed draw call that describes what to draw, and the state used to draw it.</param>
    /// <remarks>
    /// <inheritdoc cref="Draw(GorgonDrawCall)" path="/remarks/para[@type='draw']"/>
    /// <para>
    /// This draws <see cref="GorgonIndexedDrawCall.IndexCount"/> indices from the <see cref="GorgonIndexedDrawCall.IndexBuffer"/>, starting at the <see cref="GorgonIndexedDrawCall.StartIndex"/>, for each of 
    /// the <see cref="GorgonDrawCallCommon.InstanceCount"/> instances. The 
    /// <a href="https://learn.microsoft.com/windows/win32/direct3dhlsl/dx-graphics-hlsl-semantics#system-value-semantics" target="_blank">SV_VertexID</a> value in the vertex shader is the index read from the 
    /// index buffer, and does not include the <see cref="GorgonIndexedDrawCall.BaseVertex"/>. The 
    /// <a href="https://learn.microsoft.com/windows/win32/direct3dhlsl/dx-graphics-hlsl-semantics#system-value-semantics" target="_blank">SV_InstanceID</a> value starts at 0, and does not include the 
    /// <see cref="GorgonDrawCallCommon.StartInstance"/>. A vertex shader that needs the base vertex or the start instance reads them through the 
    /// <a href="https://microsoft.github.io/hlsl-specs/proposals/0015-extended-command-info/" target="_blank">SV_StartVertexLocation</a> and 
    /// <a href="https://microsoft.github.io/hlsl-specs/proposals/0015-extended-command-info/" target="_blank">SV_StartInstanceLocation</a> system values (shader model 6.8, see 
    /// <see cref="GorgonVideoAdapterInfo.SupportsExtendedCommandInfo"/>), or receives them through a constant. Negative start index and start instance values are treated as 0.
    /// </para>
    /// <para>
    /// If the index count or the instance count is less than 1, nothing is drawn, and a warning is written to the log.
    /// </para>
    /// </remarks>
    /// <seealso cref="GorgonIndexedDrawCall"/>
    /// <seealso cref="Draw(GorgonDrawCall)"/>
    public void Draw(GorgonIndexedDrawCall drawCall)
    {
        if (!ValidateDrawCall(drawCall))
        {
            return;
        }

        if (drawCall.IndexBuffer is null)
        {
            throw new ArgumentException(Resources.GORGFX_ERR_DRAW_INDEXED_NEEDS_INDEXBUFFER, nameof(drawCall));
        }

        if (drawCall.IndexCount < 1)
        {
            Graphics.Log.PrintWarning($"The draw indexed call requires at least 1 index in its index count. The number of indices are {drawCall.IndexCount}. Nothing will be drawn.", LoggingLevel.Simple);
            return;
        }

        // Apply pending barrier calls.
        ApplyBufferBarriers(drawCall.UsedBuffers);
        ApplyTextureBarriers(drawCall.UsedTextures);
        ApplyIndexBuffer(drawCall.IndexBuffer);
        ApplyConstantWrites(false);
        ApplyRenderTargets();
        ApplyPso(drawCall.Pso);
        ApplyViewSetup();

        BarrierManager.Submit(this);

        _list.Get()->DrawIndexedInstanced((uint)drawCall.IndexCount, (uint)drawCall.InstanceCount, (uint)drawCall.StartIndex.Max(0), drawCall.BaseVertex, (uint)drawCall.StartInstance.Max(0));
    }

    /// <summary>
    /// Function to execute the commands in an execute call.
    /// </summary>
    /// <param name="executeCall">The execute call containing the commands, and the state used to execute them.</param>
    /// <exception cref="ObjectDisposedException">Thrown if the <see cref="GorgonExecuteCallCommon.Commands"/> buffer is disposed.</exception>
    /// <exception cref="ArgumentException"><para>
    /// Thrown if the range of commands set by the <see cref="GorgonExecuteCallCommon.CommandExecutionStartIndex"/> and <see cref="GorgonExecuteCallCommon.CommandExecutionCount"/> is outside of the commands in 
    /// the <see cref="GorgonExecuteCallCommon.Commands"/> buffer.
    /// </para>
    /// <para>
    /// Thrown if the <see cref="GorgonExecuteCallCommon.Usage"/> is <see cref="ExecuteUsage.GpuRendering"/>, and the <see cref="GorgonExecuteCallCommon.CounterIndex"/> is outside of the counters in the 
    /// <see cref="GorgonExecuteCallCommon.Commands"/> buffer.
    /// </para>
    /// </exception>
    /// <remarks>
    /// <para type="execute">
    /// This runs the <see cref="GorgonExecuteCallCommon.CommandExecutionCount"/> commands in the <see cref="GorgonExecuteCallCommon.Commands"/> buffer, starting at the 
    /// <see cref="GorgonExecuteCallCommon.CommandExecutionStartIndex"/>. When the <see cref="GorgonExecuteCallCommon.Usage"/> is <see cref="ExecuteUsage.GpuRendering"/>, the number of commands run is the 
    /// lesser of the <see cref="GorgonExecuteCallCommon.CommandExecutionCount"/>, and the value of the counter selected by the <see cref="GorgonExecuteCallCommon.CounterIndex"/>.
    /// </para>
    /// <para type="execute">
    /// Like a draw call, every command uses the state on the execute call, along with the render targets, viewports, scissor rectangles and constants set on this command list.
    /// </para>
    /// <para>
    /// Every command in the buffer must contain its execute constants, followed by all of the draw arguments. See <see cref="GorgonExecuteCall"/> for the layout of a command, and examples of writing 
    /// commands on the CPU and on the GPU.
    /// </para>
    /// <para type="execute">
    /// <note type="important">
    /// <para>
    /// Once the call is executed, the execute constants set by its commands are reset to 0. Draws recorded after the call that read those constants will receive 0.
    /// </para>
    /// </note>
    /// </para>
    /// </remarks>
    /// <seealso cref="GorgonExecuteCall"/>
    /// <seealso cref="GorgonExecuteBuffer"/>
    public void Execute(GorgonExecuteCall executeCall)
    {
        ValidateExecuteCall(executeCall);

        ID3D12Resource* countBuffer = null;
        ulong countOffset = 0;

        if (executeCall.Usage == ExecuteUsage.GpuRendering)
        {
            countBuffer = (PID3D12Resource2)executeCall.Commands.D3DResource.Get();
            countOffset = executeCall.Commands.CountersOffset + ((ulong)executeCall.CounterIndex * sizeof(uint));
        }

        SetBarrier(executeCall.Commands, BarrierSync.ExecuteIndirect, BarrierAccess.IndirectArgument);

        // Apply pending barrier calls.
        ApplyBufferBarriers(executeCall.UsedBuffers);
        ApplyTextureBarriers(executeCall.UsedTextures);
        ApplyConstantWrites(false);
        ApplyRenderTargets();
        ApplyPso(executeCall.Pso);
        ApplyViewSetup();

        BarrierManager.Submit(this);

        _list.Get()->ExecuteIndirect(executeCall.D3DCommandSignature.Get(), (uint)executeCall.CommandExecutionCount, (PID3D12Resource2)executeCall.Commands.D3DResource.Get(),
                                    ((ulong)executeCall.CommandExecutionStartIndex * (uint)executeCall.CommandSizeInBytes) + executeCall.Commands.ResourceOffset,
                                    countBuffer, countOffset);
    }

    /// <summary>
    /// Function to execute the commands in an indexed execute call.
    /// </summary>
    /// <param name="executeCall">The indexed execute call containing the commands, and the state used to execute them.</param>
    /// <inheritdoc cref="Execute(GorgonExecuteCall)" path="/exception"/>
    /// <remarks>
    /// <inheritdoc cref="Execute(GorgonExecuteCall)" path="/remarks/para[@type='execute']"/>
    /// <para>
    /// Every command in the buffer must contain its execute constants, followed by all of the indexed draw arguments. See <see cref="GorgonIndexedExecuteCall"/> for the layout of a command, and 
    /// <see cref="GorgonExecuteCall"/> for examples of writing commands on the CPU and on the GPU. Every command reads its indices from the <see cref="GorgonIndexedExecuteCall.IndexBuffer"/>.
    /// </para>
    /// </remarks>
    /// <seealso cref="GorgonIndexedExecuteCall"/>
    /// <seealso cref="GorgonExecuteBuffer"/>
    public void Execute(GorgonIndexedExecuteCall executeCall)
    {
        ValidateExecuteCall(executeCall);

        if (executeCall.IndexBuffer is null)
        {
            throw new ArgumentException(Resources.GORGFX_ERR_DRAW_INDEXED_NEEDS_INDEXBUFFER, nameof(executeCall));
        }

        ID3D12Resource* countBuffer = null;
        ulong countOffset = 0;

        if (executeCall.Usage == ExecuteUsage.GpuRendering)
        {
            countBuffer = (PID3D12Resource2)executeCall.Commands.D3DResource.Get();
            countOffset = executeCall.Commands.CountersOffset + ((ulong)executeCall.CounterIndex * sizeof(uint));
        }

        SetBarrier(executeCall.Commands, BarrierSync.ExecuteIndirect, BarrierAccess.IndirectArgument);

        // Apply pending barrier calls.
        ApplyBufferBarriers(executeCall.UsedBuffers);
        ApplyTextureBarriers(executeCall.UsedTextures);
        ApplyIndexBuffer(executeCall.IndexBuffer);
        ApplyConstantWrites(false);
        ApplyRenderTargets();
        ApplyPso(executeCall.Pso);
        ApplyViewSetup();

        BarrierManager.Submit(this);

        _list.Get()->ExecuteIndirect(executeCall.D3DCommandSignature.Get(), (uint)executeCall.CommandExecutionCount, (PID3D12Resource2)executeCall.Commands.D3DResource.Get(),
                                    ((ulong)executeCall.CommandExecutionStartIndex * (uint)executeCall.CommandSizeInBytes) + executeCall.Commands.ResourceOffset,
                                    countBuffer, countOffset);
    }

    /// <summary>
    /// Function to execute the dispatch commands in a compute execute call.
    /// </summary>
    /// <param name="executeCall">The execute call containing the commands, and the state used to execute them.</param>
    /// <exception cref="ObjectDisposedException">Thrown if the <see cref="GorgonComputeExecuteCall.Commands"/> buffer is disposed.</exception>
    /// <exception cref="ArgumentException"><para>
    /// Thrown if the range of commands set by the <see cref="GorgonComputeExecuteCall.CommandExecutionStartIndex"/> and <see cref="GorgonComputeExecuteCall.CommandExecutionCount"/> is outside of the commands 
    /// in the <see cref="GorgonComputeExecuteCall.Commands"/> buffer.
    /// </para>
    /// <para>
    /// Thrown if the <see cref="GorgonComputeExecuteCall.Usage"/> is <see cref="ExecuteUsage.GpuRendering"/>, and the <see cref="GorgonComputeExecuteCall.CounterIndex"/> is outside of the counters in the 
    /// <see cref="GorgonComputeExecuteCall.Commands"/> buffer.
    /// </para>
    /// </exception>
    /// <remarks>
    /// <para type="execute">
    /// This runs the <see cref="GorgonComputeExecuteCall.CommandExecutionCount"/> commands in the <see cref="GorgonComputeExecuteCall.Commands"/> buffer, starting at the 
    /// <see cref="GorgonComputeExecuteCall.CommandExecutionStartIndex"/>. When the <see cref="GorgonComputeExecuteCall.Usage"/> is <see cref="ExecuteUsage.GpuRendering"/>, the number of commands run is the 
    /// lesser of the <see cref="GorgonComputeExecuteCall.CommandExecutionCount"/>, and the value of the counter selected by the <see cref="GorgonComputeExecuteCall.CounterIndex"/>.
    /// </para>
    /// <para type="execute">
    /// Like a dispatch call, every command uses the state on the execute call, along with the constants set on this command list. Every command in the buffer must contain its execute constants, followed by 
    /// the three thread group counts. See <see cref="GorgonComputeExecuteCall"/> for the layout of a command.
    /// </para>
    /// <para type="execute">
    /// <note type="important">
    /// <para>
    /// Once the call is executed, the execute constants set by its commands are reset to 0. Dispatches recorded after the call that read those constants will receive 0.
    /// </para>
    /// </note>
    /// </para>
    /// <para>
    /// On a graphics command list, the commands run on the graphics queue, in order with the other commands recorded on the command list. To run compute work on its own queue, use a 
    /// <see cref="GorgonComputeCommandList"/> from the <see cref="GorgonComputeEngine"/> instead.
    /// </para>
    /// </remarks>
    /// <seealso cref="GorgonComputeExecuteCall"/>
    /// <seealso cref="GorgonExecuteBuffer"/>
    public void Execute(GorgonComputeExecuteCall executeCall)
    {
        ValidateExecuteCall(executeCall);

        ID3D12Resource* countBuffer = null;
        ulong countOffset = 0;

        if (executeCall.Usage == ExecuteUsage.GpuRendering)
        {
            countBuffer = (PID3D12Resource2)executeCall.Commands.D3DResource.Get();
            countOffset = executeCall.Commands.CountersOffset + ((ulong)executeCall.CounterIndex * sizeof(uint));
        }

        SetBarrier(executeCall.Commands, BarrierSync.ExecuteIndirect, BarrierAccess.IndirectArgument);

        // Apply pending barrier calls.
        ApplyBufferBarriers(executeCall.UsedBuffers);
        ApplyTextureBarriers(executeCall.UsedTextures);
        ApplyConstantWrites(true);
        ApplyComputePso(executeCall.Pso);

        BarrierManager.Submit(this);

        _list.Get()->ExecuteIndirect(executeCall.D3DCommandSignature.Get(), (uint)executeCall.CommandExecutionCount, (PID3D12Resource2)executeCall.Commands.D3DResource.Get(),
                                    ((ulong)executeCall.CommandExecutionStartIndex * (uint)executeCall.CommandSizeInBytes) + executeCall.Commands.ResourceOffset,
                                    countBuffer, countOffset);
    }

    /// <summary>
    /// Function to add a swap chain to present when this command list is submitted.
    /// </summary>
    /// <param name="swapChain">The swap chain to present.</param>
    /// <param name="interval">[Optional] The number of vertical blank periods to wait for before presenting.</param>
    /// <returns>The command list as a fluent interface.</returns>
    /// <remarks>
    /// <para>
    /// When the command list is submitted with <see cref="GorgonGraphics.Submit(GorgonCommandList)"/>, each swap chain added with this method is presented, which shows the image rendered into its back buffer 
    /// on the display.
    /// </para>
    /// <para>
    /// The <paramref name="interval"/> synchronizes the presentation with the vertical blank of the display. A value of 0 presents immediately (when the swap chain is windowed and the video adapter supports 
    /// it, tearing is allowed), and a value of 1 to 4 waits for at least that many vertical blank periods. Values outside of 0 to 4 are clipped to that range.
    /// </para>
    /// <para>
    /// Adding a swap chain that has already been added to this command list only changes its <paramref name="interval"/>.
    /// </para>
    /// </remarks>
    /// <seealso cref="GorgonSwapChain"/>
    public GorgonCommandList AddPresenter(GorgonSwapChain swapChain, int interval = 0)
    {
        interval = interval.Max(0).Min(4);

        for (int i = 0; i < Presenters.Count; ++i)
        {
            if (Presenters[i].SwapChain == swapChain)
            {
                // We don't need to track again because if this item is already in the list, then 
                // it's already being tracked.
                if (interval == Presenters[i].PresentInterval)
                {
                    return this;
                }

                Presenters[i] = (swapChain, interval);
                return this;
            }
        }

        Presenters.Add((swapChain, interval));
        TrackResource(swapChain.DXGISwapChain);
        TrackResource(swapChain.Target.Texture.D3DResource);

        return this;
    }

    /// <summary>
    /// Function to clear the back buffer of a swap chain with a specified color.
    /// </summary>
    /// <param name="swapChain">The swap chain to clear.</param>
    /// <param name="color">The color to fill the swap chain back buffer with.</param>
    /// <param name="clearRects">[Optional] Defines a list of regions to clear on the back buffer.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <remarks>
    /// <para>
    /// This clears the render target view returned by the <see cref="GorgonSwapChain.Target"/> property of the <paramref name="swapChain"/>.
    /// </para>
    /// <inheritdoc cref="ClearReadWriteView(GorgonTextureRwView, Vector128{int}, IReadOnlyList{GorgonRectangle}?)" path="/remarks/para[@type='texture_rects']"/>
    /// <para>
    /// The rectangles are in pixels of the back buffer.
    /// </para>
    /// </remarks>
    /// <seealso cref="GorgonSwapChain"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList ClearRenderTarget(GorgonSwapChain swapChain, GorgonColor color, IReadOnlyList<GorgonRectangle>? clearRects = null)
    {
        TrackResource(swapChain.DXGISwapChain);
        ClearRenderTarget(swapChain.Target, color, clearRects);
        return this;
    }

    /// <summary>
    /// Function to clear a render target view with a specified color.
    /// </summary>
    /// <param name="renderTarget">The render target view to clear.</param>
    /// <param name="color">The color to fill the render target with.</param>
    /// <param name="clearRects">[Optional] Defines a list of regions to clear on the render target.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <remarks>
    /// <para>
    /// Only the mip level and array indices covered by the <paramref name="renderTarget"/> view are cleared. The <paramref name="color"/> is converted to the format of the view.
    /// </para>
    /// <inheritdoc cref="ClearReadWriteView(GorgonTextureRwView, Vector128{int}, IReadOnlyList{GorgonRectangle}?)" path="/remarks/para[@type='texture_rects']"/>
    /// <inheritdoc cref="ClearReadWriteView(GorgonTextureRwView, Vector128{int}, IReadOnlyList{GorgonRectangle}?)" path="/remarks/para[@type='rect_coordinates']"/>
    /// </remarks>
    /// <seealso cref="GorgonRenderTargetView"/>
    public GorgonCommandList ClearRenderTarget(GorgonRenderTargetView renderTarget, GorgonColor color, IReadOnlyList<GorgonRectangle>? clearRects = null)
    {
        GorgonSubResourceRange range = new(renderTarget.MipLevel, 1, renderTarget.ArrayIndex, renderTarget.ArrayCount, renderTarget.PlaneIndex, 1);

        SetBarrier(renderTarget.Texture, BarrierSync.RenderTarget, BarrierAccess.RenderTarget, BarrierLayout.RenderTarget, range, force: true);

        clearRects ??= [];

        float* r = &color.Red;
        TrackResource(renderTarget.Texture);

        if (clearRects.Count == 0)
        {
            _list.Get()->ClearRenderTargetView(renderTarget.GetCpuHandle(), r, 0, null);

            return this;
        }

        RECT* rects = stackalloc RECT[clearRects.Count];

        for (int i = 0; i < clearRects.Count; ++i)
        {
            GorgonRectangle rect = clearRects[i];
            rects[i] = new RECT(rect.Left, rect.Top, rect.Right, rect.Bottom);
        }
        _list.Get()->ClearRenderTargetView(renderTarget.GetCpuHandle(), r, (uint)clearRects.Count, rects);

        return this;
    }

    /// <summary>
    /// Function to clear the depth and stencil values of a depth/stencil view.
    /// </summary>
    /// <param name="depthStencil">The depth/stencil view to clear.</param>
    /// <param name="depthValue">The depth value to write.</param>
    /// <param name="stencilValue">The stencil value to write.</param>
    /// <param name="clearRects">[Optional] Defines a list of regions to clear on the depth/stencil view.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <remarks>
    /// <para type="ds_range">
    /// Only the mip level and array indices covered by the <paramref name="depthStencil"/> view are cleared.
    /// </para>
    /// <para type="depth_range">
    /// The depth value is clamped to the range of 0 to 1.
    /// </para>
    /// <para>
    /// If the format of the view does not have a stencil component, only the depth values are cleared, and the <paramref name="stencilValue"/> is ignored.
    /// </para>
    /// <inheritdoc cref="ClearReadWriteView(GorgonTextureRwView, Vector128{int}, IReadOnlyList{GorgonRectangle}?)" path="/remarks/para[@type='texture_rects']"/>
    /// <inheritdoc cref="ClearReadWriteView(GorgonTextureRwView, Vector128{int}, IReadOnlyList{GorgonRectangle}?)" path="/remarks/para[@type='rect_coordinates']"/>
    /// </remarks>
    /// <seealso cref="GorgonDepthStencilView"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList ClearDepthStencil(GorgonDepthStencilView depthStencil, float depthValue, byte stencilValue, IReadOnlyList<GorgonRectangle>? clearRects = null) =>
        ClearDepthStencil(depthStencil, depthValue, stencilValue, clearRects, D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_DEPTH | D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_STENCIL);

    /// <summary>
    /// Function to clear the depth values of a depth/stencil view, without changing the stencil values.
    /// </summary>
    /// <param name="depthStencil"><inheritdoc cref="ClearDepthStencil(GorgonDepthStencilView, float, byte, IReadOnlyList{GorgonRectangle}?)" path="/param[@name='depthStencil']"/></param>
    /// <param name="depthValue"><inheritdoc cref="ClearDepthStencil(GorgonDepthStencilView, float, byte, IReadOnlyList{GorgonRectangle}?)" path="/param[@name='depthValue']"/></param>
    /// <param name="clearRects"><inheritdoc cref="ClearDepthStencil(GorgonDepthStencilView, float, byte, IReadOnlyList{GorgonRectangle}?)" path="/param[@name='clearRects']"/></param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <remarks>
    /// <inheritdoc cref="ClearDepthStencil(GorgonDepthStencilView, float, byte, IReadOnlyList{GorgonRectangle}?)" path="/remarks/para[@type='ds_range']"/>
    /// <inheritdoc cref="ClearDepthStencil(GorgonDepthStencilView, float, byte, IReadOnlyList{GorgonRectangle}?)" path="/remarks/para[@type='depth_range']"/>
    /// <inheritdoc cref="ClearReadWriteView(GorgonTextureRwView, Vector128{int}, IReadOnlyList{GorgonRectangle}?)" path="/remarks/para[@type='texture_rects']"/>
    /// <inheritdoc cref="ClearReadWriteView(GorgonTextureRwView, Vector128{int}, IReadOnlyList{GorgonRectangle}?)" path="/remarks/para[@type='rect_coordinates']"/>
    /// </remarks>
    /// <seealso cref="GorgonDepthStencilView"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList ClearDepth(GorgonDepthStencilView depthStencil, float depthValue, IReadOnlyList<GorgonRectangle>? clearRects = null) =>
        ClearDepthStencil(depthStencil, depthValue, 0, clearRects, D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_DEPTH);

    /// <summary>
    /// Function to clear the stencil values of a depth/stencil view, without changing the depth values.
    /// </summary>
    /// <param name="depthStencil"><inheritdoc cref="ClearDepthStencil(GorgonDepthStencilView, float, byte, IReadOnlyList{GorgonRectangle}?)" path="/param[@name='depthStencil']"/></param>
    /// <param name="stencilValue"><inheritdoc cref="ClearDepthStencil(GorgonDepthStencilView, float, byte, IReadOnlyList{GorgonRectangle}?)" path="/param[@name='stencilValue']"/></param>
    /// <param name="clearRects"><inheritdoc cref="ClearDepthStencil(GorgonDepthStencilView, float, byte, IReadOnlyList{GorgonRectangle}?)" path="/param[@name='clearRects']"/></param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <remarks>
    /// <inheritdoc cref="ClearDepthStencil(GorgonDepthStencilView, float, byte, IReadOnlyList{GorgonRectangle}?)" path="/remarks/para[@type='ds_range']"/>
    /// <para>
    /// If the format of the view does not have a stencil component, nothing is cleared.
    /// </para>
    /// <inheritdoc cref="ClearReadWriteView(GorgonTextureRwView, Vector128{int}, IReadOnlyList{GorgonRectangle}?)" path="/remarks/para[@type='texture_rects']"/>
    /// <inheritdoc cref="ClearReadWriteView(GorgonTextureRwView, Vector128{int}, IReadOnlyList{GorgonRectangle}?)" path="/remarks/para[@type='rect_coordinates']"/>
    /// </remarks>
    /// <seealso cref="GorgonDepthStencilView"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList ClearStencil(GorgonDepthStencilView depthStencil, byte stencilValue, IReadOnlyList<GorgonRectangle>? clearRects = null) =>
        ClearDepthStencil(depthStencil, 1.0f, stencilValue, clearRects, D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_STENCIL);

    /// <summary>
    /// Function to clear a raw buffer read/write view with the specified integer values.
    /// </summary>
    /// <param name="view">The raw buffer read/write view to clear.</param>
    /// <param name="values">The values to fill the view with, one per component of the view format.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <remarks>
    /// <para type="buffer_clear">
    /// The integer values are written as their 32-bit patterns, so negative values are stored as their unsigned (two's complement) equivalents.
    /// </para>
    /// <para type="raw_float">
    /// Raw views can only be cleared with integer values. To fill a raw view with a floating point value, pass its bit pattern (e.g. <see cref="BitConverter.SingleToInt32Bits(float)"/>).
    /// </para>
    /// <para type="structured">
    /// Structured read/write views (<see cref="GorgonStructuredBufferRwView"/>) cannot be cleared. To clear a structured buffer, clear a <see cref="GorgonRawBufferRwView"/> or 
    /// <see cref="GorgonTypedBufferRwView"/> of the same buffer.
    /// </para>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList ClearReadWriteView(GorgonRawBufferRwView view, Vector128<int> values) => ClearBufferReadWriteView(view, values);

    /// <summary>
    /// Function to clear a typed buffer read/write view with the specified integer values.
    /// </summary>
    /// <param name="view">The typed buffer read/write view to clear.</param>
    /// <param name="values"><inheritdoc cref="ClearReadWriteView(GorgonRawBufferRwView, Vector128{int})" path="/param[@name='values']"/></param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <inheritdoc cref="ClearReadWriteView(GorgonRawBufferRwView, Vector128{int})" path="/remarks"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList ClearReadWriteView(GorgonTypedBufferRwView view, Vector128<int> values) => ClearBufferReadWriteView(view, values);

    /// <summary>
    /// Function to clear a typed buffer read/write view with the specified floating point values.
    /// </summary>
    /// <param name="view"><inheritdoc cref="ClearReadWriteView(GorgonTypedBufferRwView, Vector128{int})" path="/param[@name='view']"/></param>
    /// <param name="values"><inheritdoc cref="ClearReadWriteView(GorgonRawBufferRwView, Vector128{int})" path="/param[@name='values']"/></param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <remarks>
    /// <para type="float_conversion">
    /// The values are converted to the format of the view. For integer formats, the values are converted to whole numbers (e.g. 1.5 is stored as 1). Use the integer overload to write exact bit patterns.
    /// </para>
    /// <inheritdoc cref="ClearReadWriteView(GorgonRawBufferRwView, Vector128{int})" path="/remarks/para[@type='structured']"/>
    /// </remarks>
    public GorgonCommandList ClearReadWriteView(GorgonTypedBufferRwView view, Vector4 values)
    {
        SetBarrier(view.Buffer, BarrierSync.ClearReadWriteView, BarrierAccess.ReadWrite, force: true);

        TrackResource(view.Buffer);

        D3D12_GPU_DESCRIPTOR_HANDLE gpuHandle = Graphics.Descriptors.GpuViewDescriptors.D3DGpuHandle;
        gpuHandle.Offset(view.GetViewHandle(), Graphics.Descriptors.GpuViewDescriptors.DescriptorSize);

        _list.Get()->ClearUnorderedAccessViewFloat(gpuHandle, view.CpuAllocation.CpuHandle, (PID3D12Resource2)view.Buffer.D3DResource.Get(), (float*)&values, 0, null);

        return this;
    }

    /// <summary>
    /// Function to clear a texture read/write view with the specified integer values.
    /// </summary>
    /// <param name="view">The texture read/write view to clear.</param>
    /// <param name="values"><inheritdoc cref="ClearReadWriteView(GorgonRawBufferRwView, Vector128{int})" path="/param[@name='values']"/></param>
    /// <param name="clearRects">[Optional] Defines a list of regions to clear on the texture.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <remarks>
    /// <inheritdoc cref="ClearReadWriteView(GorgonRawBufferRwView, Vector128{int})" path="/remarks/para[@type='buffer_clear']"/>
    /// <para type="texture_rects">
    /// If the <paramref name="clearRects"/> parameter is <b>null</b>, or empty, then the entire view is cleared.
    /// </para>
    /// <para type="rect_coordinates">
    /// The rectangles are in pixels of the mip level being viewed. When the view covers more than one array index, the rectangles are cleared on every array index in the view.
    /// </para>
    /// </remarks>
    public GorgonCommandList ClearReadWriteView(GorgonTextureRwView view, Vector128<int> values, IReadOnlyList<GorgonRectangle>? clearRects = null)
    {
        GorgonSubResourceRange range = new(view.MipLevel, 1, view.ArrayIndex, view.ArrayCount, view.PlaneIndex, 1);

        SetBarrier(view.Texture, BarrierSync.ClearReadWriteView, BarrierAccess.ReadWrite, BarrierLayout.ReadWrite, range, force: true);

        clearRects ??= [];

        TrackResource(view.Texture);

        D3D12_GPU_DESCRIPTOR_HANDLE gpuHandle = Graphics.Descriptors.GpuViewDescriptors.D3DGpuHandle;
        gpuHandle.Offset(view.GetViewHandle(), Graphics.Descriptors.GpuViewDescriptors.DescriptorSize);

        if (clearRects.Count == 0)
        {
            _list.Get()->ClearUnorderedAccessViewUint(gpuHandle, view.CpuAllocation.CpuHandle, (PID3D12Resource2)view.Texture.D3DResource.Get(), (uint*)(&values), 0, null);
            return this;
        }

        RECT* rects = stackalloc RECT[clearRects.Count];

        for (int i = 0; i < clearRects.Count; ++i)
        {
            GorgonRectangle rect = clearRects[i];
            rects[i] = new RECT(rect.Left, rect.Top, rect.Right, rect.Bottom);
        }
        _list.Get()->ClearUnorderedAccessViewUint(gpuHandle, view.CpuAllocation.CpuHandle, (PID3D12Resource2)view.Texture.D3DResource.Get(), (uint*)(&values), (uint)clearRects.Count, rects);

        return this;
    }

    /// <summary>
    /// Function to clear a texture read/write view with the specified floating point values.
    /// </summary>
    /// <param name="view"><inheritdoc cref="ClearReadWriteView(GorgonTextureRwView, Vector128{int}, IReadOnlyList{GorgonRectangle}?)" path="/param[@name='view']"/></param>
    /// <param name="values"><inheritdoc cref="ClearReadWriteView(GorgonRawBufferRwView, Vector128{int})" path="/param[@name='values']"/></param>
    /// <param name="clearRects"><inheritdoc cref="ClearReadWriteView(GorgonTextureRwView, Vector128{int}, IReadOnlyList{GorgonRectangle}?)" path="/param[@name='clearRects']"/></param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <remarks>
    /// <inheritdoc cref="ClearReadWriteView(GorgonTypedBufferRwView, Vector4)" path="/remarks/para[@type='float_conversion']"/>
    /// <inheritdoc cref="ClearReadWriteView(GorgonTextureRwView, Vector128{int}, IReadOnlyList{GorgonRectangle}?)" path="/remarks/para[@type='texture_rects']"/>
    /// <inheritdoc cref="ClearReadWriteView(GorgonTextureRwView, Vector128{int}, IReadOnlyList{GorgonRectangle}?)" path="/remarks/para[@type='rect_coordinates']"/>
    /// </remarks>
    public GorgonCommandList ClearReadWriteView(GorgonTextureRwView view, Vector4 values, IReadOnlyList<GorgonRectangle>? clearRects = null)
    {
        GorgonSubResourceRange range = new(view.MipLevel, 1, view.ArrayIndex, view.ArrayCount, view.PlaneIndex, 1);

        SetBarrier(view.Texture, BarrierSync.ClearReadWriteView, BarrierAccess.ReadWrite, BarrierLayout.ReadWrite, range, force: true);

        clearRects ??= [];

        TrackResource(view.Texture);

        D3D12_GPU_DESCRIPTOR_HANDLE gpuHandle = Graphics.Descriptors.GpuViewDescriptors.D3DGpuHandle;
        gpuHandle.Offset(view.GetViewHandle(), Graphics.Descriptors.GpuViewDescriptors.DescriptorSize);

        if (clearRects.Count == 0)
        {
            _list.Get()->ClearUnorderedAccessViewFloat(gpuHandle, view.CpuAllocation.CpuHandle, (PID3D12Resource2)view.Texture.D3DResource.Get(), (float*)(&values), 0, null);
            return this;
        }

        RECT* rects = stackalloc RECT[clearRects.Count];

        for (int i = 0; i < clearRects.Count; ++i)
        {
            GorgonRectangle rect = clearRects[i];
            rects[i] = new RECT(rect.Left, rect.Top, rect.Right, rect.Bottom);
        }
        _list.Get()->ClearUnorderedAccessViewFloat(gpuHandle, view.CpuAllocation.CpuHandle, (PID3D12Resource2)view.Texture.D3DResource.Get(), (float*)(&values), (uint)clearRects.Count, rects);

        return this;
    }

    /// <inheritdoc/>
    public GorgonCommandList Reset(ReadOnlySpan<IGorgonTextureView<GorgonTextureCommon>> textures)
    {
        if (textures.Length == 0)
        {
            return this;
        }

        for (int i = 0; i < textures.Length; ++i)
        {
            GorgonTextureCommon texture = textures[i].Texture;
            TrackResource(texture);
            SetBarrier(texture, BarrierSync.None, BarrierAccess.None, BarrierLayout.Common);
        }

        return this;
    }

    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyValue{Tv}(in Tv, GorgonGpuBufferCommon, long)" path="/summary"/>
    /// <typeparam name="T"><inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyValue{Tv}(in Tv, GorgonGpuBufferCommon, long)" path="/typeparam[@name='Tv']"/></typeparam>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyValue{Tv}(in Tv, GorgonGpuBufferCommon, long)" path="/param"/>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyValue{Tv}(in Tv, GorgonGpuBufferCommon, long)" path="/exception"/>
    /// <remarks>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyValue{Tv}(in Tv, GorgonGpuBufferCommon, long)" path="/remarks/para"/>
    /// <para type="list_staged">
    /// The source data is captured when this method is called, so it can be changed or released as soon as the method returns. The copy itself is recorded on this command list, and the GPU performs it when 
    /// the command list is submitted, in order with the other commands recorded on the command list.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code language="csharp">
    /// <![CDATA[
    /// [StructLayout(LayoutKind.Sequential)]
    /// struct MyType
    /// {
    ///    public Vector4 Position;
    ///    public Vector2 UV;
    /// }
    /// 
    /// MyType sourceData = new()
    /// {
    ///    Position = new Vector4(1, 0, 1, 1),
    ///    UV = new Vector2(0, 1)
    /// };
    /// 
    /// using GorgonGpuBuffer destBuffer = ... code to create the GPU buffer...
    /// 
    /// GorgonCommandList list = _graphics.GetCommandList();
    ///
    /// list.CopyValue(in sourceData, destBuffer);
    ///       
    /// ]]>
    /// </code>
    /// </example>
    /// <seealso cref="GorgonGpuBufferCommon"/>
    /// <seealso cref="StructLayoutAttribute"/>
    /// <seealso cref="LayoutKind"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList CopyValue<T>(in T value, GorgonGpuBufferCommon buffer, long offset = 0) where T : unmanaged
    {
        _resourceWriter.CopyValue(value, buffer, offset);
        return this;
    }

    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyImageToTexture(IGorgonImage, GorgonTexture)" path="/summary"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyImageToTexture(IGorgonImage, GorgonTexture)" path="/param"/>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyImageToTexture(IGorgonImage, GorgonTexture)" path="/exception"/>    
    /// <remarks>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyImageToTexture(IGorgonImage, GorgonTexture)" path="/remarks/para[@type='common']"/>    
    /// <inheritdoc cref="CopyValue{T}(in T, GorgonGpuBufferCommon, long)" path="/remarks/para[@type='list_staged']"/>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList CopyImageToTexture(IGorgonImage image, GorgonTexture texture)
    {
        _resourceWriter.CopyImageToTexture(image, texture);
        return this;
    }

    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyPointer{T}(GorgonPtr{T}, GorgonGpuBufferCommon, long)" path="/summary"/>
    /// <typeparam name="T"><inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyPointer{T}(GorgonPtr{T}, GorgonGpuBufferCommon, long)" path="/typeparam[@name='Tv']"/></typeparam>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyPointer{T}(GorgonPtr{T}, GorgonGpuBufferCommon, long)" path="/param"/>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyPointer{T}(GorgonPtr{T}, GorgonGpuBufferCommon, long)" path="/exception"/>
    /// <remarks>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyPointer{T}(GorgonPtr{T}, GorgonGpuBufferCommon, long)" path="/remarks/para"/>
    /// <inheritdoc cref="CopyValue{T}(in T, GorgonGpuBufferCommon, long)" path="/remarks/para[@type='list_staged']"/>
    /// </remarks>
    /// <example>
    /// <code language="csharp">
    /// <![CDATA[
    /// using GorgonNativeBuffer<byte> sourceData = new(1024);
    /// 
    /// // Code to write to the sourceData buffer goes here...
    /// 
    /// using GorgonGpuBuffer destBuffer = ... code to create the GPU buffer...
    /// GorgonCommandList list = _graphics.GetCommandList();
    ///
    /// // sourceData is a GorgonNativeBuffer<byte> which implicitly converts to GorgonPtr<byte>.
    /// list.CopyPointer<byte>(sourceData, destBuffer);
    ///       
    /// ]]>
    /// </code>
    /// </example>
    /// <seealso cref="GorgonPtr{T}"/>
    /// <seealso cref="GorgonGpuBufferCommon"/>
    /// <seealso cref="StructLayoutAttribute"/>
    /// <seealso cref="LayoutKind"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList CopyPointer<T>(GorgonPtr<T> pointer, GorgonGpuBufferCommon buffer, long offset = 0) where T : unmanaged
    {
        _resourceWriter.CopyPointer(pointer, buffer, offset);
        return this;
    }

    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyRange{T}(ReadOnlySpan{T}, GorgonGpuBufferCommon, long)" path="/summary"/>
    /// <typeparam name="T"><inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyRange{T}(ReadOnlySpan{T}, GorgonGpuBufferCommon, long)" path="/typeparam[@name='Tv']"/></typeparam>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyRange{T}(ReadOnlySpan{T}, GorgonGpuBufferCommon, long)" path="/param"/>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyRange{T}(ReadOnlySpan{T}, GorgonGpuBufferCommon, long)" path="/exception"/>
    /// <remarks>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyRange{T}(ReadOnlySpan{T}, GorgonGpuBufferCommon, long)" path="/remarks/para"/>
    /// <inheritdoc cref="CopyValue{T}(in T, GorgonGpuBufferCommon, long)" path="/remarks/para[@type='list_staged']"/>
    /// </remarks>
    /// <example>
    /// <code language="csharp">
    /// <![CDATA[
    /// byte[] sourceData = new byte[1024];
    /// 
    /// // Code to write data to the sourceData array goes here...
    /// 
    /// using GorgonGpuBuffer destBuffer = ... code to create the GPU buffer...
    /// GorgonCommandList list = _graphics.GetCommandList();
    ///
    /// list.CopyRange<byte>(sourceData, destBuffer);
    ///       
    /// ]]>
    /// </code>
    /// </example>
    /// <seealso cref="GorgonGpuBufferCommon"/>
    /// <seealso cref="StructLayoutAttribute"/>
    /// <seealso cref="LayoutKind"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList CopyRange<T>(ReadOnlySpan<T> values, GorgonGpuBufferCommon buffer, long offset = 0) where T : unmanaged
    {
        _resourceWriter.CopyRange(values, buffer, offset);
        return this;
    }

    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyBuffer(GorgonGpuBufferCommon, GorgonGpuBufferCommon, long, long, long?)" path="/summary"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyBuffer(GorgonGpuBufferCommon, GorgonGpuBufferCommon, long, long, long?)" path="/param"/>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyBuffer(GorgonGpuBufferCommon, GorgonGpuBufferCommon, long, long, long?)" path="/exception"/>
    /// <remarks>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyBuffer(GorgonGpuBufferCommon, GorgonGpuBufferCommon, long, long, long?)" path="/remarks/para[@type='common']"/>
    /// <para type="list_gpu">
    /// The copy is recorded on this command list, and the GPU performs it when the command list is submitted, in order with the other commands recorded on the command list.
    /// </para>
    /// </remarks>
    /// <seealso cref="GorgonGpuBufferCommon"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList CopyBuffer(GorgonGpuBufferCommon source, GorgonGpuBufferCommon destination, long sourceOffset = 0, long destinationOffset = 0, long? count = null)
    {
        _resourceWriter.CopyBuffer(source, destination, sourceOffset, destinationOffset, count);
        return this;
    }

    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyImageToTexture(IGorgonImageBuffer, GorgonTexture, short, short, byte)" path="/summary"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyImageToTexture(IGorgonImageBuffer, GorgonTexture, short, short, byte)" path="/param"/>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyImageToTexture(IGorgonImageBuffer, GorgonTexture, short, short, byte)" path="/exception"/>
    /// <remarks>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyImageToTexture(IGorgonImageBuffer, GorgonTexture, short, short, byte)" path="/remarks/para[@type='common']"/>
    /// <inheritdoc cref="CopyValue{T}(in T, GorgonGpuBufferCommon, long)" path="/remarks/para[@type='list_staged']"/>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList CopyImageToTexture(IGorgonImageBuffer imageBuffer, GorgonTexture texture, short destinationMipLevel = 0, short destinationZOrArrayIndex = 0, byte destinationPlane = 0)
    {
        _resourceWriter.CopyImageToTexture(imageBuffer, texture, destinationMipLevel, destinationZOrArrayIndex, destinationPlane);
        return this;
    }

    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyImageToTexture(IGorgonImageBuffer, GorgonVirtualTexture, GorgonVirtualTextureHandle, short)" path="/summary"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyImageToTexture(IGorgonImageBuffer, GorgonVirtualTexture, GorgonVirtualTextureHandle, short)" path="/param"/>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyImageToTexture(IGorgonImageBuffer, GorgonVirtualTexture, GorgonVirtualTextureHandle, short)" path="/exception"/>
    /// <remarks>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyImageToTexture(IGorgonImageBuffer, GorgonVirtualTexture, GorgonVirtualTextureHandle, short)" path="/remarks/para[@type='common']"/>
    /// <inheritdoc cref="CopyValue{T}(in T, GorgonGpuBufferCommon, long)" path="/remarks/para[@type='list_staged']"/>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList CopyImageToTexture(IGorgonImageBuffer imageBuffer, GorgonVirtualTexture texture, GorgonVirtualTextureHandle handle, short destinationDepthSlice = 0)
    {
        _resourceWriter.CopyImageToTexture(imageBuffer, texture, handle, destinationDepthSlice);
        return this;
    }


    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyBufferToTexture(GorgonGpuBuffer, GorgonTexture, GorgonCopyBufferToTexture)" path="/summary"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyBufferToTexture(GorgonGpuBuffer, GorgonTexture, GorgonCopyBufferToTexture)" path="/param"/>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyBufferToTexture(GorgonGpuBuffer, GorgonTexture, GorgonCopyBufferToTexture)" path="/exception"/>
    /// <remarks>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyBufferToTexture(GorgonGpuBuffer, GorgonTexture, GorgonCopyBufferToTexture)" path="/remarks/para[@type='common']"/>
    /// <inheritdoc cref="CopyBuffer(GorgonGpuBufferCommon, GorgonGpuBufferCommon, long, long, long?)" path="/remarks/para[@type='list_gpu']"/>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList CopyBufferToTexture(GorgonGpuBuffer buffer, GorgonTexture texture, GorgonCopyBufferToTexture parameters)
    {
        _resourceWriter.CopyBufferToTexture(buffer, texture, parameters);
        return this;
    }

    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyTextureToBuffer(GorgonTexture, GorgonGpuBuffer, GorgonCopyTextureToBuffer)" path="/summary"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyTextureToBuffer(GorgonTexture, GorgonGpuBuffer, GorgonCopyTextureToBuffer)" path="/param"/>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyTextureToBuffer(GorgonTexture, GorgonGpuBuffer, GorgonCopyTextureToBuffer)" path="/exception"/>
    /// <remarks>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyTextureToBuffer(GorgonTexture, GorgonGpuBuffer, GorgonCopyTextureToBuffer)" path="/remarks/para[@type='common']"/>
    /// <inheritdoc cref="CopyBuffer(GorgonGpuBufferCommon, GorgonGpuBufferCommon, long, long, long?)" path="/remarks/para[@type='list_gpu']"/>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList CopyTextureToBuffer(GorgonTexture texture, GorgonGpuBuffer buffer, GorgonCopyTextureToBuffer parameters)
    {
        _resourceWriter.CopyTextureToBuffer(texture, buffer, parameters);
        return this;
    }

    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyTexture(GorgonTexture, GorgonTexture, ref readonly GorgonCopyTextureSubResource)" path="/summary"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyTexture(GorgonTexture, GorgonTexture, ref readonly GorgonCopyTextureSubResource)" path="/param"/>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyTexture(GorgonTexture, GorgonTexture, ref readonly GorgonCopyTextureSubResource)" path="/exception"/>
    /// <remarks>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyTexture(GorgonTexture, GorgonTexture, ref readonly GorgonCopyTextureSubResource)" path="/remarks/para[@type='common']"/>
    /// <inheritdoc cref="CopyBuffer(GorgonGpuBufferCommon, GorgonGpuBufferCommon, long, long, long?)" path="/remarks/para[@type='list_gpu']"/>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList CopyTexture(GorgonTexture source, GorgonTexture destination, ref readonly GorgonCopyTextureSubResource parameters)
    {
        _resourceWriter.CopyTexture(source, destination, in parameters);
        return this;
    }

    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyTexture(GorgonTexture, GorgonTexture)" path="/summary"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyTexture(GorgonTexture, GorgonTexture)" path="/param"/>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyTexture(GorgonTexture, GorgonTexture)" path="/exception"/>
    /// <remarks>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyTexture(GorgonTexture, GorgonTexture)" path="/remarks/para[@type='common']"/>
    /// <inheritdoc cref="CopyBuffer(GorgonGpuBufferCommon, GorgonGpuBufferCommon, long, long, long?)" path="/remarks/para[@type='list_gpu']"/>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList CopyTexture(GorgonTexture source, GorgonTexture destination)
    {
        _resourceWriter.CopyTexture(source, destination);
        return this;
    }


    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyTextureToVirtual(GorgonTexture, GorgonVirtualTexture, ref readonly GorgonCopyTextureToVirtual)" path="/summary"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyTextureToVirtual(GorgonTexture, GorgonVirtualTexture, ref readonly GorgonCopyTextureToVirtual)" path="/param"/>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyTextureToVirtual(GorgonTexture, GorgonVirtualTexture, ref readonly GorgonCopyTextureToVirtual)" path="/exception"/>
    /// <remarks>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyTextureToVirtual(GorgonTexture, GorgonVirtualTexture, ref readonly GorgonCopyTextureToVirtual)" path="/remarks/para[@type='common']"/>
    /// <inheritdoc cref="CopyBuffer(GorgonGpuBufferCommon, GorgonGpuBufferCommon, long, long, long?)" path="/remarks/para[@type='list_gpu']"/>
    /// </remarks>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyTextureToVirtual(GorgonTexture, GorgonVirtualTexture, ref readonly GorgonCopyTextureToVirtual)" path="/seealso"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList CopyTextureToVirtual(GorgonTexture source, GorgonVirtualTexture destination, ref readonly GorgonCopyTextureToVirtual parameters)
    {
        _resourceWriter.CopyTextureToVirtual(source, destination, in parameters);
        return this;
    }


    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyVirtualToTexture(GorgonVirtualTexture, GorgonTexture, ref readonly GorgonCopyVirtualToTexture)" path="/summary"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyVirtualToTexture(GorgonVirtualTexture, GorgonTexture, ref readonly GorgonCopyVirtualToTexture)" path="/param"/>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyVirtualToTexture(GorgonVirtualTexture, GorgonTexture, ref readonly GorgonCopyVirtualToTexture)" path="/exception"/>
    /// <remarks>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyVirtualToTexture(GorgonVirtualTexture, GorgonTexture, ref readonly GorgonCopyVirtualToTexture)" path="/remarks/para[@type='common']"/>
    /// <inheritdoc cref="CopyBuffer(GorgonGpuBufferCommon, GorgonGpuBufferCommon, long, long, long?)" path="/remarks/para[@type='list_gpu']"/>
    /// </remarks>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyVirtualToTexture(GorgonVirtualTexture, GorgonTexture, ref readonly GorgonCopyVirtualToTexture)" path="/seealso"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList CopyVirtualToTexture(GorgonVirtualTexture source, GorgonTexture destination, ref readonly GorgonCopyVirtualToTexture parameters)
    {
        _resourceWriter.CopyVirtualToTexture(source, destination, in parameters);
        return this;
    }

    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyVirtualToVirtual(GorgonVirtualTexture, GorgonVirtualTexture, ref readonly GorgonCopyVirtualToVirtual)" path="/summary"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyVirtualToVirtual(GorgonVirtualTexture, GorgonVirtualTexture, ref readonly GorgonCopyVirtualToVirtual)" path="/param"/>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyVirtualToVirtual(GorgonVirtualTexture, GorgonVirtualTexture, ref readonly GorgonCopyVirtualToVirtual)" path="/exception"/>
    /// <remarks>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyVirtualToVirtual(GorgonVirtualTexture, GorgonVirtualTexture, ref readonly GorgonCopyVirtualToVirtual)" path="/remarks/para[@type='common']"/>
    /// <inheritdoc cref="CopyBuffer(GorgonGpuBufferCommon, GorgonGpuBufferCommon, long, long, long?)" path="/remarks/para[@type='list_gpu']"/>
    /// </remarks>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyVirtualToVirtual(GorgonVirtualTexture, GorgonVirtualTexture, ref readonly GorgonCopyVirtualToVirtual)" path="/seealso"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList CopyVirtualToVirtual(GorgonVirtualTexture source, GorgonVirtualTexture destination, ref readonly GorgonCopyVirtualToVirtual parameters)
    {
        _resourceWriter.CopyVirtualToVirtual(source, destination, in parameters);
        return this;
    }

    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyBufferToVirtual(GorgonGpuBuffer, GorgonVirtualTexture, GorgonVirtualTextureHandle, long)" path="/summary"/>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyBufferToVirtual(GorgonGpuBuffer, GorgonVirtualTexture, GorgonVirtualTextureHandle, long)" path="/param"/>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <exception cref="ArgumentOutOfRangeException"><inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyBufferToVirtual(GorgonGpuBuffer, GorgonVirtualTexture, GorgonVirtualTextureHandle, long)" path="/exception[@cref='T:System.ArgumentOutOfRangeException']/para"/></exception>
    /// <exception cref="ArgumentException"><inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyBufferToVirtual(GorgonGpuBuffer, GorgonVirtualTexture, GorgonVirtualTextureHandle, long)" path="/exception[@cref='T:System.ArgumentException']/para"/></exception>
    /// <exception cref="GorgonException"><inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyBufferToVirtual(GorgonGpuBuffer, GorgonVirtualTexture, GorgonVirtualTextureHandle, long)" path="/exception[@cref='T:Gorgon.Core.GorgonException']/para[@type='common']"/></exception>
    /// <remarks>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyBufferToVirtual(GorgonGpuBuffer, GorgonVirtualTexture, GorgonVirtualTextureHandle, long)" path="/remarks/para[@type='common']"/>
    /// <inheritdoc cref="CopyBuffer(GorgonGpuBufferCommon, GorgonGpuBufferCommon, long, long, long?)" path="/remarks/para[@type='list_gpu']"/>
    /// </remarks>
    /// <inheritdoc cref="IGorgonCopyMethodsFluent{GorgonCommandList}.CopyBufferToVirtual(GorgonGpuBuffer, GorgonVirtualTexture, GorgonVirtualTextureHandle, long)" path="/seealso"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList CopyBufferToVirtual(GorgonGpuBuffer buffer, GorgonVirtualTexture texture, GorgonVirtualTextureHandle destinationHandle, long sourceOffset = 0)
    {
        _resourceWriter.CopyBufferToVirtual(buffer, texture, destinationHandle, sourceOffset);
        return this;
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList SetBarrier(GorgonTextureCommon texture, BarrierSync sync, BarrierAccess access, BarrierLayout layout, GorgonSubResourceRange? subResources = null, bool force = false)
    {
        BarrierManager.AddBarrier(this, texture, sync, access, layout, subResources);

        if ((force) && (!BarrierManager.IsEmpty))
        {
            BarrierManager.Submit(this);
        }

        return this;
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList SetBarrier(GorgonGpuBufferCommon buffer, BarrierSync sync, BarrierAccess access, bool force = false)
    {
        if (BarrierManager.AddBarrier(buffer, sync, access))
        {
            TrackResource(buffer);
        }

        if ((force) && (!BarrierManager.IsEmpty))
        {
            BarrierManager.Submit(this);
        }

        return this;
    }

    /// <summary>
    /// Function to write a constant value for shaders.
    /// </summary>
    /// <typeparam name="T">The type of data, must be an unmanaged value type.</typeparam>
    /// <param name="index">The constant slot to use.</param>
    /// <param name="data">The data to write to the constant slot.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the <paramref name="index"/> value is less than 0, or greater than or equal to the <see cref="GorgonGraphics.MaxRootCbvCount"/> 
    /// value.</exception>
    /// <remarks>
    /// <para>
    /// This writes constant data to one of the constant slots used by the shaders. The <paramref name="index"/> is the register of the slot in the shader, for example, index 0 is <c>ConstantBuffer&lt;T&gt; cb 
    /// : register(b0)</c>, index 1 is <c>ConstantBuffer&lt;T&gt; cb : register(b1)</c>, and so on, up to a maximum of <see cref="GorgonGraphics.MaxRootCbvCount"/> slots.
    /// </para>
    /// <para>
    /// The data is copied when this method is called, and is used by every draw, dispatch and execute call recorded after it on this command list, until the slot is written again. The data is not kept 
    /// between command lists, so each command list that needs it must write it again. This makes the method well suited to data that changes often (e.g. every frame, or every draw or dispatch). For 
    /// constant data that rarely changes, use a <see cref="GorgonConstantBufferView"/>.
    /// </para>
    /// </remarks>
    /// <example>
    /// <para>
    /// The following example writes the camera and object data for a draw into constant slots 0 and 1.
    /// </para>
    /// The HLSL code:
    /// <code>
    /// <![CDATA[
    /// struct CameraData
    /// {
    ///     float4x4 ViewProjection;
    /// };
    ///
    /// struct ObjectData
    /// {
    ///     float4x4 World;
    ///     float4 Color;
    /// };
    ///
    /// ConstantBuffer<CameraData> _camera : register(b0);     // Slot 0.
    /// ConstantBuffer<ObjectData> _object : register(b1);     // Slot 1.
    /// ]]>
    /// </code>
    /// The C# code:
    /// <code language="csharp">
    /// <![CDATA[
    /// // These mirror the HLSL structures.
    /// [StructLayout(LayoutKind.Sequential)]
    /// struct CameraData
    /// {
    ///     public Matrix4x4 ViewProjection;
    /// }
    ///
    /// [StructLayout(LayoutKind.Sequential)]
    /// struct ObjectData
    /// {
    ///     public Matrix4x4 World;
    ///     public Vector4 Color;
    /// }
    ///
    /// GorgonCommandList list = graphics.GetCommandList();
    ///
    /// // The camera data is shared by every draw that follows.
    /// list.WriteConstant(0, new CameraData { ViewProjection = viewProjection });
    ///
    /// foreach (SceneObject sceneObject in sceneObjects)
    /// {
    ///     // The object data is written again before each draw, and each draw sees the data written before it.
    ///     list.WriteConstant(1, new ObjectData { World = sceneObject.World, Color = sceneObject.Color });
    ///     list.Draw(sceneObject.DrawCall);
    /// }
    /// ]]>
    /// </code>
    /// </example>
    /// <seealso cref="GorgonGraphics.MaxRootCbvCount"/>
    /// <seealso cref="GorgonConstantBufferView"/>
    public GorgonCommandList WriteConstant<T>(int index, in T data)
        where T : unmanaged
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, GorgonGraphics.MaxRootCbvCount);

        nuint typeSize = (nuint)Unsafe.SizeOf<T>();

        ulong size = ((ulong)typeSize).AlignUp((ulong)D3D12.D3D12_CONSTANT_BUFFER_DATA_PLACEMENT_ALIGNMENT);

        if ((_constantHeap is null) || (!_constantHeap.CanFit(size, D3D12.D3D12_CONSTANT_BUFFER_DATA_PLACEMENT_ALIGNMENT)))
        {
            _constantHeap = _uploadHeaps.Rent(size);
            TrackResource(_constantHeap.D3DResource);
        }

        _constantHeap.Allocate(size, D3D12.D3D12_CONSTANT_BUFFER_DATA_PLACEMENT_ALIGNMENT, out CpuBufferAllocation allocation);
        Debug.Assert(allocation.IsAvailable, "Allocation for constant write is not valid.");

        fixed (T* src = &data)
        {
            NativeMemory.Copy(src, allocation.CpuPointer, typeSize);
        }

        _constantWriteData[index] = allocation;

        // Record the dirty state.
        _dirtyRootConstants |= 0x10001u << index;

        return this;
    }

    /// <summary>
    /// Function to copy the data in a <see cref="GorgonGpuUploadMemory"/> into a buffer.
    /// </summary>
    /// <param name="upload">The transient GPU memory containing the data to copy.</param>
    /// <param name="buffer">The buffer that will receive the data.</param>
    /// <param name="offset">[Optional] The offset, in bytes, within the <paramref name="buffer"/> to start writing into.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if the <paramref name="offset"/> is less than 0.</exception>
    /// <exception cref="ArgumentException">Thrown if the <paramref name="offset"/> plus the size of the <paramref name="upload"/> memory, in bytes, exceeds the size of the 
    /// <paramref name="buffer"/>.</exception>
    /// <exception cref="GorgonException">Thrown if the <paramref name="upload"/> memory is no longer available for use.</exception>
    /// <remarks>
    /// <para>
    /// Upload memory is written directly by the application (see <see cref="GorgonGpuUploadMemory(GorgonGraphics, long)"/>), so large amounts of data can be sent to a buffer without copying it into an 
    /// intermediate array first. This method copies the whole <paramref name="upload"/> memory into the <paramref name="buffer"/>. To copy a portion of it, pass a slice of the memory (see 
    /// <see cref="GorgonGpuUploadMemory.Slice(long, long?)"/>).
    /// </para>
    /// <inheritdoc cref="CopyBuffer(GorgonGpuBufferCommon, GorgonGpuBufferCommon, long, long, long?)" path="/remarks/para[@type='list_gpu']"/>
    /// </remarks>
    /// <example>
    /// <para>
    /// The following example writes a large block of vertex data directly into upload memory, and then copies it into a buffer that the vertex shader reads through its view handle.
    /// </para>
    /// <code language="csharp">
    /// <![CDATA[
    /// GorgonCommandList list = graphics.GetCommandList();
    ///
    /// int vertexSize = Unsafe.SizeOf<Vertex>();
    /// GorgonGpuUploadMemory upload = new(graphics, vertexCount * vertexSize);
    ///
    /// // Generate the vertices straight into the upload memory, without building an array first.
    /// for (int i = 0; i < vertexCount; ++i)
    /// {
    ///     upload.Write(GenerateVertex(i), i * vertexSize);   // The offset is in bytes.
    /// }
    ///
    /// // Copy the upload memory into the vertex buffer. The copy runs on the GPU when the command list is submitted,
    /// // before the draws recorded after it.
    /// list.UploadGpuMemoryToBuffer(in upload, vertexBuffer);
    ///
    /// list.Draw(drawCall);
    /// ]]>
    /// </code>
    /// </example>
    /// <seealso cref="GorgonGpuUploadMemory"/>
    /// <seealso cref="GorgonGpuUploadMemory(GorgonGraphics, long)"/>
    public GorgonCommandList UploadGpuMemoryToBuffer(ref readonly GorgonGpuUploadMemory upload, GorgonGpuBufferCommon buffer, long offset = 0)
    {
        if (!upload.Allocation.IsAvailable)
        {
            throw new GorgonException(GorgonResult.CannotRead, Resources.GORGFX_ERR_UPLOAD_NOT_AVAILABLE);
        }

        ArgumentOutOfRangeException.ThrowIfNegative(offset);

        if (upload.SizeInBytes + offset > buffer.SizeInBytes)
        {
            throw new ArgumentException(string.Format(Resources.GORGFX_ERR_BUFFER_OVERRUN, offset, upload.SizeInBytes, buffer.SizeInBytes));
        }

        TrackResource(upload.Allocation.Heap.D3DResource);
        TrackResource(buffer);

        SetBarrier(buffer, BarrierSync.Copy, BarrierAccess.CopyDestination, true);
        D3DGraphicsCommandList.Get()->CopyBufferRegion((PID3D12Resource2)buffer.D3DResource.Get(), buffer.ResourceOffset + (ulong)offset, (PID3D12Resource2)upload.Allocation.Heap.D3DResource.Get(), upload.Allocation.Offset, (ulong)upload.SizeInBytes);

        return this;
    }

    /// <summary>
    /// Function to set the viewports for rendering.
    /// </summary>
    /// <param name="viewports">The viewports to assign.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if there are more than 16 <paramref name="viewports"/>.</exception>
    /// <remarks>
    /// <para type="viewport">
    /// A viewport maps the output of the vertex processing stages to an area of the render target, along with a depth range. The viewports are used by every draw and execute call recorded after this call, 
    /// until they are changed.
    /// </para>
    /// <para>
    /// This replaces all of the viewports assigned to the command list. Up to 16 viewports can be assigned, and a shader selects the viewport to use for a primitive with the 
    /// <a href="https://learn.microsoft.com/windows/win32/direct3dhlsl/dx-graphics-hlsl-semantics#system-value-semantics" target="_blank">SV_ViewportArrayIndex</a> system value. When a shader does not output 
    /// that value, the first viewport is used. An empty span removes all of the viewports.
    /// </para>
    /// </remarks>
    /// <seealso cref="Viewports"/>
    /// <seealso cref="GorgonViewport"/>
    public GorgonCommandList SetViewports(ReadOnlySpan<GorgonViewport> viewports)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(viewports.Length, _viewports.Length, nameof(viewports));

        Array.Clear(_d3dViewports);
        Array.Clear(_viewports);

        for (int i = 0; i < viewports.Length.Min(_viewports.Length); ++i)
        {
            _viewports[i] = viewports[i];
            _d3dViewports[i] = viewports[i].ToD3DViewport();
        }

        _viewportCount = (uint)viewports.Length;
        _viewportsChanged = true;

        return this;
    }

    /// <summary>
    /// Function to set the viewport for rendering.
    /// </summary>
    /// <param name="viewport">The viewport to assign.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <remarks>
    /// <inheritdoc cref="SetViewports(ReadOnlySpan{GorgonViewport})" path="/remarks/para[@type='viewport']"/>
    /// <para>
    /// This replaces all of the viewports assigned to the command list with the <paramref name="viewport"/>. If the <paramref name="viewport"/> is empty, all of the viewports are removed.
    /// </para>
    /// </remarks>
    /// <seealso cref="Viewports"/>
    /// <seealso cref="GorgonViewport"/>
    public GorgonCommandList SetViewport(in GorgonViewport viewport)
    {
        if (_viewportCount > 1)
        {
            Array.Clear(_d3dViewports);
            Array.Clear(_viewports);
        }

        _viewportCount = viewport.IsEmpty ? 0 : 1u;
        _viewports[0] = viewport;
        _d3dViewports[0] = viewport.ToD3DViewport();
        _viewportsChanged = true;

        return this;
    }

    /// <summary>
    /// Function to set the scissor rectangles for clipping rendering.
    /// </summary>
    /// <param name="scissors">The scissor rectangles to assign.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if there are more than 16 <paramref name="scissors"/>.</exception>
    /// <remarks>
    /// <para type="scissor">
    /// A scissor rectangle clips rendering to an area, in pixels, of the render target. Pixels outside of the rectangle are discarded. Direct3D 12 has no setting to turn the scissor test off, so a scissor 
    /// rectangle that covers the area being rendered (usually the same area as the viewport) must be set. The scissor rectangles are used by every draw and execute call recorded after this call, until they 
    /// are changed.
    /// </para>
    /// <para>
    /// This replaces all of the scissor rectangles assigned to the command list. Up to 16 scissor rectangles can be assigned, and each scissor rectangle is used with the viewport at the same index (selected 
    /// with the <a href="https://learn.microsoft.com/windows/win32/direct3dhlsl/dx-graphics-hlsl-semantics#system-value-semantics" target="_blank">SV_ViewportArrayIndex</a> system value). An empty span 
    /// removes all of the scissor rectangles.
    /// </para>
    /// </remarks>
    /// <seealso cref="ScissorRectangles"/>
    /// <seealso cref="SetViewports(ReadOnlySpan{GorgonViewport})"/>
    public GorgonCommandList SetScissorRectangles(ReadOnlySpan<GorgonRectangle> scissors)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(scissors.Length, _scissors.Length, nameof(scissors));

        Array.Clear(_d3dScissors);
        Array.Clear(_scissors);

        for (int i = 0; i < scissors.Length.Min(_scissors.Length); ++i)
        {
            _scissors[i] = scissors[i];
            _d3dScissors[i] = scissors[i].ToWin32Rect();
        }

        _scissorCount = (uint)scissors.Length;
        _scissorsChanged = true;

        return this;
    }

    /// <summary>
    /// Function to set the scissor rectangle for clipping rendering.
    /// </summary>
    /// <param name="scissor">The scissor rectangle to assign.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <remarks>
    /// <inheritdoc cref="SetScissorRectangles(ReadOnlySpan{GorgonRectangle})" path="/remarks/para[@type='scissor']"/>
    /// <para>
    /// This replaces all of the scissor rectangles assigned to the command list with the <paramref name="scissor"/> rectangle. If the <paramref name="scissor"/> rectangle is empty, all of the scissor 
    /// rectangles are removed.
    /// </para>
    /// </remarks>
    /// <seealso cref="ScissorRectangles"/>
    /// <seealso cref="SetViewport(in GorgonViewport)"/>
    public GorgonCommandList SetScissorRectangle(in GorgonRectangle scissor)
    {
        if (_scissorCount > 1)
        {
            Array.Clear(_d3dScissors);
            Array.Clear(_scissors);
        }

        _scissorCount = scissor.IsEmpty ? 0 : 1u;
        _scissors[0] = scissor;
        _d3dScissors[0] = scissor.ToWin32Rect();
        _scissorsChanged = true;

        return this;
    }

    /// <summary>
    /// Function to set the back buffer of a swap chain as the render target to use when rendering.
    /// </summary>
    /// <param name="swapChain">The swap chain to render into, or <b>null</b> to remove all of the render targets.</param>
    /// <param name="depthStencil"><inheritdoc cref="SetRenderTarget(GorgonRenderTargetView?, GorgonDepthStencilView?)" path="/param[@name='depthStencil']"/></param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <remarks>
    /// <para>
    /// This assigns the render target view returned by the <see cref="GorgonSwapChain.Target"/> property of the <paramref name="swapChain"/>, and works the same way as 
    /// <see cref="SetRenderTarget(GorgonRenderTargetView?, GorgonDepthStencilView?)"/>.
    /// </para>
    /// <inheritdoc cref="SetRenderTarget(GorgonRenderTargetView?, GorgonDepthStencilView?)" path="/remarks/para[@type='rt']"/>
    /// </remarks>
    /// <seealso cref="GorgonSwapChain"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GorgonCommandList SetRenderTarget(GorgonSwapChain? swapChain, GorgonDepthStencilView? depthStencil = null) => SetRenderTarget(swapChain?.Target, depthStencil);

    /// <summary>
    /// Function to set a single render target view to use when rendering.
    /// </summary>
    /// <param name="renderTarget">The render target to assign, or <b>null</b> to remove all of the render targets.</param>
    /// <param name="depthStencil">[Optional] The depth/stencil view to assign, or <b>null</b> to remove the depth/stencil view.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <remarks>
    /// <para>
    /// This replaces all of the render targets assigned to the command list with the <paramref name="renderTarget"/>, which receives the 
    /// <a href="https://learn.microsoft.com/windows/win32/direct3dhlsl/dx-graphics-hlsl-semantics#system-value-semantics" target="_blank">SV_Target</a> output of the pixel shader.
    /// </para>
    /// <para type="rt">
    /// The render targets and the depth/stencil view are used by every draw and execute call recorded after this call, until they are changed. The formats of the views must match the output formats of the 
    /// pipeline state object used to draw (see <see cref="GorgonGraphicsPso.OutputFormats"/>).
    /// </para>
    /// </remarks>
    /// <seealso cref="RenderTargets"/>
    /// <seealso cref="DepthStencil"/>
    public GorgonCommandList SetRenderTarget(GorgonRenderTargetView? renderTarget, GorgonDepthStencilView? depthStencil = null)
    {
        if (_rtvsCount > 1)
        {
            Array.Clear(_d3dRtvs);
        }
        Array.Clear(_renderTargetViews, 0, (int)_rtvsCount);

        if (renderTarget is not null)
        {
            TrackResource(renderTarget.Resource);

            GorgonSubResourceRange range = new(renderTarget.MipLevel, 1, renderTarget.ArrayIndex, renderTarget.ArrayCount, renderTarget.PlaneIndex, 1);
            SetBarrier(renderTarget.Texture, BarrierSync.RenderTarget, BarrierAccess.RenderTarget, BarrierLayout.RenderTarget, range);
        }

        if (renderTarget is not null)
        {
            _renderTargetViews[0] = renderTarget;
        }
        _d3dRtvs[0] = renderTarget?.GetCpuHandle() ?? D3D12_CPU_DESCRIPTOR_HANDLE.DEFAULT;
        _rtvsCount = renderTarget is null ? 0 : 1u;
        _rtvsChanged = true;

        if (depthStencil is not null)
        {
            TrackResource(depthStencil.Resource);

            GorgonSubResourceRange range = new(depthStencil.MipLevel, 1, depthStencil.ArrayIndex, depthStencil.ArrayCount, 0, Graphics.FormatSupport[depthStencil.Format].PlaneCount);
            SetBarrier(depthStencil.Texture, BarrierSync.DepthStencil, BarrierAccess.DepthStencilWrite, BarrierLayout.DepthStencilWrite, range);
        }

        DepthStencil = depthStencil;
        _depthStencilView = depthStencil?.GetCpuHandle() ?? D3D12_CPU_DESCRIPTOR_HANDLE.DEFAULT;
        _depthStencilChanged = true;

        return this;
    }

    /// <summary>
    /// Function to set the render target views to use when rendering.
    /// </summary>
    /// <param name="renderTargets">The render targets to assign.</param>
    /// <param name="depthStencil">[Optional] The depth/stencil view to assign, or <b>null</b> to remove the depth/stencil view.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if there are more <paramref name="renderTargets"/> than the <see cref="GorgonVideoAdapterInfo.MaxRenderTargetCount"/>.</exception>
    /// <remarks>
    /// <para>
    /// This replaces all of the render targets assigned to the command list. The render target at each index receives the pixel shader output with the matching 
    /// <a href="https://learn.microsoft.com/windows/win32/direct3dhlsl/dx-graphics-hlsl-semantics#system-value-semantics" target="_blank">SV_Target</a> index (e.g. index 1 receives <c>SV_Target1</c>). An 
    /// empty span removes all of the render targets.
    /// </para>
    /// <inheritdoc cref="SetRenderTarget(GorgonRenderTargetView?, GorgonDepthStencilView?)" path="/remarks/para[@type='rt']"/>
    /// </remarks>
    /// <seealso cref="RenderTargets"/>
    /// <seealso cref="DepthStencil"/>
    public GorgonCommandList SetRenderTargets(ReadOnlySpan<GorgonRenderTargetView> renderTargets, GorgonDepthStencilView? depthStencil = null)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(renderTargets.Length, _d3dRtvs.Length, nameof(renderTargets));

        Array.Clear(_d3dRtvs);
        Array.Clear(_renderTargetViews);
        _rtvsCount = 0;

        for (int i = 0; i < renderTargets.Length.Min(_renderTargetViews.Length); ++i)
        {
            GorgonRenderTargetView view = _renderTargetViews[i] = renderTargets[i];

            TrackResource(view.Resource);
            _d3dRtvs[i] = view.GetCpuHandle();

            GorgonSubResourceRange range = new(view.MipLevel, 1, view.ArrayIndex, view.ArrayCount, view.PlaneIndex, 1);
            SetBarrier(view.Texture, BarrierSync.RenderTarget, BarrierAccess.RenderTarget, BarrierLayout.RenderTarget, range);
        }

        if (depthStencil is not null)
        {
            TrackResource(depthStencil.Resource);

            GorgonSubResourceRange range = new(depthStencil.MipLevel, 1, depthStencil.ArrayIndex, depthStencil.ArrayCount, 0, Graphics.FormatSupport[depthStencil.Format].PlaneCount);
            SetBarrier(depthStencil.Texture, BarrierSync.DepthStencil, BarrierAccess.DepthStencilWrite, BarrierLayout.DepthStencilWrite, range);
        }

        DepthStencil = depthStencil;
        _depthStencilView = depthStencil?.GetCpuHandle() ?? D3D12_CPU_DESCRIPTOR_HANDLE.DEFAULT;
        _depthStencilChanged = true;

        _rtvsCount = (uint)renderTargets.Length;
        _rtvsChanged = true;

        return this;
    }

    /// <summary>
    /// Function to begin recording a query record.
    /// </summary>
    /// <param name="query">The query that holds the record.</param>
    /// <param name="recordIndex">The index of the record to begin.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if the <paramref name="recordIndex"/> is less than 0, or greater than or equal to the <see cref="GorgonQuery.MaximumRecordCount"/>.</exception>
    /// <exception cref="GorgonException">Thrown if the record belongs to another command list.</exception>
    /// <remarks>
    /// <para>
    /// The commands recorded on this command list between this call and a call to <see cref="EndQuery"/> with the same <paramref name="recordIndex"/> are measured by the record. For 
    /// <see cref="QueryType.Timestamp"/> queries, nothing is measured between the two calls, and the timestamp is written when <see cref="EndQuery"/> is called. This method must still be called first to claim 
    /// the record.
    /// </para>
    /// <para>
    /// From this call, the record belongs to this command list until its data has been delivered, either to the <see cref="GorgonQuery.ReadResults"/> buffer or to a buffer through 
    /// <see cref="ResolveQueryToGpuBuffer"/>. Other command lists, including command lists on other threads, can record into the other records of the same query at the same time.
    /// </para>
    /// <para>
    /// If the record has already been begun on this command list, and not yet ended, the call is ignored. If the record has already been ended on this command list, the record starts over and its previous 
    /// data is discarded.
    /// </para>
    /// <para>
    /// Every record begun on this command list must be ended with <see cref="EndQuery"/> before the command list is submitted, otherwise <see cref="GorgonGraphics.Submit(GorgonCommandList)"/> will throw an 
    /// exception.
    /// </para>
    /// </remarks>
    /// <seealso cref="GorgonQuery"/>
    public GorgonCommandList BeginQuery(GorgonQuery query, int recordIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(recordIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(recordIndex, query.MaximumRecordCount);

        // If we already own this index, see if we've ended the query, if not, reset it so we can reuse the index.
        if (!query.Allocate(this, recordIndex))
        {
            if ((!_endedQueries.TryGetValue(query, out List<int>? ended))
                || (!ended.Remove(recordIndex)))
            {
                return this;
            }

            if (ended.Count == 0)
            {
                _queryListIndexPool.Enqueue(ended);
                _endedQueries.Remove(query);
            }
        }

        if (query.QueryType != QueryType.Timestamp)
        {
            D3DGraphicsCommandList.Get()->BeginQuery(query.D3DQueryHeap.Get(), (D3D12_QUERY_TYPE)query.QueryType, (uint)recordIndex);
        }

        if (!_activeQueries.TryGetValue(query, out List<int>? list))
        {
            _activeQueries[query] = list = _queryListIndexPool.Count == 0 ? [] : _queryListIndexPool.Dequeue();
        }

        list.Add(recordIndex);

        return this;
    }

    /// <summary>
    /// Function to end recording of a query record.
    /// </summary>
    /// <param name="query">The query that holds the record.</param>
    /// <param name="recordIndex">The index of the record to end.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if the <paramref name="recordIndex"/> is less than 0, or greater than or equal to the <see cref="GorgonQuery.MaximumRecordCount"/>.</exception>
    /// <remarks>
    /// <para>
    /// This ends a record that was begun with <see cref="BeginQuery"/> on this command list. For <see cref="QueryType.Timestamp"/> queries, this is where the timestamp is written.
    /// </para>
    /// <para>
    /// If the record is not being recorded on this command list (it was never begun, it was already ended, or it was begun on another command list), the call is ignored.
    /// </para>
    /// <para>
    /// Once ended, the data for the record is copied into the <see cref="GorgonQuery.ReadResults"/> buffer after this command list is submitted and the GPU has finished with it, unless the record is copied to 
    /// a GPU buffer with <see cref="ResolveQueryToGpuBuffer"/> first.
    /// </para>
    /// </remarks>
    /// <seealso cref="GorgonQuery"/>
    public GorgonCommandList EndQuery(GorgonQuery query, int recordIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(recordIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(recordIndex, query.MaximumRecordCount);

        if ((!_activeQueries.TryGetValue(query, out List<int>? active))
            || (!active.Remove(recordIndex)))
        {
            return this;
        }

        if (active.Count == 0)
        {
            _activeQueries.Remove(query);
            _queryListIndexPool.Enqueue(active);
        }

        D3DGraphicsCommandList.Get()->EndQuery(query.D3DQueryHeap.Get(), (D3D12_QUERY_TYPE)query.QueryType, (uint)recordIndex);

        if (!_endedQueries.TryGetValue(query, out List<int>? list))
        {
            _endedQueries[query] = list = _queryListIndexPool.Count == 0 ? [] : _queryListIndexPool.Dequeue();
        }

        list.Add(recordIndex);

        return this;
    }

    /// <summary>
    /// Function to copy the data for a range of ended query records into a GPU buffer.
    /// </summary>
    /// <param name="query">The query that holds the records.</param>
    /// <param name="recordIndex">The index of the first record to copy.</param>
    /// <param name="recordCount">The number of records to copy.</param>
    /// <param name="buffer">The buffer that will receive the data.</param>
    /// <param name="destinationOffset">[Optional] The offset, in bytes, within the <paramref name="buffer"/> to start writing at.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <para>Thrown if the <paramref name="recordIndex"/>, or the <paramref name="destinationOffset"/> is less than 0.</para>
    /// <para>Thrown if the <paramref name="recordCount"/> is less than 1.</para>
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <para>Thrown if the <paramref name="recordIndex"/> plus the <paramref name="recordCount"/> is greater than the <see cref="GorgonQuery.MaximumRecordCount"/>.</para>
    /// <para>Thrown if the data for the records does not fit within the <paramref name="buffer"/> at the <paramref name="destinationOffset"/>.</para>
    /// </exception>
    /// <remarks>
    /// <para>
    /// Use this method when the query data is needed on the GPU, for example to be read by a shader. The records are written one after another, starting at the <paramref name="destinationOffset"/>. Each 
    /// record is 8 bytes (a 64-bit unsigned integer), except for <see cref="QueryType.PipelineStatistics"/> queries, where each record is a <see cref="GorgonQueryPipelineStats"/> value. The 
    /// <paramref name="destinationOffset"/> must be a multiple of 8 bytes.
    /// </para>
    /// <para>
    /// <note type="important">
    /// <para>
    /// Every record in the range must have been ended with <see cref="EndQuery"/> on this command list, and not already copied with this method. If a record in the range was not passed to 
    /// <see cref="EndQuery"/>, or was begun on another command list, this method does nothing. No data is copied, and the <paramref name="buffer"/> keeps whatever data it held before. A warning is written to 
    /// the log naming the query, the <paramref name="buffer"/>, and the index of the record that was not ended (when other records of the query were ended on this command list). If the 
    /// <paramref name="buffer"/> does not contain the expected data, check the log for this warning.
    /// </para>
    /// </note>
    /// </para>
    /// <para>
    /// Records copied with this method are not written to the <see cref="GorgonQuery.ReadResults"/> buffer, and they are released as soon as this method is called, so they do not affect the 
    /// <see cref="GorgonQuery.IsReady"/> property. A released record can be begun again right away, on this command list or another. The GPU runs command lists in the order they are submitted, so a command 
    /// list that begins one of these records again must be submitted after this one, otherwise the data copied into the <paramref name="buffer"/> is undefined.
    /// </para>
    /// </remarks>
    /// <seealso cref="GorgonQuery"/>
    public GorgonCommandList ResolveQueryToGpuBuffer(GorgonQuery query, int recordIndex, int recordCount, GorgonGpuBuffer buffer, int destinationOffset = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(recordIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(destinationOffset);
        ArgumentOutOfRangeException.ThrowIfLessThan(recordCount, 1);

        int recordSize = (int)query.ReadResults.SizeInBytes / query.MaximumRecordCount;

        if (recordIndex + recordCount > query.MaximumRecordCount)
        {
            throw new ArgumentException(string.Format(Resources.GORGFX_ERR_BUFFER_OVERRUN, recordIndex, recordCount, query.MaximumRecordCount));
        }

        if (destinationOffset + (recordCount * recordSize) > buffer.SizeInBytes)
        {
            throw new ArgumentException(string.Format(Resources.GORGFX_ERR_BUFFER_OVERRUN, destinationOffset, recordCount * recordSize, buffer.SizeInBytes));
        }

        // This query isn't available yet, or never existed.
        if (!_endedQueries.TryGetValue(query, out List<int>? indices))
        {
            Graphics.Log.PrintWarning($"The query '{query.Name}' is either not ended (call EndQuery), or was never started on this command list. No data will be resolved into '{buffer.Name}'.", LoggingLevel.Intermediate);
            return this;
        }

        for (int i = recordIndex; i < recordIndex + recordCount; ++i)
        {
            if (!indices.Contains(i))
            {
                Graphics.Log.PrintWarning($"The query '{query.Name}' for index {i} is either not ended (call EndQuery), or was never started on this command list. No data will be resolved into '{buffer.Name}'.", LoggingLevel.Intermediate);
                return this;
            }

            indices.Remove(i);
        }

        if (indices.Count == 0)
        {
            _endedQueries.Remove(query);
            _queryListIndexPool.Enqueue(indices);
        }

        TrackResource(buffer);
        SetBarrier(buffer, BarrierSync.Copy, BarrierAccess.CopyDestination, true);

        D3DGraphicsCommandList.Get()->ResolveQueryData(query.D3DQueryHeap.Get(), (D3D12_QUERY_TYPE)query.QueryType, (uint)recordIndex, (uint)recordCount, (PID3D12Resource2)buffer.D3DResource.Get(), buffer.ResourceOffset + (ulong)destinationOffset);

        for (int i = recordIndex; i < recordIndex + recordCount; ++i)
        {
            query.Free(i);
        }

        return this;
    }

    /// <summary>
    /// Function to set a buffer value that decides whether the GPU skips the commands recorded after this call.
    /// </summary>
    /// <param name="buffer">The buffer that holds the predication value, or <b>null</b> to turn predication off.</param>
    /// <param name="offset">[Optional] The offset, in bytes, of the predication value within the <paramref name="buffer"/>.</param>
    /// <param name="operation">[Optional] The operation that decides, from the predication value, whether commands are skipped.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if the <paramref name="offset"/> is less than 0.</exception>
    /// <exception cref="ArgumentException">Thrown if the <paramref name="offset"/> plus the size of the predication value (8 bytes) exceeds the size of the <paramref name="buffer"/>.</exception>
    /// <remarks>
    /// <para>
    /// Predication lets the GPU decide, rather than the CPU, whether commands are executed. The predication value is a 64-bit unsigned integer stored in the <paramref name="buffer"/> at the 
    /// <paramref name="offset"/>, which must be a multiple of 8 bytes. If the <paramref name="offset"/> is left at its default, the value is read from the start of the <paramref name="buffer"/>. The 
    /// <paramref name="operation"/> compares the value against 0 to decide whether commands are skipped. If the <paramref name="operation"/> is left at its default, commands are skipped when the value is 0.
    /// </para>
    /// <para>
    /// The most common use is occlusion culling. A simple shape, such as a bounding box, is drawn inside of an <see cref="QueryType.Occlusion"/> or <see cref="QueryType.BinaryOcclusion"/> query, the result is 
    /// copied into a buffer with <see cref="ResolveQueryToGpuBuffer"/>, and that buffer is passed to this method so the detailed object is only drawn if the shape was visible. Any buffer can be used though, 
    /// including one written by a shader.
    /// </para>
    /// <para>
    /// The GPU reads the predication value when it reaches this command. Changing the contents of the <paramref name="buffer"/> afterward has no effect on commands that follow, until this method is called 
    /// again.
    /// </para>
    /// <para>
    /// Predication stays active on this command list until this method is called with a <paramref name="buffer"/> of <b>null</b>, or the command list is submitted. Every command list starts with predication 
    /// turned off.
    /// </para>
    /// <para>
    /// <note type="important">
    /// <para>
    /// While predication is active, every draw, execute, clear, copy, write and multisample resolve recorded on this command list is skipped when the predication value says so, not just draws. Turn 
    /// predication off before recording commands that must always run. Beginning, ending and resolving queries are never skipped.
    /// </para>
    /// </note>
    /// </para>
    /// </remarks>
    /// <example>
    /// <para>
    /// The following code only draws a mesh if its bounding box is visible. The draw call for the bounding box uses a pipeline state that does not write color or depth.
    /// </para>
    /// <code language="csharp">
    /// <![CDATA[
    /// GorgonQuery visibility = new(graphics, "Visibility", QueryType.BinaryOcclusion, 1);
    ///
    /// commandList.BeginQuery(visibility, 0);
    /// commandList.Draw(boundingBoxDrawCall);
    /// commandList.EndQuery(visibility, 0);
    ///
    /// commandList.ResolveQueryToGpuBuffer(visibility, 0, 1, predicationBuffer);
    ///
    /// commandList.SetPredication(predicationBuffer, 0, PredicationOperation.SkipIfZero);
    /// commandList.Draw(meshDrawCall);
    /// commandList.SetPredication(null);
    /// ]]>
    /// </code>
    /// </example>
    /// <seealso cref="PredicationOperation"/>
    /// <seealso cref="GorgonQuery"/>
    public GorgonCommandList SetPredication(GorgonGpuBufferCommon? buffer, long offset = 0, PredicationOperation operation = PredicationOperation.SkipIfZero)
    {
        if (buffer is null)
        {
            D3DGraphicsCommandList.Get()->SetPredication(null, 0, D3D12_PREDICATION_OP.D3D12_PREDICATION_OP_EQUAL_ZERO);
            return this;
        }

        ArgumentOutOfRangeException.ThrowIfNegative(offset);

        if (offset + sizeof(ulong) > buffer.SizeInBytes)
        {
            throw new ArgumentException(string.Format(Resources.GORGFX_ERR_BUFFER_OVERRUN, offset, sizeof(ulong), buffer.SizeInBytes));
        }

        TrackResource(buffer);
        SetBarrier(buffer, BarrierSync.ExecuteIndirect, BarrierAccess.IndirectArgument, true);

        D3DGraphicsCommandList.Get()->SetPredication((PID3D12Resource2)buffer.D3DResource.Get(), buffer.ResourceOffset + (ulong)offset, (D3D12_PREDICATION_OP)operation);

        return this;
    }

    /// <summary>
    /// Function to dispatch thread groups to the compute shader described by a dispatch call.
    /// </summary>
    /// <param name="dispatchCall">The dispatch call that describes the thread groups to dispatch, and the state used to run them.</param>
    /// <exception cref="ArgumentException">Thrown if the <see cref="GorgonDispatchCall.ThreadXGroupCount"/>, <see cref="GorgonDispatchCall.ThreadYGroupCount"/>, or 
    /// <see cref="GorgonDispatchCall.ThreadZGroupCount"/> is greater than 65535.</exception>
    /// <remarks>
    /// <para type="dispatch">
    /// The dispatch uses the pipeline state object and resources on the <paramref name="dispatchCall"/>, along with the constants set on this command list. Gorgon adds the barriers needed for the resources 
    /// assigned to the dispatch call (see <see cref="GorgonComputeCallCommon.AssignBuffers(ReadOnlySpan{GorgonUsedBuffer})"/> and 
    /// <see cref="GorgonComputeCallCommon.AssignTextures(ReadOnlySpan{GorgonUsedTexture})"/>) before the dispatch.
    /// </para>
    /// <para type="dispatch">
    /// This dispatches <see cref="GorgonDispatchCall.ThreadXGroupCount"/> x <see cref="GorgonDispatchCall.ThreadYGroupCount"/> x <see cref="GorgonDispatchCall.ThreadZGroupCount"/> thread groups. The 
    /// number of threads in each group is defined by the <c>numthreads</c> attribute on the compute shader.
    /// </para>
    /// <para type="dispatch">
    /// If any of the thread group counts is less than 1, nothing is dispatched, and a warning is written to the log.
    /// </para>
    /// <para>
    /// On a graphics command list, the dispatch runs on the graphics queue, in order with the other commands recorded on the command list. To run compute work on its own queue, use a 
    /// <see cref="GorgonComputeCommandList"/> from the <see cref="GorgonComputeEngine"/> instead.
    /// </para>
    /// </remarks>
    /// <seealso cref="GorgonDispatchCall"/>
    /// <seealso cref="GorgonComputePso"/>
    public void Dispatch(GorgonDispatchCall dispatchCall)
    {
        if (!ValidateDispatchCall(dispatchCall))
        {
            return;
        }

        // Apply pending barrier calls.
        ApplyBufferBarriers(dispatchCall.UsedBuffers);
        ApplyTextureBarriers(dispatchCall.UsedTextures);
        ApplyConstantWrites(true);
        ApplyComputePso(dispatchCall.Pso);

        BarrierManager.Submit(this);

        D3DGraphicsCommandList.Get()->Dispatch((uint)dispatchCall.ThreadXGroupCount, (uint)dispatchCall.ThreadYGroupCount, (uint)dispatchCall.ThreadZGroupCount);
    }

    /// <summary>
    /// Function to copy the contents of a GPU buffer into a <see cref="GorgonCpuBufferData"/>, so the data can be read on the CPU without waiting for the GPU.
    /// </summary>
    /// <param name="buffer">The buffer to copy.</param>
    /// <param name="cpuData">The CPU buffer data that will receive the contents of the <paramref name="buffer"/>.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <exception cref="ArgumentException">Thrown if the <paramref name="buffer"/> is larger than the <paramref name="cpuData"/>.</exception>
    /// <remarks>
    /// <para>
    /// This method lets applications read data written by the GPU without stalling the CPU. The data is not available when this method returns. It becomes available once the command list has been submitted 
    /// and the GPU has finished the copy. Use <see cref="GorgonCpuBufferData.IsDataReady"/> to find out when the data can be read, or use one of the Try methods, such as 
    /// <see cref="GorgonCpuBufferData.TryCopyToValue{T}(long, out T)"/>, which return <b>false</b> until it is ready. Reading the data before it is ready throws an exception.
    /// </para>
    /// <para type="readback">
    /// This method always copies the whole resource. To read back only part of a resource, copy that part into a smaller GPU resource first with <see cref="CopyBuffer"/> or 
    /// <see cref="CopyTexture(GorgonTexture, GorgonTexture, ref readonly GorgonCopyTextureSubResource)"/>, then copy that resource to the CPU instead. Copies between GPU resources are fast, the transfer to 
    /// the CPU is the slow part. The methods on <see cref="GorgonResourceCopier"/> can read part of a resource directly, but they stall the CPU until the GPU has finished the copy.
    /// </para>
    /// <para type="readback">
    /// Recording a copy does not change whether the data is ready. The data from the previous copy remains readable until the command list that holds the new copy is submitted. After that, the data is not 
    /// ready until the GPU has finished the new copy.
    /// </para>
    /// <para>
    /// If the <paramref name="cpuData"/> is larger than the <paramref name="buffer"/>, then the bytes past the end of the copied data are left unchanged.
    /// </para>
    /// <inheritdoc cref="CopyBuffer(GorgonGpuBufferCommon, GorgonGpuBufferCommon, long, long, long?)" path="/remarks/para[@type='list_gpu']"/>
    /// </remarks>
    /// <seealso cref="GorgonCpuBufferData"/>
    /// <seealso cref="GorgonGpuBufferCommon"/>
    public GorgonCommandList CopyBufferToCpu(GorgonGpuBufferCommon buffer, GorgonCpuBufferData cpuData)
    {
        if (buffer.SizeInBytes > cpuData.SizeInBytes)
        {
            throw new ArgumentException(string.Format(Resources.GORGFX_ERR_BUFFER_TOO_SMALL, cpuData.Name, buffer.SizeInBytes), nameof(cpuData));
        }

        TrackResource(buffer.D3DResource);
        TrackResource(cpuData.Readback.D3DBuffer);

        SetBarrier(buffer, BarrierSync.Copy, BarrierAccess.CopySource, true);
        D3DGraphicsCommandList.Get()->CopyBufferRegion((PID3D12Resource2)cpuData.Readback.D3DBuffer.Get(), 0,
            (PID3D12Resource2)buffer.D3DResource.Get(), buffer.ResourceOffset, (ulong)buffer.SizeInBytes);

        _readbacks.Add(cpuData.Readback);

        return this;
    }

    /// <summary>
    /// Function to copy the contents of a texture into a <see cref="GorgonCpuTextureData"/>, so the data can be read on the CPU without waiting for the GPU.
    /// </summary>
    /// <param name="texture">The texture to copy.</param>
    /// <param name="cpuData">The CPU texture data that will receive the contents of the <paramref name="texture"/>.</param>
    /// <inheritdoc cref="AddPresenter" path="/returns"/>
    /// <exception cref="ArgumentException"><inheritdoc cref="GorgonResourceCopier.CopyTextureToImage(GorgonTexture, IGorgonImage)" path="/exception/para[@type='texture']"/>
    /// <para>Thrown if the <paramref name="cpuData"/> format is not the same as the <paramref name="texture"/> format.</para>
    /// <para>Thrown if the width, height or depth of the <paramref name="texture"/> is larger than that of the <paramref name="cpuData"/>.</para>
    /// </exception>
    /// <remarks>
    /// <para>
    /// This method lets applications read texture data written by the GPU without stalling the CPU. The data is not available when this method returns. It becomes available once the command list has been 
    /// submitted and the GPU has finished the copy. Use <see cref="GorgonCpuTextureData.IsDataReady"/> to find out when the data can be read, or use <see cref="GorgonCpuTextureData.TryCopyToImage"/>, which 
    /// returns <b>false</b> until it is ready. Reading the data before it is ready throws an exception.
    /// </para>
    /// <inheritdoc cref="CopyBufferToCpu" path="/remarks/para[@type='readback']"/>
    /// <para>
    /// The data is stored in the layout described by <see cref="GorgonCpuTextureData"/>. For the data to match that layout, create the <paramref name="cpuData"/> with the same information as the 
    /// <paramref name="texture"/>, for example by passing the texture to the <see cref="GorgonCpuTextureData"/> constructor. If the <paramref name="cpuData"/> is larger, or has more mip levels or array 
    /// indices than the <paramref name="texture"/>, then the data will not match the layout it reports.
    /// </para>
    /// <inheritdoc cref="CopyBuffer(GorgonGpuBufferCommon, GorgonGpuBufferCommon, long, long, long?)" path="/remarks/para[@type='list_gpu']"/>
    /// <inheritdoc cref="GorgonResourceCopier.CopyTextureToImage(GorgonTexture, IGorgonImage)" path="/remarks/para[@type='Limits']"/>
    /// </remarks>
    /// <seealso cref="GorgonCpuTextureData"/>
    /// <seealso cref="GorgonTexture"/>
    public GorgonCommandList CopyTextureToCpu(GorgonTexture texture, GorgonCpuTextureData cpuData)
    {
        if (!texture.MultisampleInfo.Equals(GorgonMultisampleInfo.NoMultisampling))
        {
            throw new ArgumentException(string.Format(Resources.GORGFX_ERR_CANNOT_COPY_FROM_MULTISAMPLE_TEXTURE, texture.Name, texture.MultisampleInfo), nameof(texture));
        }

        if (texture.IsDepthStencil)
        {
            throw new ArgumentException(string.Format(Resources.GORGFX_ERR_CANNOT_COPY_FROM_DEPTH_STENCIL, texture.Name), nameof(texture));
        }

        if (texture.Format != cpuData.Format)
        {
            throw new ArgumentException(string.Format(Resources.GORGFX_ERR_CANNOT_COPY_WITH_IMAGE_FORMAT, cpuData.Format, texture.Format), nameof(cpuData));
        }

        if ((texture.Width > cpuData.Width) || (texture.Height > cpuData.Height) || (texture.Depth > cpuData.Depth))
        {
            throw new ArgumentException(string.Format(Resources.GORGFX_ERR_TEXTURE_TOO_LARGE_FOR_CPU, texture.Width, texture.Height, texture.Depth), nameof(cpuData));
        }

        ulong offsetCalc = 0;
        int arrayCount = cpuData.ArrayCount.Min(texture.ArrayCount);
        int mipCount = cpuData.MipCount.Min(texture.MipCount);
        int depth = cpuData.Depth.Min(texture.Depth);

        TrackResource(texture.D3DResource);
        TrackResource(cpuData.Readback.D3DBuffer);

        SetBarrier(texture, BarrierSync.Copy, BarrierAccess.CopySource, BarrierLayout.CopySource, force: true);

        for (int a = 0; a < arrayCount; ++a)
        {
            int width = cpuData.Width.Min(texture.Width);
            int height = cpuData.Height.Min(texture.Height);

            for (int m = 0; m < mipCount; ++m)
            {
                int subResourceIndex = texture.GetSubResourceIndex((short)m, (short)a);
                GorgonSubResourceInfo subResource = texture.SubResources[subResourceIndex];
                GorgonPitchLayout destPitch = texture.FormatInfo.GetPitchForFormat(width, height);

                D3D12_TEXTURE_COPY_LOCATION src = new((PID3D12Resource2)texture.D3DResource.Get(), (uint)subResourceIndex);

                D3D12_PLACED_SUBRESOURCE_FOOTPRINT footPrint = new()
                {
                    Offset = offsetCalc,
                    Footprint = new D3D12_SUBRESOURCE_FOOTPRINT((DXGI_FORMAT)texture.Format, (uint)subResource.Width, (uint)subResource.Height, (uint)depth, (uint)destPitch.RowPitch)
                };

                D3D12_TEXTURE_COPY_LOCATION dest = new((PID3D12Resource2)cpuData.Readback.D3DBuffer.Get(), in footPrint);

                D3DGraphicsCommandList.Get()->CopyTextureRegion(&dest, 0, 0, 0, &src, null);

                offsetCalc += (ulong)(destPitch.SlicePitch * depth);

                width = (width >> 1).Max(1);
                height = (height >> 1).Max(1);
                depth = (depth >> 1).Max(1);
            }
        }

        _readbacks.Add(cpuData.Readback);

        return this;
    }

    /// <summary>
    /// Initializes a new instance of a <see cref="GorgonCommandList"/> class.
    /// </summary>
    /// <param name="graphics">The graphics interface that owns this object.</param>
    /// <param name="name">The name of the command list.</param>
    /// <param name="allocator">The command allocator associated with this command list.</param>
    /// <param name="queue">The command queue that created this list.</param>
    internal GorgonCommandList(GorgonGraphics graphics, string name, CommandAllocator allocator, CommandQueue queue)
    {
        Graphics = graphics;
        _megaBuffer = graphics.Memory.MegaBuffer;
        _textureTilePool = graphics.Memory.TextureTilePool;
        _uploadHeaps = queue.UploadHeaps;
        _samplerDescriptors = Graphics.Descriptors.GpuSamplerDescriptors;
        _viewDescriptors = Graphics.Descriptors.GpuViewDescriptors;
        Queue = queue;
        Allocator = allocator;
        BarrierManager = new BarrierManager(graphics);
        _name = GorgonGraphicsFactory.GenerateName(name, nameof(GorgonCommandList));

        _list = CreateNative();

        // Keep a reference to the base command list type for assignment in the list execution code.
        _list.As(ref _baseList);

        _resourceWriter = _resourceCopier = new GorgonResourceCopier(Graphics, this);
    }
}