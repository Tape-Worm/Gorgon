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
// Created: December 4, 2026 10:22:19 PM
//

using System;
using Gorgon.Core;
using Gorgon.Graphics.Core.Properties;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using TerraFX.Interop.WinRT;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace Gorgon.Graphics.Core;

/// <summary>
/// Provides a wrapper for CPU readable memory.
/// </summary>
internal unsafe class ReadbackMemory
    : IDisposable
{
    private ComPtr<ID3D12Resource2> _buffer;
    private ComPtr<D3D12MA_Allocation> _heapAllocation;

    private readonly GorgonGraphics _graphics;
    private ulong _fence;
    private CommandQueue? _queue;

    /// <summary>
    /// Property to return the internal D3D buffer.
    /// </summary>
    public ref readonly ComPtr<ID3D12Resource2> D3DBuffer => ref _buffer;
    
    /// <summary>
    /// Property to return whether the memory is disposed or not.
    /// </summary>
    public bool IsDisposed
    {
        get;
        private set;
    }

    /// <summary>
    /// Property to return the pointer to the data in the buffer.
    /// </summary>
    public byte* Data
    {
        get;
        private set;
    }

    /// <inheritdoc cref="GorgonGraphicsFactory.Dispose(bool)"/>
    private void Dispose(bool disposing)
    {
        IsDisposed = true;

        if (disposing)
        {
            this.UnregisterDisposable(_graphics);

            _queue = null;
            _fence = 0;
            Data = null;
        }

        _buffer.Dispose();
        _heapAllocation.Dispose();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Function to submit this memory to the current fence value on the specified queue to determine if the memory is ready to be used.
    /// </summary>
    /// <param name="queue">The queue to use.</param>
    public void Submit(CommandQueue queue)
    {
        _queue = queue;
        _fence = queue.FenceValue + 1;
    }

    /// <summary>
    /// Function to determine if the GPU is finished with the memory and is ready to be used.
    /// </summary>
    /// <returns><b>true</b> if the memory is ready for use, <b>false</b> if not.</returns>
    public bool CheckIsReady()
    {
        if ((_fence == 0) || (IsDisposed))
        {
            return false;
        }

        // If the queue is detached, and we have a fence value, then the memory was previously OK'd for use.
        if (_queue is null)
        {
            return true;
        }

        if (_queue.D3DFence.Get()->GetCompletedValue() < _fence)
        {
            return false;
        }

        // Detach the queue so we can use a cached value.
        _queue = null;
        return true;
    }

    /// <summary>
    /// Finalizer.
    /// </summary>
    ~ReadbackMemory() => Dispose(false);

    /// <summary>
    /// Initializes a new instance of the <see cref="ReadbackMemory"/> class.
    /// </summary>
    /// <param name="graphics">The graphics interface that is associated with this memory.</param>
    /// <param name="memoryName">Name for the memory block.</param>
    /// <param name="sizeInBytes">The size, in bytes, of the memory to allocate.</param>
    public ReadbackMemory(GorgonGraphics graphics, string memoryName, long sizeInBytes)
    {
        _graphics = graphics;

        D3D12_RESOURCE_FLAGS flags = _graphics.Adapter.HasTightAlignmentSupport ? D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_USE_TIGHT_ALIGNMENT : D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_NONE;
        D3D12MA_ALLOCATION_DESC heapDesc = new(D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK);
        D3D12_RESOURCE_DESC1 desc = D3D12_RESOURCE_DESC1.Buffer((ulong)sizeInBytes, flags);

        ComPtr<D3D12MA_Allocation> heapAllocation = default;        
        ComPtr<ID3D12Resource2> resource = default;

        _graphics.Memory.Allocator.Get()->CreateResource3(&heapDesc, &desc, D3D12_BARRIER_LAYOUT.D3D12_BARRIER_LAYOUT_UNDEFINED,
            null, 0, null,
            heapAllocation.GetAddressOf(), Win32.__uuidof<ID3D12Resource2>(), (void**)resource.GetAddressOf())
                .ThrowIfFailed(GorgonResult.CannotCreate, Resources.GORGFX_ERR_CANNOT_CREATE_HEAP, memoryName);

        resource.SetD3DDebugName($"Gorgon D3D12 Readback Resource {memoryName}");

        byte* data = null;
        resource.Get()->Map(0, null, (void**)&data)
            .ThrowIfFailed(GorgonResult.CannotWrite, Resources.GORGFX_ERR_CANNOT_WRITE_DATA, memoryName);

        _heapAllocation = heapAllocation;
        _buffer = resource;
        Data = data;

        this.RegisterDisposable(graphics);
    }
}
