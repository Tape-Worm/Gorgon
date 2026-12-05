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
// Created: December 5, 2026 12:55:39 AM
//

using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Gorgon.Core;
using Gorgon.Graphics.Core.Properties;
using Gorgon.Graphics.Imaging;
using Gorgon.Math;
using Gorgon.Native;

namespace Gorgon.Graphics.Core;

/// <summary>
/// Holds a copy of the contents of a texture, so the data can be read on the CPU without waiting for the GPU.
/// </summary>
/// <remarks>
/// <para>
/// This object receives a raw copy of the contents of a texture, recorded on a command list with <see cref="GorgonCommandList.CopyTextureToCpu"/>. Once the GPU has finished the copy, the data can be read 
/// directly through <see cref="ImageData"/>, or copied into a new <see cref="IGorgonImage"/> with <see cref="CopyToImage"/> or <see cref="TryCopyToImage"/>. This object describes its data through 
/// <see cref="IGorgonImageInfo"/>, so applications using their own image library can read the data without converting it to an <see cref="IGorgonImage"/> first.
/// </para>
/// <para>
/// The data is laid out in the same way as a <see cref="GorgonImage"/> created with the same information. Every mip level of the first array index comes first, followed by every mip level of the next array 
/// index, and so on. Within a mip level, the depth slices follow each other, and the rows within a slice are tightly packed, with no padding at the end of a row. The row pitch and slice pitch of a mip level 
/// are returned by <see cref="GorgonFormatInfo.GetPitchForFormat(int, int, PitchFlags)"/> for the width and height of that mip level. The width, height and depth halve with each mip level, down to a minimum 
/// of 1.
/// </para>
/// <inheritdoc cref="GorgonCpuBufferData" path="/remarks/para[@type='cpu_common']"/>
/// <para>
/// <note type="important">
/// <para>
/// The data is not ready as soon as the command list is submitted. Check <see cref="IsDataReady"/>, or call <see cref="TryCopyToImage"/>, on a later frame. Waiting for the GPU to finish the copy stalls the 
/// CPU, which defeats the purpose of this object.
/// </para>
/// </note>
/// </para>
/// </remarks>
/// <example>
/// <para>
/// The following code copies the data into an image from another image library, one row at a time.
/// </para>
/// <code language="csharp">
/// <![CDATA[
/// if (!textureData.IsDataReady())
/// {
///     return;
/// }
///
/// GorgonFormatInfo formatInfo = new(textureData.Format);
/// long offset = 0;
///
/// for (int array = 0; array < textureData.ArrayCount; ++array)
/// {
///     int width = textureData.Width;
///     int height = textureData.Height;
///     int depth = textureData.Depth;
///
///     for (int mip = 0; mip < textureData.MipCount; ++mip)
///     {
///         GorgonPitchLayout pitch = formatInfo.GetPitchForFormat(width, height);
///         int rowCount = pitch.SlicePitch / pitch.RowPitch;
///
///         for (int slice = 0; slice < depth; ++slice)
///         {
///             for (int row = 0; row < rowCount; ++row)
///             {
///                 textureData.ImageData.Slice(offset, pitch.RowPitch).CopyTo(otherImage.GetRow(array, mip, slice, row));
///                 offset += pitch.RowPitch;
///             }
///         }
///
///         width = Math.Max(1, width >> 1);
///         height = Math.Max(1, height >> 1);
///         depth = Math.Max(1, depth >> 1);
///     }
/// }
/// ]]>
/// </code>
/// </example>
/// <seealso cref="GorgonCommandList.CopyTextureToCpu"/>
/// <seealso cref="GorgonCpuBufferData"/>
/// <seealso cref="IGorgonImageInfo"/>
public unsafe sealed class GorgonCpuTextureData
    : IGorgonNamedObject, IDisposable, IGorgonImageInfo
{
    private readonly GorgonImageInfo _imageInfo;

    /// <summary>
    /// Property to return the internal readback buffer.
    /// </summary>
    internal ReadbackMemory Readback
    {
        get;
    }

    /// <inheritdoc cref="GorgonCpuBufferData.Graphics"/>
    public GorgonGraphics Graphics
    {
        get;
    }

    /// <inheritdoc/>
    public string Name
    {
        get;
    }

    /// <inheritdoc cref="GorgonCpuBufferData.SizeInBytes"/>
    public long SizeInBytes
    {
        get;
    }

    /// <inheritdoc/>
    public ImageDataType ImageType => _imageInfo.ImageType;

    /// <inheritdoc/>
    public int Width => _imageInfo.Width;

    /// <inheritdoc/>
    public int Height => _imageInfo.Height;

    /// <inheritdoc/>
    public int Depth => _imageInfo.Depth;

    /// <inheritdoc/>
    public BufferFormat Format => _imageInfo.Format;

    /// <inheritdoc/>
    bool IGorgonImageInfo.HasPremultipliedAlpha => _imageInfo.IsPremultiplied;

    /// <inheritdoc/>
    public int MipCount => _imageInfo.MipCount;

    /// <inheritdoc/>
    public bool IsPowerOfTwo => _imageInfo.IsPowerOfTwo;

    /// <inheritdoc/>
    public int ArrayCount => _imageInfo.ArrayCount;

    /// <summary>
    /// Property to return a pointer to the texture data.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The data is laid out as described in the <see cref="GorgonCpuTextureData"/> remarks. Changes made through this pointer only change this copy of the data. The texture is not changed, and the next copy 
    /// into this object replaces them.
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
    public GorgonPtr<byte> ImageData => Readback.IsDisposed ? GorgonPtr<byte>.NullPtr : new(Readback.Data, SizeInBytes);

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

    /// <inheritdoc cref="GorgonCpuBufferData.IsDataReady"/>
    public bool IsDataReady() => Readback.CheckIsReady();

    /// <summary>
    /// Function to copy the texture data into a new <see cref="IGorgonImage"/>.
    /// </summary>
    /// <returns>A new <see cref="IGorgonImage"/> containing the texture data.</returns>
    /// <exception cref="GorgonException">Thrown if the data has not been populated by the GPU yet.</exception>
    /// <remarks>
    /// <para>
    /// The image is created with the same information as this object, and the caller is responsible for disposing of it.
    /// </para>
    /// </remarks>
    /// <seealso cref="TryCopyToImage"/>
    /// <seealso cref="IGorgonImage"/>
    public IGorgonImage CopyToImage() 
    {
        if (!TryCopyToImage(out IGorgonImage? result))
        {
            throw new GorgonException(GorgonResult.CannotRead, string.Format(Resources.GORGFX_ERR_CPU_DATA_NOT_READY, Name));
        }

        return result;
    }

    /// <summary>
    /// Function to try to copy the texture data into a new <see cref="IGorgonImage"/>.
    /// </summary>
    /// <param name="image">A new <see cref="IGorgonImage"/> containing the texture data, or <b>null</b> if the data is not ready.</param>
    /// <returns><b>true</b> if the data was copied, <b>false</b> if the data has not been populated by the GPU yet.</returns>
    /// <inheritdoc cref="CopyToImage" path="/remarks"/>
    /// <seealso cref="IGorgonImage"/>
    public bool TryCopyToImage([NotNullWhen(true)] out IGorgonImage? image)
    {
        if (!Readback.CheckIsReady())
        {
            image = null;
            return false;
        }

        GorgonImage result = new(_imageInfo);

        NativeMemory.Copy(Readback.Data, (byte*)result.ImageData, (nuint)SizeInBytes);

        image = result;

        return true;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GorgonCpuTextureData"/> class.
    /// </summary>
    /// <param name="graphics">The graphics interface associated with this object.</param>
    /// <param name="name">The name of the object.</param>
    /// <param name="imageInfo">The information describing the format, size, mip levels and array indices of the texture data.</param>
    /// <remarks>
    /// <para>
    /// Only the information describing the layout of the data is read from the <paramref name="imageInfo"/>. Because <see cref="GorgonTexture"/> implements <see cref="IGorgonImageInfo"/>, the texture that 
    /// will be copied can be passed directly.
    /// </para>
    /// </remarks>
    public GorgonCpuTextureData(GorgonGraphics graphics, string name, IGorgonImageInfo imageInfo)
        : this(graphics, name, new GorgonImageInfo(imageInfo))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GorgonCpuTextureData"/> class.
    /// </summary>
    /// <inheritdoc cref="GorgonCpuTextureData(GorgonGraphics, string, IGorgonImageInfo)" path="/param"/>
    public GorgonCpuTextureData(GorgonGraphics graphics, string name, GorgonImageInfo imageInfo)
    {
        Graphics = graphics;
        _imageInfo = new GorgonImageInfo(imageInfo);
        SizeInBytes = GorgonImage.CalculateSizeInBytes(_imageInfo);
        Name = GorgonGraphicsFactory.GenerateName(name, nameof(GorgonCpuTextureData));
        Readback = new ReadbackMemory(graphics, Name, SizeInBytes);
    }
}
