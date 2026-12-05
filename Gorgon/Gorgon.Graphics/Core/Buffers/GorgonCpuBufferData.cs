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
// Created: December 4, 2026 11:19:15 PM
//

using System;
using System.Runtime.InteropServices;
using Gorgon.Core;
using Gorgon.Graphics.Core.Properties;
using Gorgon.Math;
using Gorgon.Native;

namespace Gorgon.Graphics.Core;

/// <summary>
/// Holds a copy of the contents of a GPU buffer, so the data can be read on the CPU without waiting for the GPU.
/// </summary>
/// <remarks>
/// <para>
/// This object receives a raw copy of the contents of a GPU buffer, recorded on a command list with <see cref="GorgonCommandList.CopyBufferToCpu"/>. Once the GPU has finished the copy, the data can be read 
/// directly through <see cref="BufferData"/>, or copied out with the <see cref="CopyToValue{T}(long, out T)"/>, <see cref="CopyToRange{T}(long, Span{T})"/> and 
/// <see cref="CopyToPointer{T}(long, GorgonPtr{T})"/> methods. Each of these methods has a Try version that returns <b>false</b> instead of throwing an exception when the data is not ready yet.
/// </para>
/// <para type="cpu_common">
/// The data from a copy stays readable until a command list that copies into this object again is submitted, or until the object is disposed.
/// </para>
/// <para type="cpu_common">
/// These objects are meant to be created once and reused. To read data back every frame, use one object for each frame in flight (see <see cref="GorgonGraphics.InFlightFrameCount"/>), so that a new copy never 
/// replaces data that has not been read yet.
/// </para>
/// <para type="cpu_common">
/// The methods on <see cref="GorgonResourceCopier"/> also read data back from the GPU, but they stall the CPU until the GPU has finished the copy. In exchange, they can read part of a buffer, or a single sub 
/// resource of a texture, and copy the data straight into memory owned by the application, or into an <see cref="Imaging.IGorgonImage"/>. This object always receives the entire resource, but reading it does 
/// not stall the CPU. Use the copier for one-off reads, such as saving a texture to a file, and this object for data that is read back regularly, such as results written by a shader every frame.
/// </para>
/// <para>
/// <note type="important">
/// <para>
/// The data is not ready as soon as the command list is submitted. Check <see cref="IsDataReady"/>, or call a Try method, on a later frame. Waiting for the GPU to finish the copy stalls the CPU, which defeats 
/// the purpose of this object.
/// </para>
/// </note>
/// </para>
/// </remarks>
/// <example>
/// <para>
/// The following code reads a counter, written by a compute shader, back from the GPU without stalling the CPU.
/// </para>
/// <code language="csharp">
/// <![CDATA[
/// // At initialization.
/// GorgonCpuBufferData counterData = new(graphics, "Counter readback", counterBuffer.SizeInBytes);
///
/// // When the counter is needed, record the copy, and submit it.
/// GorgonCommandList commandList = graphics.GetCommandList();
/// commandList.CopyBufferToCpu(counterBuffer, counterData);
/// graphics.Submit(commandList);
///
/// // On a later frame, read the counter if the GPU has finished the copy.
/// if (counterData.TryCopyToValue(0, out int counter))
/// {
///     UpdateCounterDisplay(counter);
/// }
/// ]]>
/// </code>
/// </example>
/// <seealso cref="GorgonCommandList.CopyBufferToCpu"/>
/// <seealso cref="GorgonCpuTextureData"/>
public unsafe sealed class GorgonCpuBufferData
    : IGorgonNamedObject, IDisposable
{
    /// <summary>
    /// Property to return the internal readback buffer.
    /// </summary>
    internal ReadbackMemory Readback
    {
        get;
    }

    /// <summary>
    /// Property to return the graphics interface associated with this object.
    /// </summary>
    public GorgonGraphics Graphics
    {
        get;
    }

    /// <inheritdoc/>
    public string Name
    {
        get;
    }

    /// <summary>
    /// Property to return the size, in bytes, of the data.
    /// </summary>
    public long SizeInBytes
    {
        get;
    }

    /// <summary>
    /// Property to return a pointer to the data.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Changes made through this pointer only change this copy of the data. The GPU buffer is not changed, and the next copy into this object replaces them.
    /// </para>
    /// <para>
    /// <note type="important">
    /// <para>
    /// Reading through this pointer does not check whether the data is ready. Call <see cref="IsDataReady"/> before reading the data, otherwise it may hold the data from a previous copy, or data the GPU has 
    /// not finished writing. After this object is disposed, this property returns <see cref="GorgonPtr{T}.NullPtr"/>.
    /// </para>
    /// </note>
    /// </para>
    /// </remarks>
    /// <seealso cref="GorgonPtr{T}"/>
    public GorgonPtr<byte> BufferData => Readback.IsDisposed ? GorgonPtr<byte>.NullPtr : new(Readback.Data, SizeInBytes);

    /// <inheritdoc cref="GorgonGraphicsFactory.Dispose(bool)"/>
    private void Dispose(bool disposing)
    {
        if (disposing)
        {
            Readback.Dispose();
        }
    }    

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Function to determine if the GPU has finished copying data into this object.
    /// </summary>
    /// <returns><b>true</b> if the data is ready to be read, <b>false</b> if not.</returns>
    /// <remarks>
    /// <para>
    /// This method returns <b>false</b> until a command list that copies into this object has been submitted, and the GPU has finished the copy. If a new copy has been recorded on a command list that has not 
    /// been submitted yet, then this method reports the state of the previous copy.
    /// </para>
    /// </remarks>
    public bool IsDataReady() => Readback.CheckIsReady();

    /// <summary>
    /// Function to copy a value from the data into the specified value type.
    /// </summary>
    /// <typeparam name="T">The type of value, must be an unmanaged type.</typeparam>
    /// <param name="offset">The offset, in bytes, within the data to start reading at.</param>
    /// <param name="value">The value that will receive the data.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if the <paramref name="offset"/> is less than 0, or greater than or equal to <see cref="SizeInBytes"/>.</exception>
    /// <exception cref="ArgumentException">Thrown if the value, read from the <paramref name="offset"/>, would extend past the end of the data.</exception>
    /// <exception cref="GorgonException">Thrown if the data has not been populated by the GPU yet.</exception>
    /// <seealso cref="TryCopyToValue{T}(long, out T)"/>
    public void CopyToValue<T>(long offset, out T value)
        where T : unmanaged
    {
        if (!TryCopyToValue(offset, out value))
        {
            throw new GorgonException(GorgonResult.CannotRead, string.Format(Resources.GORGFX_ERR_CPU_DATA_NOT_READY, Name));
        }
    }

    /// <inheritdoc cref="CopyToValue{T}(long, out T)" path="/summary"/>
    /// <inheritdoc cref="CopyToValue{T}(long, out T)" path="/typeparam"/>
    /// <param name="offset"><inheritdoc cref="CopyToValue{T}(long, out T)" path="/param[@name='offset']"/></param>
    /// <returns>The value read from the data.</returns>
    /// <inheritdoc cref="CopyToValue{T}(long, out T)" path="/exception"/>
    /// <seealso cref="TryCopyToValue{T}(long, out T)"/>
    public T CopyToValue<T>(long offset)
        where T : unmanaged
    {
        if (!TryCopyToValue(offset, out T value))
        {
            throw new GorgonException(GorgonResult.CannotRead, string.Format(Resources.GORGFX_ERR_CPU_DATA_NOT_READY, Name));
        }

        return value;
    }

    /// <summary>
    /// Function to try to copy a value from the data into the specified value type.
    /// </summary>
    /// <inheritdoc cref="CopyToValue{T}(long, out T)" path="/typeparam"/>
    /// <param name="offset"><inheritdoc cref="CopyToValue{T}(long, out T)" path="/param[@name='offset']"/></param>
    /// <param name="value">The value that will receive the data, or the default value of <typeparamref name="T"/> if the data is not ready.</param>
    /// <returns><b>true</b> if the value was copied, <b>false</b> if the data has not been populated by the GPU yet.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if the <paramref name="offset"/> is less than 0, or greater than or equal to <see cref="SizeInBytes"/>.</exception>
    /// <exception cref="ArgumentException">Thrown if the value, read from the <paramref name="offset"/>, would extend past the end of the data.</exception>
    public bool TryCopyToValue<T>(long offset, out T value)
        where T : unmanaged
    {
        long size = sizeof(T);
        ArgumentOutOfRangeException.ThrowIfLessThan(offset, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(offset, SizeInBytes);

        if (size > SizeInBytes - offset)
        {
            throw new ArgumentException(string.Format(Resources.GORGFX_ERR_BUFFER_OVERRUN, offset, size, SizeInBytes), nameof(offset));
        }

        if (!IsDataReady())
        {
            value = default;
            return false;
        }

        value = *((T*)(Readback.Data + offset));
        return true;
    }

    /// <summary>
    /// Function to copy data into the specified span.
    /// </summary>
    /// <typeparam name="T">The type of value in the span, must be an unmanaged type.</typeparam>
    /// <param name="offset">The offset, in bytes, within the data to start reading at.</param>
    /// <param name="range">The span that will receive the data.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if the <paramref name="offset"/> is less than 0, or greater than or equal to <see cref="SizeInBytes"/>.</exception>
    /// <exception cref="GorgonException">Thrown if the data has not been populated by the GPU yet.</exception>
    /// <remarks>
    /// <para>
    /// If the <paramref name="range"/> is larger than the data from the <paramref name="offset"/> to the end of the data, then only the remaining data is copied, and the rest of the <paramref name="range"/> 
    /// is left unchanged.
    /// </para>
    /// </remarks>
    /// <seealso cref="TryCopyToRange{T}(long, Span{T})"/>
    public void CopyToRange<T>(long offset, Span<T> range)
        where T : unmanaged
    {
        if (!TryCopyToRange(offset, range))
        {
            throw new GorgonException(GorgonResult.CannotRead, string.Format(Resources.GORGFX_ERR_CPU_DATA_NOT_READY, Name));
        }
    }

    /// <summary>
    /// Function to try to copy data into the specified span.
    /// </summary>
    /// <inheritdoc cref="CopyToRange{T}(long, Span{T})" path="/typeparam"/>
    /// <inheritdoc cref="CopyToRange{T}(long, Span{T})" path="/param"/>
    /// <returns><b>true</b> if the data was copied, or the <paramref name="range"/> is empty, <b>false</b> if the data has not been populated by the GPU yet.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if the <paramref name="offset"/> is less than 0, or greater than or equal to <see cref="SizeInBytes"/>.</exception>
    /// <inheritdoc cref="CopyToRange{T}(long, Span{T})" path="/remarks"/>
    public bool TryCopyToRange<T>(long offset, Span<T> range)
        where T : unmanaged
    {
        if (range.IsEmpty)
        {
            return true;
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(offset, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(offset, SizeInBytes);

        long size = ((long)sizeof(T) * range.Length).Min(SizeInBytes - offset);

        if (!IsDataReady())
        {
            return false;
        }

        fixed (T* ptr = &range[0])
        {
            NativeMemory.Copy(Readback.Data + offset, ptr, (nuint)size);
        }

        return true;
    }

    /// <summary>
    /// Function to copy data into the memory pointed at by the specified pointer.
    /// </summary>
    /// <typeparam name="T">The type of value pointed at, must be an unmanaged type.</typeparam>
    /// <param name="offset">The offset, in bytes, within the data to start reading at.</param>
    /// <param name="range">The pointer to the memory that will receive the data.</param>
    /// <exception cref="ArgumentNullException">Thrown if the <paramref name="range"/> is <see cref="GorgonPtr{T}.NullPtr"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if the <paramref name="offset"/> is less than 0, or greater than or equal to <see cref="SizeInBytes"/>.</exception>
    /// <exception cref="GorgonException">Thrown if the data has not been populated by the GPU yet.</exception>
    /// <remarks>
    /// <para>
    /// If the memory pointed at by the <paramref name="range"/> is larger than the data from the <paramref name="offset"/> to the end of the data, then only the remaining data is copied, and the rest of the 
    /// memory is left unchanged.
    /// </para>
    /// </remarks>
    /// <seealso cref="TryCopyToPointer{T}(long, GorgonPtr{T})"/>
    /// <seealso cref="GorgonPtr{T}"/>
    public void CopyToPointer<T>(long offset, GorgonPtr<T> range)
        where T : unmanaged
    {
        if (!TryCopyToPointer(offset, range))
        {
            throw new GorgonException(GorgonResult.CannotRead, string.Format(Resources.GORGFX_ERR_CPU_DATA_NOT_READY, Name));
        }
    }

    /// <summary>
    /// Function to try to copy data into the memory pointed at by the specified pointer.
    /// </summary>
    /// <inheritdoc cref="CopyToPointer{T}(long, GorgonPtr{T})" path="/typeparam"/>
    /// <inheritdoc cref="CopyToPointer{T}(long, GorgonPtr{T})" path="/param"/>
    /// <returns><b>true</b> if the data was copied, <b>false</b> if the data has not been populated by the GPU yet.</returns>
    /// <exception cref="ArgumentNullException">Thrown if the <paramref name="range"/> is <see cref="GorgonPtr{T}.NullPtr"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if the <paramref name="offset"/> is less than 0, or greater than or equal to <see cref="SizeInBytes"/>.</exception>
    /// <inheritdoc cref="CopyToPointer{T}(long, GorgonPtr{T})" path="/remarks"/>
    /// <seealso cref="GorgonPtr{T}"/>
    public bool TryCopyToPointer<T>(long offset, GorgonPtr<T> range)
        where T : unmanaged
    {
        if (range.Equals(GorgonPtr<T>.NullPtr))
        {
            throw new ArgumentNullException(nameof(range));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(offset, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(offset, SizeInBytes);

        long size = range.SizeInBytes.Min(SizeInBytes - offset);

        if (!IsDataReady())
        {
            return false;
        }

        NativeMemory.Copy(Readback.Data + offset, (void*)range, (nuint)size);

        return true;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GorgonCpuBufferData"/> class.
    /// </summary>
    /// <param name="graphics">The graphics interface associated with this object.</param>
    /// <param name="name">The name of the object.</param>
    /// <param name="sizeInBytes">The size, in bytes, of the data. This must be large enough to hold the buffers that are copied into this object.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if the <paramref name="sizeInBytes"/> parameter is less than 1.</exception>
    public GorgonCpuBufferData(GorgonGraphics graphics, string name, long sizeInBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sizeInBytes, 1);

        Graphics = graphics;
        SizeInBytes = sizeInBytes;
        Name = GorgonGraphicsFactory.GenerateName(name, nameof(GorgonCpuBufferData));

        Readback = new ReadbackMemory(graphics, Name, sizeInBytes);
    }
}
